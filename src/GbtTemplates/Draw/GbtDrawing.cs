using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

#if AUTOCAD
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public enum GbtAction
    {
        InsertFrame,
        ApplyDimStyle,
        InsertSymbol,
        ApplyAll,
        BuildAllDimStyles
    }

    public sealed class GbtFrameInfo
    {
        public Point3d Origin;
        public double Width;
        public double Height;
        public double Scale;
        public string TitleBlockName;
        public int FrameEntityCount;
        public int AttributeCount;
    }

    public static class GbtDrawing
    {
        public const string LayerFrame = "GBT-图框";
        public const string LayerAux = "GBT-辅助";
        public const string LayerTitle = "GBT-标题栏";
        public const string LayerSymbol = "GBT-符号";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static Point3d P(double x, double y) { return new Point3d(x, y, 0); }

        public static string GetDimStyleName(GbtSettings settings)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(settings.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(settings.Paper);
            return "GBT-" + d.Name + "-" + p.Name;
        }

        public static string GetChineseFontFile()
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (File.Exists(Path.Combine(dir, "simfang.ttf"))) return "simfang.ttf";
                if (File.Exists(Path.Combine(dir, "simsun.ttc"))) return "simsun.ttc";
                if (File.Exists(Path.Combine(dir, "simhei.ttf"))) return "simhei.ttf";
            }
            catch { }
            return "simfang.ttf";
        }

        /// <summary>Creates/opens the text style used by dimension text, title block and symbols.</summary>
        public static ObjectId EnsureChineseTextStyle(Transaction tr, Database db)
        {
            const string name = "GBT-仿宋";
            TextStyleTable table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];

            table.UpgradeOpen();
            var record = new TextStyleTableRecord { Name = name, FileName = GetChineseFontFile() };
            ObjectId id = table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }

        public static ObjectId ApplyDimStyle(Transaction tr, Database db, GbtSettings s, out string styleName)
        {
            s.Normalize();
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            styleName = GetDimStyleName(s);
            ObjectId textStyleId = EnsureChineseTextStyle(tr, db);

            DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
            DimStyleTableRecord record;
            if (table.Has(styleName))
            {
                record = (DimStyleTableRecord)tr.GetObject(table[styleName], OpenMode.ForWrite);
            }
            else
            {
                table.UpgradeOpen();
                record = new DimStyleTableRecord { Name = styleName };
                ObjectId id = table.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
            }

            record.Dimscale = s.Scale;
            record.Dimtxt = s.DimTextHeight;
            record.Dimasz = s.DimArrowSize;
            record.Dimexe = s.DimExtendBeyond;
            record.Dimexo = s.DimOffsetFromOrigin;
            record.Dimgap = s.DimTextGap;
            record.Dimdec = s.DimDecimals;
            record.Dimtsz = s.DimTickSize;
            record.Dimlunit = 2;          // decimal
            record.Dimdsep = '.';
            record.Dimlfac = 1.0;
            record.Dimtad = 1;            // text above dimension line
            record.Dimtih = true;         // aligned with dimension line (inside)
            record.Dimtoh = true;         // aligned with dimension line (outside)
            record.Dimtix = true;         // always place text between extension lines
            record.Dimtofl = false;
            record.Dimatfit = 3;          // best fit
            record.Dimjust = 0;
            record.Dimzin = 8;            // suppress trailing zeros
            record.Dimtxsty = textStyleId;
            record.Dimblk = ObjectId.Null;
            record.Dimblk1 = ObjectId.Null;
            record.Dimblk2 = ObjectId.Null;

            if (s.SetDimStyleCurrent && db.Dimstyle != record.ObjectId)
            {
                db.Dimstyle = record.ObjectId;
            }

            return record.ObjectId;
        }

        /// <summary>
        /// Builds (or refreshes) the complete built-in dimension-style library:
        /// every discipline x every paper size, 1:1 base settings, without
        /// changing the drawing's current dimension style.
        /// </summary>
        public static int BuildAllDimStyles(Transaction tr, Database db)
        {
            int count = 0;
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
            {
                foreach (PaperSpec p in GbtCatalog.Papers)
                {
                    DimPreset dim = GbtCatalog.GetDimPreset(d, p, 1);
                    var s = new GbtSettings
                    {
                        Discipline = d.Name,
                        Paper = p.Name,
                        Landscape = true,
                        Scale = 1,
                        ShowOuterBorder = true,
                        ShowTitleBlock = true,
                        MarginLeft = p.DefaultLeft,
                        MarginRight = p.DefaultRight,
                        MarginTop = p.DefaultTop,
                        MarginBottom = p.DefaultBottom,
                        Fields = GbtCatalog.CreateDefaultFields(d, p, 1),
                        ApplyDimStyle = true,
                        SetDimStyleCurrent = false,
                        DimTextHeight = dim.TextHeight,
                        DimArrowSize = dim.ArrowSize,
                        DimExtendBeyond = dim.ExtendBeyond,
                        DimOffsetFromOrigin = dim.OffsetFromOrigin,
                        DimTextGap = dim.TextGap,
                        DimDecimals = dim.Decimals,
                        DimTickSize = dim.TickSize,
                        TitleTextHeight = dim.TextHeight,
                    };
                    string styleName;
                    ApplyDimStyle(tr, db, s, out styleName);
                    count++;
                }
            }
            return count;
        }

        private static ObjectId EnsureLayer(Transaction tr, Database db, string name, LineWeight weight)
        {
            LayerTable table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];

            table.UpgradeOpen();
            var record = new LayerTableRecord { Name = name, LineWeight = weight };
            ObjectId id = table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }

        private static Line AddLine(Transaction tr, BlockTableRecord target, double x1, double y1, double x2, double y2, string layer)
        {
            var line = new Line(P(x1, y1), P(x2, y2)) { Layer = layer };
            target.AppendEntity(line);
            tr.AddNewlyCreatedDBObject(line, true);
            return line;
        }

        private static Circle AddCircle(Transaction tr, BlockTableRecord target, double cx, double cy, double radius, string layer)
        {
            var circle = new Circle(P(cx, cy), new Vector3d(0, 0, 1), radius) { Layer = layer };
            target.AppendEntity(circle);
            tr.AddNewlyCreatedDBObject(circle, true);
            return circle;
        }

        private static Arc AddArc(Transaction tr, BlockTableRecord target, double cx, double cy, double radius, double startDeg, double endDeg, string layer)
        {
            var arc = new Arc(P(cx, cy), radius, startDeg * Math.PI / 180.0, endDeg * Math.PI / 180.0) { Layer = layer };
            target.AppendEntity(arc);
            tr.AddNewlyCreatedDBObject(arc, true);
            return arc;
        }

        private static DBText AddText(Transaction tr, BlockTableRecord target, string text, double x, double y,
            double height, string layer, ObjectId textStyleId, bool centered = false, double widthFactor = 1.0)
        {
            var item = new DBText
            {
                Layer = layer,
                TextStyleId = textStyleId,
                Height = height,
                TextString = text ?? "",
                WidthFactor = widthFactor,
            };
            if (centered)
            {
                item.HorizontalMode = TextHorizontalMode.TextCenter;
                item.VerticalMode = TextVerticalMode.TextVerticalMid;
                item.AlignmentPoint = P(x, y);
            }
            else
            {
                item.Position = P(x, y);
            }
            target.AppendEntity(item);
            tr.AddNewlyCreatedDBObject(item, true);
            return item;
        }

        private static void AddRect(Transaction tr, BlockTableRecord target, double x, double y, double w, double h, string layer)
        {
            AddLine(tr, target, x, y, x + w, y, layer);
            AddLine(tr, target, x + w, y, x + w, y + h, layer);
            AddLine(tr, target, x + w, y + h, x, y + h, layer);
            AddLine(tr, target, x, y + h, x, y, layer);
        }

        private static ObjectId EnsureBlock(Transaction tr, Database db, string name)
        {
            BlockTable table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];

            table.UpgradeOpen();
            var block = new BlockTableRecord { Name = name };
            ObjectId id = table.Add(block);
            tr.AddNewlyCreatedDBObject(block, true);
            return id;
        }

        // ------------------------------------------------------------------
        // Title block
        // ------------------------------------------------------------------

        private static string TitleBlockName(DisciplineSpec d, PaperSpec p, double textHeight, string layout)
        {
            int tenth = (int)Math.Round(textHeight * 10.0);
            string layoutCode = layout == "GB四区" ? "GB4" : "GEN";
            return "GBT_TB_" + d.Code + "_" + p.Name + "_T" + tenth.ToString(Inv) + "_" + layoutCode + "_v2";
        }

        public static string GetTitleBlockName(GbtSettings settings)
        {
            return TitleBlockName(GbtCatalog.GetDiscipline(settings.Discipline),
                GbtCatalog.GetPaper(settings.Paper), Math.Max(1.5, settings.TitleTextHeight),
                settings.TitleBlockLayout);
        }

        private static List<AttributeDefinition> GetAttributeDefinitions(Transaction tr, ObjectId blockId)
        {
            var defs = new List<AttributeDefinition>();
            BlockTableRecord record = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
            foreach (ObjectId id in record)
            {
                AttributeDefinition def = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                if (def != null) defs.Add(def);
            }
            defs.Sort(delegate(AttributeDefinition a, AttributeDefinition b) { return string.CompareOrdinal(a.Tag, b.Tag); });
            return defs;
        }

        private static ObjectId EnsureTitleBlockDefinition(Transaction tr, Database db, GbtSettings s, ObjectId textStyleId)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            double textHeight = Math.Max(1.5, s.TitleTextHeight);
            string name = TitleBlockName(d, p, textHeight, s.TitleBlockLayout);

            BlockTable table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];

            ObjectId unit = EnsureLayer(tr, db, LayerTitle, LineWeight.LineWeight025);
            ObjectId blockId = EnsureBlock(tr, db, name);
            BlockTableRecord block = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite);

            if (s.TitleBlockLayout == "GB四区")
            {
                BuildGbTitleBlock(tr, block, s, textHeight, textStyleId);
                return blockId;
            }

            const double W = 180.0;
            const double H = 56.0;
            const double rowH = H / 6.0;
            AddRect(tr, block, 0, 0, W, H, LayerTitle);

            // Six rows, two label/value pairs per row.
            for (int r = 1; r < 6; r++)
            {
                double y = r * rowH;
                AddLine(tr, block, 0, y, W, y, LayerTitle);
            }
            AddLine(tr, block, 24, 0, 24, H, LayerTitle);
            AddLine(tr, block, 90, 0, 90, H, LayerTitle);
            AddLine(tr, block, 114, 0, 114, H, LayerTitle);

            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    int i = r * 2 + c;
                    if (i >= d.Fields.Length) break;
                    string label = d.Fields[i];
                    double colX = c == 0 ? 0.0 : 90.0;
                    double baseY = r * rowH + (rowH - textHeight) * 0.5 + textHeight * 0.12;
                    AddText(tr, block, label, colX + 1.5, baseY, textHeight, LayerTitle, textStyleId, false, 0.76);

                    string tag = "F" + (i + 1).ToString("00", Inv);
                    var def = new AttributeDefinition(P(colX + 25.5, baseY), "", tag, label, textStyleId)
                    {
                        Height = textHeight,
                        WidthFactor = 0.78,
                        Layer = LayerTitle,
                    };
                    block.AppendEntity(def);
                    tr.AddNewlyCreatedDBObject(def, true);
                }
            }
            return blockId;
        }

        private static string FirstFieldLabel(GbtSettings s, params string[] candidates)
        {
            foreach (string c in candidates)
                if (s.Fields.ContainsKey(c)) return c;
            return candidates[0];
        }

        private static void AddTitleAttr(Transaction tr, BlockTableRecord block, ref int index,
            double x, double y, double height, double widthFactor, string prompt, ObjectId textStyleId)
        {
            index++;
            string tag = "F" + index.ToString("00", Inv);
            var def = new AttributeDefinition(P(x, y), "", tag, prompt, textStyleId)
            {
                Height = height,
                WidthFactor = widthFactor,
                Layer = LayerTitle,
            };
            block.AppendEntity(def);
            tr.AddNewlyCreatedDBObject(def, true);
        }

        /// <summary>
        /// GB/T 10609.1-style four-zone title block: change area and signature
        /// area on the left, name/code area on the right, and a compact
        /// other-information strip (scale/date) at the bottom right.
        /// Still 180 x 56 mm and one reusable native block with attributes.
        /// </summary>
        private static void BuildGbTitleBlock(Transaction tr, BlockTableRecord block, GbtSettings s,
            double textHeight, ObjectId textStyleId)
        {
            const double W = 180.0;
            const double H = 56.0;
            const double Left = 62.0;
            AddRect(tr, block, 0, 0, W, H, LayerTitle);
            AddLine(tr, block, Left, 0, Left, H, LayerTitle);

            // ---- Change area (left top, 4 rows of 7 mm) ------------------
            double[] changeCols = { 0, 8, 16, 24, 44, 54, 62 };
            for (int r = 0; r < 4; r++)
                AddLine(tr, block, 0, 28 + r * 7, Left, 28 + r * 7, LayerTitle);
            for (int c = 1; c < changeCols.Length - 1; c++)
                AddLine(tr, block, changeCols[c], 28, changeCols[c], 56, LayerTitle);

            string[] headers = { "标记", "处数", "分区", "更改文件号", "签名", "日期" };
            double headerTextH = Math.Max(1.8, textHeight * 0.72);
            for (int i = 0; i < headers.Length; i++)
            {
                double cx = (changeCols[i] + changeCols[i + 1]) * 0.5;
                AddText(tr, block, headers[i], cx, 52.5, headerTextH, LayerTitle, textStyleId, true, 0.72);
            }

            // ---- Signature area (left bottom, 4 rows of 7 mm) -----------
            AddLine(tr, block, 22, 0, 22, 28, LayerTitle);
            for (int r = 1; r < 4; r++)
                AddLine(tr, block, 0, r * 7, Left, r * 7, LayerTitle);

            string[] roleLabels =
            {
                FirstFieldLabel(s, "设计", "测量"),
                FirstFieldLabel(s, "校对", "校核", "绘图"),
                FirstFieldLabel(s, "审核", "检查"),
                FirstFieldLabel(s, "批准", "审定"),
            };
            int attrIndex = 0;
            double roleTextH = Math.Max(1.9, textHeight * 0.8);
            for (int i = 0; i < 4; i++)
            {
                double rowBottom = (3 - i) * 7;
                double labelY = rowBottom + (7 - roleTextH) * 0.5 + roleTextH * 0.12;
                AddText(tr, block, roleLabels[i], 1.5, labelY, roleTextH, LayerTitle, textStyleId, false, 0.85);
                AddTitleAttr(tr, block, ref attrIndex, 24, labelY, textHeight * 0.9, 0.78, roleLabels[i], textStyleId);
            }

            // ---- Name / code area (right, 118 mm) ------------------------
            const double LabelRight = 84.0;
            AddLine(tr, block, LabelRight, 0, LabelRight, H, LayerTitle);
            AddLine(tr, block, Left, 46, W, 46, LayerTitle);
            AddLine(tr, block, Left, 32, W, 32, LayerTitle);
            AddLine(tr, block, Left, 18, W, 18, LayerTitle);
            AddLine(tr, block, Left, 8, W, 8, LayerTitle);

            string unitLabel = FirstFieldLabel(s, "单位名称", "设计单位", "勘察单位", "测绘单位", "制造单位");
            string projectLabel = FirstFieldLabel(s, "工程名称", "项目名称", "产品名称", "矿山名称");
            string nameLabel = FirstFieldLabel(s, "图样名称", "图名");
            string codeLabel = FirstFieldLabel(s, "图样代号", "图号");

            double labelTextH = Math.Max(1.9, textHeight * 0.8);
            AddText(tr, block, unitLabel, 63.5, 46 + (10 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, ref attrIndex, 86.5, 46 + (10 - textHeight) * 0.5 + textHeight * 0.12,
                textHeight, 0.8, unitLabel, textStyleId);

            double projectTextH = Math.Min(6.0, textHeight * 1.12);
            AddText(tr, block, projectLabel, 63.5, 32 + (14 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.78);
            AddTitleAttr(tr, block, ref attrIndex, 86.5, 32 + (14 - projectTextH) * 0.5 + projectTextH * 0.12,
                projectTextH, 0.8, projectLabel, textStyleId);

            double nameTextH = Math.Min(6.5, textHeight * 1.35);
            AddText(tr, block, nameLabel, 63.5, 18 + (14 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, ref attrIndex, 86.5, 18 + (14 - nameTextH) * 0.5 + nameTextH * 0.12,
                nameTextH, 0.8, nameLabel, textStyleId);

            AddText(tr, block, codeLabel, 63.5, 8 + (10 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, ref attrIndex, 86.5, 8 + (10 - textHeight) * 0.5 + textHeight * 0.12,
                textHeight, 0.8, codeLabel, textStyleId);

            // ---- Other information strip: scale + date -------------------
            AddLine(tr, block, 120, 0, 120, 8, LayerTitle);
            AddLine(tr, block, 140, 0, 140, 8, LayerTitle);
            double bottomTextH = Math.Max(1.9, textHeight * 0.85);
            double bottomY = (8 - bottomTextH) * 0.5 + bottomTextH * 0.12;
            AddText(tr, block, "比例", 63.5, bottomY, labelTextH, LayerTitle, textStyleId, false, 0.85);
            AddTitleAttr(tr, block, ref attrIndex, 86.0, bottomY, bottomTextH, 0.8, "比例", textStyleId);
            AddText(tr, block, "日期", 121.5, bottomY, labelTextH, LayerTitle, textStyleId, false, 0.85);
            AddTitleAttr(tr, block, ref attrIndex, 142.0, bottomY, bottomTextH, 0.8, "日期", textStyleId);
        }

        private static BlockReference InsertTitleBlock(Transaction tr, BlockTableRecord space, Database db,
            GbtSettings s, double x, double y, ObjectId textStyleId, out int attributeCount)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            ObjectId blockId = EnsureTitleBlockDefinition(tr, db, s, textStyleId);
            List<AttributeDefinition> defs = GetAttributeDefinitions(tr, blockId);

            var reference = new BlockReference(P(x, y), blockId)
            {
                Layer = LayerTitle,
                ScaleFactors = new Scale3d(s.Scale, s.Scale, s.Scale),
            };
            space.AppendEntity(reference);
            tr.AddNewlyCreatedDBObject(reference, true);

            attributeCount = 0;
            foreach (AttributeDefinition def in defs)
            {
                string label = def.Prompt;
                string value = "";
                if (!string.IsNullOrEmpty(label) && s.Fields.ContainsKey(label)) value = s.Fields[label] ?? "";

                // AttributeReference position is in WCS; SetAttributeFromBlock applies
                // the block reference transform (including scale) for us.
                var att = new AttributeReference();
                att.SetAttributeFromBlock(def, reference.BlockTransform);
                att.TextString = value;
                reference.AttributeCollection.AppendAttribute(att);
                tr.AddNewlyCreatedDBObject(att, true);
                attributeCount++;
            }
            return reference;
        }

        // ------------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------------

        public static GbtFrameInfo CreateFrame(Transaction tr, Database db, GbtSettings s, Point3d origin)
        {
            s.Normalize();
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            double S = s.Scale;
            double width = (s.Landscape ? p.Width : p.Height) * S;
            double height = (s.Landscape ? p.Height : p.Width) * S;
            double left = s.MarginLeft * S;
            double right = s.MarginRight * S;
            double top = s.MarginTop * S;
            double bottom = s.MarginBottom * S;
            double innerW = width - left - right;
            double innerH = height - top - bottom;

            if (innerW < 20 || innerH < 20)
                throw new InvalidOperationException("图框边距过大：内框宽度或高度不足。请减小边距。");
            if (s.ShowTitleBlock && (innerW < GbtCatalog.TitleBlockWidth * S || innerH < GbtCatalog.TitleBlockHeight * S))
                throw new InvalidOperationException("当前内框小于 180×56（打印 mm），无法放置标题栏。请减小边距、换大图幅或关闭标题栏。");

            EnsureLayer(tr, db, LayerFrame, LineWeight.LineWeight050);
            EnsureLayer(tr, db, LayerAux, LineWeight.LineWeight025);
            EnsureLayer(tr, db, LayerTitle, LineWeight.LineWeight025);
            ObjectId textStyleId = EnsureChineseTextStyle(tr, db);

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            int before = CountBlockEntities(space);

            if (s.ShowOuterBorder)
            {
                AddLine(tr, space, origin.X, origin.Y, origin.X + width, origin.Y, LayerAux);
                AddLine(tr, space, origin.X + width, origin.Y, origin.X + width, origin.Y + height, LayerAux);
                AddLine(tr, space, origin.X + width, origin.Y + height, origin.X, origin.Y + height, LayerAux);
                AddLine(tr, space, origin.X, origin.Y + height, origin.X, origin.Y, LayerAux);
            }

            double ix1 = origin.X + left;
            double iy1 = origin.Y + bottom;
            double ix2 = origin.X + width - right;
            double iy2 = origin.Y + height - top;
            AddLine(tr, space, ix1, iy1, ix2, iy1, LayerFrame);
            AddLine(tr, space, ix2, iy1, ix2, iy2, LayerFrame);
            AddLine(tr, space, ix2, iy2, ix1, iy2, LayerFrame);
            AddLine(tr, space, ix1, iy2, ix1, iy1, LayerFrame);

            var info = new GbtFrameInfo
            {
                Origin = origin,
                Width = width,
                Height = height,
                Scale = S,
                FrameEntityCount = CountBlockEntities(space) - before,
            };

            if (s.ShowTitleBlock)
            {
                double tbX = origin.X + width - right - GbtCatalog.TitleBlockWidth * S;
                double tbY = iy1;
                int attCount;
                InsertTitleBlock(tr, space, db, s, tbX, tbY, textStyleId, out attCount);
                info.TitleBlockName = TitleBlockName(d, p, Math.Max(1.5, s.TitleTextHeight), s.TitleBlockLayout);
                info.AttributeCount = attCount;
            }
            return info;
        }

        private static int CountBlockEntities(BlockTableRecord block)
        {
            int count = 0;
            foreach (ObjectId id in block) count++;
            return count;
        }

        // ------------------------------------------------------------------
        // Symbols
        // ------------------------------------------------------------------

        public static string SymbolBlockName(string key)
        {
            return "GBT_SYM_" + (key ?? "index").ToUpperInvariant() + "_v1";
        }

        private static ObjectId EnsureSymbolBlock(Transaction tr, Database db, string key, ObjectId textStyleId)
        {
            string name = SymbolBlockName(key);
            BlockTable table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];

            EnsureLayer(tr, db, LayerSymbol, LineWeight.LineWeight025);
            ObjectId blockId = EnsureBlock(tr, db, name);
            BlockTableRecord b = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite);
            const string L = LayerSymbol;

            switch ((key ?? "index").ToLowerInvariant())
            {
                case "index":
                    AddCircle(tr, b, 0, 0, 4.5, L);
                    AddLine(tr, b, -4.5, 0, 4.5, 0, L);
                    AddText(tr, b, "1", 0, 2.2, 2.8, L, textStyleId, true);
                    AddText(tr, b, "A", 0, -2.2, 2.8, L, textStyleId, true);
                    break;

                case "elevation":
                    AddLine(tr, b, 0, 0, -3, 3, L);
                    AddLine(tr, b, -3, 3, 3, 3, L);
                    AddLine(tr, b, 3, 3, 0, 0, L);
                    AddLine(tr, b, 3, 3, 22, 3, L);
                    AddText(tr, b, "±0.000", 4.5, 4.5, 2.8, L, textStyleId);
                    break;

                case "datum":
                    AddRect(tr, b, 0, 0, 6, 6, L);
                    AddText(tr, b, "A", 3, 3, 3.2, L, textStyleId, true);
                    AddLine(tr, b, 3, 6, 3, 13, L);
                    AddLine(tr, b, 0, 13, 6, 13, L);
                    break;

                case "roughness":
                    AddLine(tr, b, 0, 8, 4, 1, L);
                    AddLine(tr, b, 4, 1, 15, 15, L);
                    AddLine(tr, b, 4, 6, 22, 6, L);
                    AddText(tr, b, "Ra 3.2", 8, 8, 2.8, L, textStyleId);
                    break;

                case "tolerance":
                    AddRect(tr, b, 0, 0, 38, 7, L);
                    AddLine(tr, b, 10, 0, 10, 7, L);
                    AddLine(tr, b, 24, 0, 24, 7, L);
                    AddText(tr, b, "⊥", 5, 3.5, 3.4, L, textStyleId, true);
                    AddText(tr, b, "0.02", 17, 3.5, 2.8, L, textStyleId, true);
                    AddText(tr, b, "A", 31, 3.5, 3.0, L, textStyleId, true);
                    break;

                case "section":
                    AddLine(tr, b, 0, 0, 0, 13, L);
                    AddLine(tr, b, 1.2, 0, 1.2, 13, L);
                    AddLine(tr, b, 0, 13, 5, 13, L);
                    AddText(tr, b, "1", 7, 10, 3.2, L, textStyleId);
                    break;

                case "coord":
                    AddCircle(tr, b, 0, 0, 1.2, L);
                    AddLine(tr, b, -3, 0, 3, 0, L);
                    AddLine(tr, b, 0, -3, 0, 3, L);
                    AddText(tr, b, "X=0.000", 4, 2.4, 2.6, L, textStyleId);
                    AddText(tr, b, "Y=0.000", 4, -2.4, 2.6, L, textStyleId);
                    break;

                case "north":
                    AddCircle(tr, b, 0, 0, 7, L);
                    AddLine(tr, b, 0, -5, 0, 8, L);
                    AddLine(tr, b, 0, 8, -2.2, 3.5, L);
                    AddLine(tr, b, 0, 8, 2.2, 3.5, L);
                    AddText(tr, b, "N", 0, 11, 3.2, L, textStyleId, true);
                    break;

                case "axis":
                    AddCircle(tr, b, 0, 0, 4.2, L);
                    AddText(tr, b, "1", 0, 0, 3.4, L, textStyleId, true);
                    AddLine(tr, b, 0, -4.2, 0, -10, L);
                    break;

                case "equip_tag":
                    AddCircle(tr, b, 0, 0, 9, L);
                    AddText(tr, b, "V-101", 0, 0, 3.2, L, textStyleId, true);
                    break;

                case "flow":
                    AddLine(tr, b, 0, 0, 20, 0, L);
                    AddLine(tr, b, 20, 0, 14, 2.4, L);
                    AddLine(tr, b, 20, 0, 14, -2.4, L);
                    break;

                case "valve":
                    AddLine(tr, b, -12, 0, -5, 0, L);
                    AddLine(tr, b, 5, 0, 12, 0, L);
                    AddLine(tr, b, -5, 0, 0, 4, L);
                    AddLine(tr, b, 0, 4, 0, -4, L);
                    AddLine(tr, b, 0, -4, -5, 0, L);
                    AddLine(tr, b, 5, 0, 0, 4, L);
                    AddLine(tr, b, 0, 0, 5, -4, L);
                    AddLine(tr, b, 0, 0, 0, 7, L);
                    AddLine(tr, b, -3, 7, 3, 7, L);
                    break;

                case "ground":
                    AddLine(tr, b, 0, 11, 0, 0, L);
                    AddLine(tr, b, -4.5, 0, 4.5, 0, L);
                    AddLine(tr, b, -2.8, -2.2, 2.8, -2.2, L);
                    AddLine(tr, b, -1.2, -4.4, 1.2, -4.4, L);
                    break;

                case "lamp":
                    AddCircle(tr, b, 0, 0, 4.2, L);
                    AddLine(tr, b, -3, -3, 3, 3, L);
                    AddLine(tr, b, -3, 3, 3, -3, L);
                    AddLine(tr, b, 0, 4.2, 0, 9, L);
                    break;

                case "switch":
                    AddLine(tr, b, -7, 0, -1.5, 0, L);
                    AddLine(tr, b, -1.5, 0, 4, 5, L);
                    AddCircle(tr, b, -1.5, 0, 0.8, L);
                    AddLine(tr, b, 4, 0, 7, 0, L);
                    break;

                case "weld":
                    AddLine(tr, b, -8, 0, 26, 0, L);
                    AddLine(tr, b, -8, 0, -15, -5, L);
                    AddLine(tr, b, -15, -5, -10, -5, L);
                    AddLine(tr, b, 4, 0, 12, 5, L);
                    AddLine(tr, b, 12, 5, 12, 0, L);
                    AddText(tr, b, "6", 15, 1.2, 2.8, L, textStyleId);
                    break;

                case "breakline":
                    AddLine(tr, b, -9, -5, -5, 5, L);
                    AddLine(tr, b, -5, 5, -1, -5, L);
                    AddLine(tr, b, -1, -5, 3, 5, L);
                    AddLine(tr, b, 3, 5, 7, -5, L);
                    AddLine(tr, b, 7, -5, 11, 5, L);
                    break;

                case "centerline":
                    AddLine(tr, b, -15, 0, -8, 0, L);
                    AddLine(tr, b, -6, 0, -5.5, 0, L);
                    AddLine(tr, b, -3, 0, 4, 0, L);
                    AddLine(tr, b, 6, 0, 6.5, 0, L);
                    AddLine(tr, b, 9, 0, 16, 0, L);
                    AddLine(tr, b, 0, -3, 0, 3, L);
                    AddText(tr, b, "CL", -3, 4, 2.6, L, textStyleId);
                    break;

                case "manhole":
                    AddCircle(tr, b, 0, 0, 5.5, L);
                    AddLine(tr, b, -11, 0, 11, 0, L);
                    AddLine(tr, b, 0, -8, 0, 8, L);
                    AddCircle(tr, b, 0, 0, 1.8, L);
                    break;

                case "hydrant":
                    AddCircle(tr, b, 0, 0, 4.5, L);
                    AddLine(tr, b, 0, 4.5, 0, 12, L);
                    AddLine(tr, b, -5, 9, 5, 9, L);
                    AddLine(tr, b, -3, 12, 3, 12, L);
                    AddLine(tr, b, -3, 0, 3, 0, L);
                    break;

                case "sprinkler":
                    AddCircle(tr, b, 0, 0, 1.7, L);
                    AddLine(tr, b, 0, 0, 0, 9, L);
                    AddLine(tr, b, -5, 9, 5, 9, L);
                    AddLine(tr, b, -5, 9, -7, 4, L);
                    AddLine(tr, b, 5, 9, 7, 4, L);
                    AddLine(tr, b, 0, 9, 0, 5, L);
                    break;

                case "air_outlet":
                    AddRect(tr, b, -7, -4, 14, 8, L);
                    AddLine(tr, b, -7, -4, 7, 4, L);
                    AddLine(tr, b, -7, 4, 7, -4, L);
                    AddLine(tr, b, -7, 4, -10, 8, L);
                    AddLine(tr, b, 7, 4, 10, 8, L);
                    break;

                case "fan":
                    AddCircle(tr, b, 0, 0, 6.5, L);
                    AddCircle(tr, b, 0, 0, 1.4, L);
                    AddLine(tr, b, 0, 1.4, 0, 6.5, L);
                    AddLine(tr, b, 1.4, 0, 6.5, 0, L);
                    AddLine(tr, b, 0, -1.4, 0, -6.5, L);
                    AddLine(tr, b, -1.4, 0, -6.5, 0, L);
                    break;

                case "pump":
                    AddCircle(tr, b, 0, 0, 6.5, L);
                    AddLine(tr, b, -8, 0, -6.5, 0, L);
                    AddLine(tr, b, 6.5, 0, 9, 0, L);
                    AddLine(tr, b, -2, -3.5, 4, 0, L);
                    AddLine(tr, b, 4, 0, -2, 3.5, L);
                    AddLine(tr, b, -2, 3.5, -2, -3.5, L);
                    break;

                case "instrument":
                    AddCircle(tr, b, 0, 0, 9.5, L);
                    AddText(tr, b, "PI-101", 0, 0, 2.8, L, textStyleId, true);
                    break;

                case "socket":
                    AddArc(tr, b, 0, 0, 5.5, 0, 180, L);
                    AddLine(tr, b, -5.5, 0, 5.5, 0, L);
                    AddLine(tr, b, -1.5, 0, -1.5, 4, L);
                    AddLine(tr, b, 1.5, 0, 1.5, 4, L);
                    break;

                case "distribution_box":
                    AddRect(tr, b, -8, -4.5, 16, 9, L);
                    AddText(tr, b, "AP", 0, 0, 3.0, L, textStyleId, true);
                    break;

                case "water_level":
                    AddLine(tr, b, -3.5, 4, 3.5, 4, L);
                    AddLine(tr, b, -3.5, 4, 0, 0, L);
                    AddLine(tr, b, 0, 0, 3.5, 4, L);
                    AddLine(tr, b, -9, -1.2, 9, -1.2, L);
                    AddLine(tr, b, -7, -2.6, 7, -2.6, L);
                    AddLine(tr, b, -5, -4.0, 5, -4.0, L);
                    AddText(tr, b, "水位", 4.5, 4.5, 2.8, L, textStyleId);
                    break;

                case "slope":
                    AddLine(tr, b, 0, 0, 13, 0, L);
                    AddLine(tr, b, 12, 0, 12, 3.2, L);
                    AddLine(tr, b, 0, 0, 12, 3.2, L);
                    AddText(tr, b, "1%", 3.0, 4.0, 2.8, L, textStyleId);
                    break;

                case "tree":
                    AddCircle(tr, b, 0, 0, 6.5, L);
                    AddCircle(tr, b, 0, 0, 0.8, L);
                    AddLine(tr, b, -2.5, -2.5, -5.5, -5.5, L);
                    AddLine(tr, b, 2.5, -2.5, 5.5, -5.5, L);
                    AddLine(tr, b, -2.5, 2.5, -5.5, 5.5, L);
                    AddLine(tr, b, 2.5, 2.5, 5.5, 5.5, L);
                    break;

                case "shrub":
                    AddCircle(tr, b, -3.0, 0, 3.6, L);
                    AddCircle(tr, b, 3.0, 0, 3.6, L);
                    AddCircle(tr, b, 0, -2.0, 3.8, L);
                    AddCircle(tr, b, 0, 2.0, 3.1, L);
                    break;

                case "nozzle":
                    AddCircle(tr, b, 0, 0, 3.5, L);
                    AddLine(tr, b, 3.5, 0, 13, 0, L);
                    AddLine(tr, b, 13, 4.5, 13, -4.5, L);
                    AddLine(tr, b, 15.5, 4.5, 15.5, -4.5, L);
                    AddText(tr, b, "N1", 0, 5.5, 2.8, L, textStyleId);
                    break;

                case "survey_point":
                    AddLine(tr, b, -4, -3, 0, 4, L);
                    AddLine(tr, b, 0, 4, 4, -3, L);
                    AddLine(tr, b, 4, -3, -4, -3, L);
                    AddCircle(tr, b, 0, -1, 0.8, L);
                    AddText(tr, b, "K1", 5, 1.5, 2.8, L, textStyleId);
                    break;

                case "pile":
                    AddCircle(tr, b, 0, 0, 4.2, L);
                    AddLine(tr, b, -4.2, 0, 4.2, 0, L);
                    AddLine(tr, b, 0, -4.2, 0, 4.2, L);
                    AddText(tr, b, "1", 0, 0, 3.0, L, textStyleId, true);
                    break;
            }
            return blockId;
        }

        public static ObjectId InsertSymbol(Transaction tr, Database db, GbtSettings s, string key, Point3d point)
        {
            s.Normalize();
            EnsureLayer(tr, db, LayerSymbol, LineWeight.LineWeight025);
            ObjectId textStyleId = EnsureChineseTextStyle(tr, db);
            ObjectId blockId = EnsureSymbolBlock(tr, db, key, textStyleId);
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var reference = new BlockReference(point, blockId)
            {
                Layer = LayerSymbol,
                ScaleFactors = new Scale3d(s.Scale, s.Scale, s.Scale),
            };
            space.AppendEntity(reference);
            tr.AddNewlyCreatedDBObject(reference, true);
            return reference.ObjectId;
        }
    }
}
