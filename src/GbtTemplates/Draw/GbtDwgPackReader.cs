using System;
using System.Collections.Generic;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
#else
using Teigha.Colors;
using Teigha.DatabaseServices;
#endif

namespace GbtTemplates
{
    /// <summary>
    /// V15-S3f: reads layers, text styles, dimension styles and attributed block definitions into a CAD-free snapshot.
    /// Every object is opened ForRead; the drawing is never modified or saved.
    /// </summary>
    internal static class GbtDwgPackReader
    {
        internal static bool TryExtract(Database db, string drawingName, out GbtDwgPackSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;
            if (db == null) { error = "没有可读取的图形数据库。"; return false; }
            try
            {
                var result = new GbtDwgPackSnapshot { DrawingName = drawingName ?? "" };
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ReadLayers(tr, db, result);
                    ReadTextStyles(tr, db, result);
                    ReadDimStyles(tr, db, result);
                    ReadBlocks(tr, db, result);
                    tr.Commit(); // nothing was opened for write; Commit is just the cheap way to close
                }
                snapshot = result;
                return true;
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                error = "读取图纸标准失败：" + ex.Message;
                return false;
            }
        }

        private static void ReadLayers(Transaction tr, Database db, GbtDwgPackSnapshot s)
        {
            foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
            {
                GbtDwgPackSnapshot.CheckCap("图层", s.Layers.Count + 1, GbtDwgPackSnapshot.MaxLayers);
                var r = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                Color color = r.Color;
                var layer = new GbtDwgLayerRecord
                {
                    Name = r.Name,
                    ColorMethod = color.ColorMethod.ToString(),
                    // For a true colour ColorIndex is only the nearest match, so it is not exported.
                    Aci = color.ColorMethod == ColorMethod.ByAci ? color.ColorIndex : (int?)null,
                    Linetype = RecordName(tr, r.LinetypeObjectId),
                    LineWeightHundredthsMm = (int)r.LineWeight,
                    IsPlottable = r.IsPlottable,
                    IsLocked = r.IsLocked,
                    IsFrozen = r.IsFrozen,
                    IsOff = r.IsOff,
                    IsDependent = r.IsDependent,
                };
                layer.Classify();
                s.Layers.Add(layer);
                if (layer.Supported) continue;
                bool expected = layer.IsSystem || layer.IsDependent;
                s.AddDiagnostic(layer.IsSystem ? "LAYER_SYSTEM" : layer.IsDependent ? "LAYER_DEPENDENT" : "LAYER_UNSUPPORTED",
                    expected ? GbtDwgDiagnostic.Info : GbtDwgDiagnostic.Warning, layer.Name, "图层不能导入标准包：" + layer.UnsupportedReason + "。");
            }
        }

        private static void ReadTextStyles(Transaction tr, Database db, GbtDwgPackSnapshot s)
        {
            foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead))
            {
                var r = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (r.IsDependent)
                {
                    s.AddDiagnostic("TEXTSTYLE_DEPENDENT", GbtDwgDiagnostic.Info, r.Name, "已跳过外部参照依赖的文字样式。");
                    continue;
                }
                GbtDwgPackSnapshot.CheckCap("文字样式", s.TextStyles.Count + 1, GbtDwgPackSnapshot.MaxTextStyles);
                s.TextStyles.Add(new GbtDwgTextStyleRecord
                {
                    Name = r.Name,
                    FileName = r.FileName,
                    BigFontFileName = r.BigFontFileName,
                    TextSize = r.TextSize,
                    XScale = r.XScale,
                    ObliquingAngle = r.ObliquingAngle,
                    IsShapeFile = r.IsShapeFile,
                    IsDependent = false,
                });
                if (r.IsShapeFile)
                    s.AddDiagnostic("TEXTSTYLE_SHAPEFILE", GbtDwgDiagnostic.Info, r.FileName, "该记录是形文件引用，不是可用的文字样式。");
            }
        }

        private static void ReadDimStyles(Transaction tr, Database db, GbtDwgPackSnapshot s)
        {
            foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead))
            {
                GbtDwgPackSnapshot.CheckCap("标注样式", s.DimStyles.Count + 1, GbtDwgPackSnapshot.MaxDimStyles);
                var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                s.DimStyles.Add(new GbtDwgDimStyleRecord
                {
                    Name = r.Name,
                    Dimscale = r.Dimscale,
                    Dimtxt = r.Dimtxt,
                    Dimasz = r.Dimasz,
                    Dimexe = r.Dimexe,
                    Dimexo = r.Dimexo,
                    Dimgap = r.Dimgap,
                    Dimtsz = r.Dimtsz,
                    Dimdec = r.Dimdec,
                    Dimtih = r.Dimtih,
                    Dimtoh = r.Dimtoh,
                    TextStyleName = RecordName(tr, r.Dimtxsty),
                    IsDependent = r.IsDependent,
                });
                if (r.IsDependent)
                    s.AddDiagnostic("DIMSTYLE_DEPENDENT", GbtDwgDiagnostic.Info, r.Name, "该标注样式来自外部参照。");
                else if (!r.Dimtih || !r.Dimtoh)
                    s.AddDiagnostic("DIMSTYLE_TEXT_DIRECTION", GbtDwgDiagnostic.Warning, r.Name, "源样式 DIMTIH=" + (r.Dimtih ? "1" : "0") +
                        "/DIMTOH=" + (r.Dimtoh ? "1" : "0") + "，仅作记录；导入时不会覆盖默认的 DIMTIH=1/DIMTOH=1。");
            }
        }

        /// <summary>Works from the block definitions, so title blocks that were never inserted are found too.</summary>
        private static void ReadBlocks(Transaction tr, Database db, GbtDwgPackSnapshot s)
        {
            foreach (ObjectId id in (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))
            {
                var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (btr.IsLayout || btr.IsAnonymous) continue;
                if (btr.IsFromExternalReference || btr.IsFromOverlayReference || btr.IsDependent)
                {
                    s.AddDiagnostic("BLOCK_XREF", GbtDwgDiagnostic.Info, btr.Name, "已跳过外部参照图块。");
                    continue;
                }

                var block = new GbtDwgBlockRecord { Name = btr.Name };
                var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId entityId in btr)
                {
                    if (entityId.IsNull || entityId.IsErased) continue;
                    var ad = tr.GetObject(entityId, OpenMode.ForRead) as AttributeDefinition;
                    if (ad == null) continue;
                    GbtDwgPackSnapshot.CheckCap("图块“" + btr.Name + "”的属性", block.Attributes.Count + 1, GbtDwgPackSnapshot.MaxAttributesPerBlock);
                    string tag = ad.Tag ?? "";
                    block.Attributes.Add(new GbtDwgAttrDefRecord
                    {
                        Tag = tag,
                        Prompt = ad.Prompt,
                        DefaultValue = ad.TextString,
                        IsConstant = ad.Constant,
                        IsInvisible = ad.Invisible,
                        Order = block.Attributes.Count,
                    });
                    if (!seen.ContainsKey(tag)) seen.Add(tag, tag);
                    else if (duplicates.Add(tag)) block.DuplicateTags.Add(seen[tag]);
                    if (ad.Constant)
                        s.AddDiagnostic("BLOCK_CONSTANT_ATTRIBUTE", GbtDwgDiagnostic.Info, btr.Name, "属性“" + tag + "”是常量，插入后不能填写。");
                }
                if (block.Attributes.Count == 0) continue;
                GbtDwgPackSnapshot.CheckCap("图块", s.Blocks.Count + 1, GbtDwgPackSnapshot.MaxBlocks);
                s.Blocks.Add(block);
                if (block.DuplicateTags.Count > 0)
                    s.AddDiagnostic("BLOCK_DUPLICATE_TAG", GbtDwgDiagnostic.Warning, btr.Name,
                        "属性标记重复，无法唯一映射：" + string.Join("、", block.DuplicateTags.ToArray()) + "。");
            }
        }

        private static string RecordName(Transaction tr, ObjectId id)
        {
            if (id.IsNull || id.IsErased) return "";
            var record = tr.GetObject(id, OpenMode.ForRead) as SymbolTableRecord;
            return record == null ? "" : record.Name;
        }
    }
}
