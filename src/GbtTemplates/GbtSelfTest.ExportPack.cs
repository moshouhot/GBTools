using System;
using System.IO;
using System.Text;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Teigha.Colors;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public static partial class GbtSelfTest
    {
        private const string ExportBlockName = "院标-标题栏-未插入";

        // 11) GBTEXPORTPACK extraction on an isolated side database; the active drawing is never touched.
        private static void RunExportPackTests(Ctx c)
        {
            string root = Path.Combine(Path.GetTempPath(), "gbt-selftest-export-" + Guid.NewGuid().ToString("N"));
            try
            {
                WithSideDb(delegate(Database testDb)
                {
                    BuildExportFixture(testDb);
                    string before = DescribeExportDb(testDb);
                    GbtDwgPackSnapshot s;
                    string error;
                    bool extracted = GbtDwgPackReader.TryExtract(testDb, "院标样图.dwg", out s, out error);
                    if (!c.Check(extracted && s != null, "EXPORT-00 extraction succeeds", error)) return;
                    CheckExportLayers(c, s);
                    CheckExportStyles(c, s);
                    CheckExportBlocks(c, testDb, s);
                    CheckExportFiles(c, root, s);
                    string after = DescribeExportDb(testDb);
                    c.Check(before == after, "EXPORT-07 source database unchanged",
                        before == after ? after : "before: " + before + " after: " + after);
                });
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); }
                catch (IOException ex) { c.Lines.Add("INFO temp folder not removed: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { c.Lines.Add("INFO temp folder not removed: " + ex.Message); }
            }
        }

        private static void CheckExportLayers(Ctx c, GbtDwgPackSnapshot s)
        {
            GbtDwgLayerRecord thick = ExportLayer(s, "STD-粗实线"), center = ExportLayer(s, "STD-中心线");
            GbtDwgLayerRecord trueColor = ExportLayer(s, "BAD-真彩色"), weight = ExportLayer(s, "BAD-线宽");
            GbtDwgLayerRecord zero = ExportLayer(s, "0"), defpoints = ExportLayer(s, "Defpoints");
            c.Check(thick != null && thick.Supported && thick.Aci == 7 && thick.LineWeightHundredthsMm == 50 && thick.UnsupportedReason == "" &&
                    center != null && center.Supported && center.Aci == 1 && center.LineWeightHundredthsMm == 25 && !center.IsPlottable &&
                    string.Equals(center.Linetype, "CENTER", StringComparison.OrdinalIgnoreCase),
                "EXPORT-01 supported layers", DescribeExportLayer(thick) + "; " + DescribeExportLayer(center));
            c.Check(trueColor != null && !trueColor.Supported && trueColor.Aci == null && trueColor.ColorMethod == "ByColor" &&
                    weight != null && !weight.Supported && weight.LineWeightHundredthsMm < 0 &&
                    HasExportDiagnostic(s, "LAYER_UNSUPPORTED", "BAD-真彩色") && HasExportDiagnostic(s, "LAYER_UNSUPPORTED", "BAD-线宽"),
                "EXPORT-01 unsupported color and lineweight classified", DescribeExportLayer(trueColor) + "; " + DescribeExportLayer(weight));
            c.Check(zero != null && zero.IsSystem && !zero.Supported && defpoints != null && defpoints.IsSystem && !defpoints.Supported &&
                    HasExportDiagnostic(s, "LAYER_SYSTEM", "0"),
                "EXPORT-01 system layers classified", DescribeExportLayer(zero) + "; " + DescribeExportLayer(defpoints));
        }

        private static void CheckExportStyles(Ctx c, GbtDwgPackSnapshot s)
        {
            GbtDwgTextStyleRecord ttf = s.TextStyles.Find(delegate(GbtDwgTextStyleRecord x) { return x.Name == "STD-仿宋"; });
            GbtDwgTextStyleRecord shx = s.TextStyles.Find(delegate(GbtDwgTextStyleRecord x) { return x.Name == "STD-SHX"; });
            c.Check(ttf != null && FileIs(ttf.FileName, "simfang.ttf") && string.IsNullOrEmpty(ttf.BigFontFileName) && Near(ttf.XScale, 0.7) &&
                    shx != null && FileIs(shx.FileName, "simplex.shx") && FileIs(shx.BigFontFileName, "gbcbig.shx") && !shx.IsShapeFile,
                "EXPORT-02 TTF and SHX+bigfont text styles",
                (ttf == null ? "ttf missing" : ttf.FileName) + "; " + (shx == null ? "shx missing" : shx.FileName + "+" + shx.BigFontFileName));

            GbtDwgDimStyleRecord aligned = s.DimStyles.Find(delegate(GbtDwgDimStyleRecord x) { return x.Name == "STD-DIM-ALIGNED"; });
            GbtDwgDimStyleRecord horizontal = s.DimStyles.Find(delegate(GbtDwgDimStyleRecord x) { return x.Name == "STD-DIM-HORIZONTAL"; });
            c.Check(aligned != null && !aligned.Dimtih && !aligned.Dimtoh && Near(aligned.Dimscale, 50) && Near(aligned.Dimtxt, 3.5) &&
                    aligned.Dimdec == 1 && aligned.TextStyleName == "STD-仿宋" &&
                    HasExportDiagnostic(s, "DIMSTYLE_TEXT_DIRECTION", "STD-DIM-ALIGNED") &&
                    horizontal != null && horizontal.Dimtih && horizontal.Dimtoh &&
                    !HasExportDiagnostic(s, "DIMSTYLE_TEXT_DIRECTION", "STD-DIM-HORIZONTAL"),
                "EXPORT-03 dimension styles keep raw values and text direction",
                aligned == null || horizontal == null ? "missing" : "aligned=" + aligned.Dimtih + "/" + aligned.Dimtoh + " scale=" + F(aligned.Dimscale) +
                    " style=" + aligned.TextStyleName + "; horizontal=" + horizontal.Dimtih + "/" + horizontal.Dimtoh);
        }

        private static void CheckExportBlocks(Ctx c, Database testDb, GbtDwgPackSnapshot s)
        {
            int references = -1;
            Inspect(testDb, delegate(Transaction tr)
            {
                var btr = (BlockTableRecord)tr.GetObject(Id(tr, testDb.BlockTableId, ExportBlockName), OpenMode.ForRead);
                references = btr.GetBlockReferenceIds(true, true).Count;
            });
            GbtDwgBlockRecord block = s.Blocks.Find(delegate(GbtDwgBlockRecord x) { return x.Name == ExportBlockName; });
            if (!c.Check(block != null && references == 0 && block.Attributes.Count == 4, "EXPORT-04 uninserted title block found",
                "references=" + references + " attributes=" + (block == null ? "missing" : block.Attributes.Count.ToString(Inv)))) return;

            var order = new StringBuilder();
            bool sequential = true;
            for (int i = 0; i < block.Attributes.Count; i++)
            {
                order.Append(i == 0 ? "" : ",").Append(block.Attributes[i].Tag);
                sequential &= block.Attributes[i].Order == i;
            }
            GbtDwgAttrDefRecord first = block.Attributes[0];
            c.Check(sequential && order.ToString() == "TH,TM,GSMC,TH" && first.Prompt == "图号" && first.DefaultValue == "YB-001" &&
                    !first.IsConstant && block.Attributes[1].IsInvisible,
                "EXPORT-04 attribute order, prompt, default and visibility", order.ToString());
            c.Check(block.Attributes[2].IsConstant && HasExportDiagnostic(s, "BLOCK_CONSTANT_ATTRIBUTE", ExportBlockName) &&
                    block.DuplicateTags.Count == 1 && block.DuplicateTags[0] == "TH" && HasExportDiagnostic(s, "BLOCK_DUPLICATE_TAG", ExportBlockName),
                "EXPORT-05 constant and duplicate-tag diagnostics", "duplicates=" + string.Join(",", block.DuplicateTags.ToArray()));
        }

        private static void CheckExportFiles(Ctx c, string root, GbtDwgPackSnapshot s)
        {
            string error, loadError = null;
            GbtDwgPackSnapshot loaded = null;
            string main = Path.Combine(root, GbtDwgPackSnapshot.SnapshotFileName);
            bool written = GbtDwgPackSnapshot.TryWrite(root, s, out error);
            bool ok = written && GbtDwgPackSnapshot.TryLoadSnapshot(root, out loaded, out loadError) &&
                Convert.ToBase64String(GbtDwgPackSnapshot.Serialize(loaded)) == Convert.ToBase64String(File.ReadAllBytes(main)) &&
                Directory.GetFileSystemEntries(root).Length == 2 && File.Exists(Path.Combine(root, GbtDwgPackSnapshot.ReportFileName));
            if (!c.Check(ok, "EXPORT-06 write and strict readback round trip", error ?? loadError)) return;

            byte[] original = File.ReadAllBytes(main);
            string conflictError, emptyError;
            bool conflictRejected = !GbtDwgPackSnapshot.TryWrite(root, s, out conflictError) &&
                Convert.ToBase64String(original) == Convert.ToBase64String(File.ReadAllBytes(main)) && Directory.GetFileSystemEntries(root).Length == 2;
            bool emptyRejected = !GbtDwgPackSnapshot.TryWrite("  ", s, out emptyError) && !string.IsNullOrEmpty(emptyError);
            c.Check(conflictRejected && emptyRejected, "EXPORT-08 non-empty directory and empty path rejected", conflictError + " | " + emptyError);
            GbtDwgPackSnapshot none;
            string nullError;
            c.Check(!GbtDwgPackReader.TryExtract(null, "", out none, out nullError) && none == null && !string.IsNullOrEmpty(nullError),
                "EXPORT-08 missing database gives a diagnostic", nullError);
        }

        private static void BuildExportFixture(Database db)
        {
            Read(db, delegate(Transaction tr)
            {
                ObjectId center = Id(tr, db.LinetypeTableId, "CENTER");
                if (center.IsNull)
                {
                    // Only the name matters here; acadiso.lin may be unavailable in a headless host.
                    var linetype = new LinetypeTableRecord { Name = "CENTER" };
                    center = ((LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForWrite)).Add(linetype);
                    tr.AddNewlyCreatedDBObject(linetype, true);
                }
                AddExportLayer(tr, db, "STD-粗实线", Color.FromColorIndex(ColorMethod.ByAci, 7), db.ContinuousLinetype, 50, true);
                AddExportLayer(tr, db, "STD-中心线", Color.FromColorIndex(ColorMethod.ByAci, 1), center, 25, false);
                AddExportLayer(tr, db, "BAD-真彩色", Color.FromRgb(12, 34, 56), db.ContinuousLinetype, 25, true);
                AddExportLayer(tr, db, "BAD-线宽", Color.FromColorIndex(ColorMethod.ByAci, 3), db.ContinuousLinetype, -3, true); // -3 = Default
                if (Id(tr, db.LayerTableId, "Defpoints").IsNull)
                    AddExportLayer(tr, db, "Defpoints", Color.FromColorIndex(ColorMethod.ByAci, 7), db.ContinuousLinetype, 25, false);

                ObjectId ttf = AddExportTextStyle(tr, db, new TextStyleTableRecord { Name = "STD-仿宋", FileName = "simfang.ttf", XScale = 0.7 });
                AddExportTextStyle(tr, db, new TextStyleTableRecord { Name = "STD-SHX", FileName = "simplex.shx", BigFontFileName = "gbcbig.shx" });
                AddExportDimStyle(tr, db, "STD-DIM-ALIGNED", ttf, false);
                AddExportDimStyle(tr, db, "STD-DIM-HORIZONTAL", ttf, true);

                ObjectId block = CreateBlock(tr, db, ExportBlockName);
                Append(tr, block, new Line(new Point3d(0, 0, 0), new Point3d(180, 0, 0)));
                Append(tr, block, new AttributeDefinition(new Point3d(0, 0, 0), "YB-001", "TH", "图号", ttf) { Height = 3.5 });
                Append(tr, block, new AttributeDefinition(new Point3d(0, 8, 0), "图名", "TM", "图名", ttf) { Height = 3.5, Invisible = true });
                Append(tr, block, new AttributeDefinition(new Point3d(0, 16, 0), "某设计院", "GSMC", "", ttf) { Height = 3.5, Constant = true });
                Append(tr, block, new AttributeDefinition(new Point3d(0, 24, 0), "", "TH", "图号（重复）", ttf) { Height = 3.5 });
                return 0;
            });
        }

        private static void AddExportLayer(Transaction tr, Database db, string name, Color color, ObjectId linetype, int lineWeight, bool plottable)
        {
            var layer = new LayerTableRecord { Name = name };
            ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite)).Add(layer);
            tr.AddNewlyCreatedDBObject(layer, true);
            layer.Color = color;
            layer.LinetypeObjectId = linetype;
            layer.LineWeight = (LineWeight)lineWeight;
            // Defpoints is always non-plottable and some hosts refuse the assignment.
            if (!string.Equals(name, "Defpoints", StringComparison.OrdinalIgnoreCase)) layer.IsPlottable = plottable;
        }

        private static ObjectId AddExportTextStyle(Transaction tr, Database db, TextStyleTableRecord style)
        {
            ObjectId id = ((TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite)).Add(style);
            tr.AddNewlyCreatedDBObject(style, true);
            return id;
        }

        private static void AddExportDimStyle(Transaction tr, Database db, string name, ObjectId textStyle, bool horizontal)
        {
            var style = new DimStyleTableRecord { Name = name };
            ((DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForWrite)).Add(style);
            tr.AddNewlyCreatedDBObject(style, true);
            style.Dimscale = 50;
            style.Dimtxt = 3.5;
            style.Dimdec = 1;
            style.Dimtxsty = textStyle;
            style.Dimtih = horizontal;
            style.Dimtoh = horizontal;
        }

        /// <summary>Table sizes, total block content and current settings of a database, as one comparable line.</summary>
        private static string DescribeExportDb(Database db)
        {
            return Read(db, delegate(Transaction tr)
            {
                int layers = 0, linetypes = 0, textStyles = 0, dimStyles = 0, blocks = 0, entities = 0;
                foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead)) layers++;
                foreach (ObjectId id in (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead)) linetypes++;
                foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead)) textStyles++;
                foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead)) dimStyles++;
                foreach (ObjectId id in (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)) { blocks++; entities += CountIds(tr, id); }
                return "layers=" + layers + " linetypes=" + linetypes + " textstyles=" + textStyles + " dimstyles=" + dimStyles +
                    " blocks=" + blocks + " entities=" + entities + " Dimstyle=" + db.Dimstyle.Handle + " Clayer=" + db.Clayer.Handle +
                    " Textstyle=" + db.Textstyle.Handle;
            });
        }

        private static GbtDwgLayerRecord ExportLayer(GbtDwgPackSnapshot s, string name)
        {
            return s.Layers.Find(delegate(GbtDwgLayerRecord x) { return string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase); });
        }

        private static string DescribeExportLayer(GbtDwgLayerRecord x)
        {
            return x == null ? "missing" : x.Name + " " + x.ColorMethod + "/" + (x.Aci.HasValue ? x.Aci.Value.ToString(Inv) : "-") + " " + x.Linetype +
                " lw=" + x.LineWeightHundredthsMm.ToString(Inv) + (x.Supported ? " supported" : " unsupported: " + x.UnsupportedReason);
        }

        private static bool HasExportDiagnostic(GbtDwgPackSnapshot s, string code, string target)
        {
            return s.Diagnostics.Exists(delegate(GbtDwgDiagnostic x)
            {
                return x.Code == code && string.Equals(x.Target, target, StringComparison.OrdinalIgnoreCase);
            });
        }
    }
}
