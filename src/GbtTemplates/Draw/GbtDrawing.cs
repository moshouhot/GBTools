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
    public sealed class GbtFrameInfo
    {
        public Point3d Origin;
        public double Width;
        public double Height;
        public double Scale;
        public string TitleBlockName;
        public int FrameEntityCount;
        public int AttributeCount;
        /// <summary>Line carrying the GBTOOLS FRAME XData (outer bottom edge, else inner bottom edge).</summary>
        public ObjectId AnchorId;
        /// <summary>Inserted title block reference instance, or ObjectId.Null.</summary>
        public ObjectId TitleBlockId;
        /// <summary>Created paper-space viewport (S3c), or ObjectId.Null.</summary>
        public ObjectId ViewportId;
        /// <summary>V14-S4 Chinese font fallback note for the title block text style (empty when none).</summary>
        public string FontNotice;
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
            // Extended papers (A0+1/4, A3×4 ...) share their base paper's style; GBTBUILD stays 30×5.
            PaperSpec p = GbtCatalog.GetBasePaper(GbtCatalog.GetPaper(settings.Paper));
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

        /// <summary>
        /// Default TTF route (simfang.ttf → simsun.ttc → simhei.ttf) through <see cref="GbtCadStyles.EnsureTextStyle(Transaction, Database, GbtSettings, out GbtResolvedFont)"/>.
        /// A matching existing style is reused; a same-named style with other fonts is never overwritten.
        /// </summary>
        public static ObjectId EnsureChineseTextStyle(Transaction tr, Database db)
        {
            var s = new GbtSettings
            {
                FontMode = GbtValidation.FontModeTtf,
                TtfFontFile = GbtValidation.DefaultTtfFontFile,
                ShxFontFile = GbtValidation.DefaultShxFontFile,
                BigFontFile = GbtValidation.DefaultBigFontFile,
            };
            GbtResolvedFont resolved;
            return GbtCadStyles.EnsureTextStyle(tr, db, s, out resolved);
        }

        public static ObjectId ApplyDimStyle(Transaction tr, Database db, GbtSettings s, out string styleName)
        {
            string fontNotice;
            return ApplyDimStyle(tr, db, s, out styleName, out fontNotice);
        }

        /// <summary>As above; <paramref name="fontNotice"/> is the Chinese font fallback note (empty when none).</summary>
        internal static ObjectId ApplyDimStyle(Transaction tr, Database db, GbtSettings s, out string styleName, out string fontNotice)
        {
            s.Normalize();
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            styleName = GetDimStyleName(s);
            // Resolved first: an unavailable font throws here, before the dimension style table is touched.
            GbtResolvedFont resolvedFont;
            ObjectId textStyleId = GbtCadStyles.EnsureTextStyle(tr, db, s, out resolvedFont);
            fontNotice = resolvedFont.Diagnostic ?? "";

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

            PopulateDimStyleRecord(record, s, textStyleId);

            if (s.SetDimStyleCurrent && db.Dimstyle != record.ObjectId)
            {
                db.Dimstyle = record.ObjectId;
            }

            return record.ObjectId;
        }

        private static void PopulateDimStyleRecord(DimStyleTableRecord record, GbtSettings s, ObjectId textStyleId)
        {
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
            // Default false keeps historical horizontal-text DIMTIH=1 / DIMTOH=1; opt-in true aligns text with dimension line (0/0).
            bool horizontal = GbtValidation.ResolveDimTextHorizontal(s.AlignDimTextWithDimensionLine);
            record.Dimtih = horizontal;
            record.Dimtoh = horizontal;
            record.Dimtix = true;         // always place text between extension lines
            record.Dimtofl = false;
            record.Dimatfit = 3;          // best fit
            record.Dimjust = 0;
            record.Dimzin = GbtValidation.ResolveDimZin(s.DimSuppressTrailingZeros); // 8 = suppress trailing zeros, 0 = keep (GB-12)
            record.Dimtxsty = textStyleId;
            record.Dimblk = ObjectId.Null;
            record.Dimblk1 = ObjectId.Null;
            record.Dimblk2 = ObjectId.Null;
        }

        /// <summary>
        /// GB-09: style used by GBTRESTYLE/GBTRESTYLEALL. An existing style is returned as-is (its
        /// definition is never overwritten); a missing one is created. db.Dimstyle is never changed.
        /// </summary>
        public static ObjectId ResolveDimStyleForRestyle(Transaction tr, Database db, GbtSettings settings, out string styleName)
        {
            GbtSettings clone = settings.Clone();
            clone.Normalize();
            styleName = GetDimStyleName(clone);
            DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
            if (table.Has(styleName)) return table[styleName];

            clone.SetDimStyleCurrent = false;
            return ApplyDimStyle(tr, db, clone, out styleName);
        }

        private const int MaxRestyleBackoffAttempts = 64;

        /// <summary>
        /// V15-S4f: pack-driven restyle style. builtin-gb reuses a same-named style as-is; an external pack reuses
        /// it only when it matches, else reuses or creates a deterministic backoff style. No existing style is
        /// written and db.Dimstyle is never changed.
        /// </summary>
        internal static ObjectId ResolveDimStyleForRestyle(Transaction tr, Database db, GbtRestylePlan plan,
            out string styleName, out bool backedOff, out string notice)
        {
            backedOff = false;
            notice = "";
            GbtSettings s = plan.Settings.Clone();
            DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
            if (!plan.RequireRuleMatch)
            {
                styleName = plan.BaseStyleName;
                if (table.Has(styleName)) return table[styleName];
                return ApplyDimStyle(tr, db, s, out styleName, out notice);
            }

            // Resolved first: an unavailable font throws here, before the dimension style table is touched.
            GbtResolvedFont resolvedFont;
            ObjectId textStyleId = GbtCadStyles.EnsureTextStyle(tr, db, s, out resolvedFont);
            notice = resolvedFont.Diagnostic ?? "";

            for (int attempt = 0; attempt <= MaxRestyleBackoffAttempts; attempt++)
            {
                styleName = attempt == 0 ? plan.BaseStyleName
                    : GbtRestylePlan.BuildBackoffStyleName(plan.BaseStyleName, plan.PackId, attempt);
                ObjectId id;
                if (table.Has(styleName))
                {
                    id = table[styleName];
                    var existing = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!DimStyleMatches(existing, s, textStyleId)) continue;
                }
                else
                {
                    table.UpgradeOpen();
                    var record = new DimStyleTableRecord { Name = styleName };
                    id = table.Add(record);
                    tr.AddNewlyCreatedDBObject(record, true);
                    PopulateDimStyleRecord(record, s, textStyleId);
                }

                if (attempt > 0)
                {
                    backedOff = true;
                    notice += GbtRestylePlan.BuildBackoffNotice(plan.BaseStyleName, styleName);
                }
                return id;
            }
            throw new InvalidOperationException("无法为“" + plan.BaseStyleName + "”找到可用的标注样式名称，未修改图纸。");
        }

        private static bool DimStyleMatches(DimStyleTableRecord existing, GbtSettings s, ObjectId textStyleId)
        {
            bool textHorizontal = GbtValidation.ResolveDimTextHorizontal(s.AlignDimTextWithDimensionLine);
            return Same(existing.Dimscale, s.Scale) && Same(existing.Dimtxt, s.DimTextHeight) &&
                Same(existing.Dimasz, s.DimArrowSize) && Same(existing.Dimexe, s.DimExtendBeyond) &&
                Same(existing.Dimexo, s.DimOffsetFromOrigin) && Same(existing.Dimgap, s.DimTextGap) &&
                Same(existing.Dimtsz, s.DimTickSize) && Same(existing.Dimlfac, 1.0) &&
                existing.Dimdec == s.DimDecimals && existing.Dimlunit == 2 &&
                existing.Dimdsep == '.' && existing.Dimtad == 1 &&
                existing.Dimtih == textHorizontal && existing.Dimtoh == textHorizontal &&
                existing.Dimtix && !existing.Dimtofl && existing.Dimatfit == 3 && existing.Dimjust == 0 &&
                existing.Dimzin == GbtValidation.ResolveDimZin(s.DimSuppressTrailingZeros) &&
                existing.Dimtxsty == textStyleId &&
                existing.Dimblk == ObjectId.Null && existing.Dimblk1 == ObjectId.Null &&
                existing.Dimblk2 == ObjectId.Null;
        }

        private static bool Same(double a, double b) { return Math.Abs(a - b) <= 1e-6; }

        /// <summary>Creates the missing built-in styles; existing GBT-* styles are kept. Returns the number created.</summary>
        public static int BuildAllDimStyles(Transaction tr, Database db)
        {
            int skippedExisting;
            return BuildAllDimStyles(tr, db, out skippedExisting, false);
        }

        /// <summary>
        /// GB-11: builds the built-in dimension-style library (every discipline x every paper size,
        /// 1:1 base settings) without changing the drawing's current dimension style. Existing styles
        /// are skipped (customizations preserved) unless <paramref name="overwriteExisting"/> is true.
        /// </summary>
        public static int BuildAllDimStyles(Transaction tr, Database db, out int skippedExisting, bool overwriteExisting = false)
        {
            int created = 0;
            skippedExisting = 0;
            // V15-S1c: the active standard pack's disciplines x base papers (builtin-gb: 30 x 5, unchanged) and its
            // text style (builtin-gb: TTF simfang.ttf, unchanged); the same font plan as GetBuildAllFontNotice.
            GbtSettings font = CreateLibraryFontSettings();
            foreach (DisciplineSpec d in GbtCatalog.GetActiveDisciplines())
            {
                foreach (PaperSpec p in GbtCatalog.GetActivePapers())
                {
                    string name = "GBT-" + d.Name + "-" + p.Name;
                    DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                    if (!overwriteExisting && table.Has(name))
                    {
                        skippedExisting++;
                        continue;
                    }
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
                        // V14-S4: explicit library defaults (never the last UI settings): horizontal text 1/1,
                        // V15-S1c: font route of the active pack's text style.
                        AlignDimTextWithDimensionLine = false,
                        FontMode = font.FontMode,
                        TtfFontFile = font.TtfFontFile,
                        ShxFontFile = font.ShxFontFile,
                        BigFontFile = font.BigFontFile,
                    };
                    string styleName;
                    ApplyDimStyle(tr, db, s, out styleName);
                    created++;
                }
            }
            return created;
        }

        /// <summary>
        /// Single summarized font note for the built-in library (all styles share the default TTF route),
        /// resolved with the host probes only; empty when simfang.ttf is available.
        /// </summary>
        internal static string GetBuildAllFontNotice(Database db)
        {
            return GbtCadStyles.PreviewFontNotice(db, CreateLibraryFontSettings());
        }

        /// <summary>V15-S1c: font fields of the style library = the active pack's text style (builtin-gb: TTF simfang.ttf).</summary>
        private static GbtSettings CreateLibraryFontSettings()
        {
            var s = new GbtSettings();
            GbtPackRuntime.EffectivePack.ApplyTextDefaults(s);
            return s;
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

        /// <summary>Canonical (_v3) name; the inserted block may carry a _N suffix if a conflicting definition exists.</summary>
        public static string GetTitleBlockName(GbtSettings settings)
        {
            return GbtTitleBlockModel.GetTitleBlockName(settings);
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

        // A same-named block is reused only if its attribute definitions match the slots exactly
        // (count, Tag, Prompt) and every attribute definition / static text uses the resolved text style (V14-S4);
        // otherwise it is left untouched and name_1, name_2, ... is used.
        private static bool DefinitionMatches(Transaction tr, ObjectId blockId, List<TitleBlockSlot> slots, ObjectId textStyleId)
        {
            List<AttributeDefinition> defs = GetAttributeDefinitions(tr, blockId);
            if (defs.Count != slots.Count) return false;
            for (int i = 0; i < defs.Count; i++)
            {
                if (!string.Equals(defs[i].Tag, slots[i].Tag, StringComparison.Ordinal) ||
                    !string.Equals(defs[i].Prompt, slots[i].Label, StringComparison.Ordinal)) return false;
                if (defs[i].TextStyleId != textStyleId) return false;
            }
            return StaticTextUsesStyle(tr, blockId, textStyleId);
        }

        // Read-only: every non-attribute DBText in the block must use textStyleId.
        private static bool StaticTextUsesStyle(Transaction tr, ObjectId blockId, ObjectId textStyleId)
        {
            BlockTableRecord record = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
            foreach (ObjectId id in record)
            {
                DBText text = tr.GetObject(id, OpenMode.ForRead) as DBText;
                if (text == null || text is AttributeDefinition) continue;
                if (text.TextStyleId != textStyleId) return false;
            }
            return true;
        }

        private static ObjectId EnsureTitleBlockDefinition(Transaction tr, Database db, GbtSettings s,
            List<TitleBlockSlot> slots, ObjectId textStyleId, out string actualName)
        {
            double textHeight = Math.Max(1.5, s.TitleTextHeight);
            string baseName = GetTitleBlockName(s);
            string name = baseName;

            BlockTable table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            for (int n = 1; table.Has(name); n++)
            {
                ObjectId existing = table[name];
                if (DefinitionMatches(tr, existing, slots, textStyleId)) { actualName = name; return existing; }
                if (n > 999) throw new InvalidOperationException("No free title block name for " + baseName);
                name = baseName + "_" + n.ToString(Inv);
            }
            actualName = name;

            EnsureLayer(tr, db, LayerTitle, LineWeight.LineWeight025);
            ObjectId blockId = EnsureBlock(tr, db, name);
            BlockTableRecord block = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite);

            if (GbtTitleBlockModel.NormalizeLayout(s.TitleBlockLayout) == GbtTitleBlockModel.LayoutGb4)
            {
                BuildGbTitleBlock(tr, block, slots, textHeight, textStyleId);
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
                    if (i >= slots.Count) break;
                    double colX = c == 0 ? 0.0 : 90.0;
                    double baseY = r * rowH + (rowH - textHeight) * 0.5 + textHeight * 0.12;
                    AddText(tr, block, slots[i].Label, colX + 1.5, baseY, textHeight, LayerTitle, textStyleId, false, 0.76);
                    AddTitleAttr(tr, block, slots[i], colX + 25.5, baseY, textHeight, 0.78, textStyleId);
                }
            }
            return blockId;
        }

        private static void AddTitleAttr(Transaction tr, BlockTableRecord block, TitleBlockSlot slot,
            double x, double y, double height, double widthFactor, ObjectId textStyleId)
        {
            var def = new AttributeDefinition(P(x, y), "", slot.Tag, slot.Label, textStyleId)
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
        private static void BuildGbTitleBlock(Transaction tr, BlockTableRecord block, List<TitleBlockSlot> slots,
            double textHeight, ObjectId textStyleId)
        {
            if (slots.Count != 10) throw new InvalidOperationException("GB四区 title block expects 10 slots.");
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

            // Slots F01..F04: signature roles.
            double roleTextH = Math.Max(1.9, textHeight * 0.8);
            for (int i = 0; i < 4; i++)
            {
                double rowBottom = (3 - i) * 7;
                double labelY = rowBottom + (7 - roleTextH) * 0.5 + roleTextH * 0.12;
                AddText(tr, block, slots[i].Label, 1.5, labelY, roleTextH, LayerTitle, textStyleId, false, 0.85);
                AddTitleAttr(tr, block, slots[i], 24, labelY, textHeight * 0.9, 0.78, textStyleId);
            }

            // ---- Name / code area (right, 118 mm) ------------------------
            const double LabelRight = 84.0;
            AddLine(tr, block, LabelRight, 0, LabelRight, H, LayerTitle);
            AddLine(tr, block, Left, 46, W, 46, LayerTitle);
            AddLine(tr, block, Left, 32, W, 32, LayerTitle);
            AddLine(tr, block, Left, 18, W, 18, LayerTitle);
            AddLine(tr, block, Left, 8, W, 8, LayerTitle);

            // Slots F05..F08: unit, project, drawing name, drawing code.
            TitleBlockSlot unit = slots[4], project = slots[5], name = slots[6], code = slots[7];

            double labelTextH = Math.Max(1.9, textHeight * 0.8);
            AddText(tr, block, unit.Label, 63.5, 46 + (10 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, unit, 86.5, 46 + (10 - textHeight) * 0.5 + textHeight * 0.12,
                textHeight, 0.8, textStyleId);

            double projectTextH = Math.Min(6.0, textHeight * 1.12);
            AddText(tr, block, project.Label, 63.5, 32 + (14 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.78);
            AddTitleAttr(tr, block, project, 86.5, 32 + (14 - projectTextH) * 0.5 + projectTextH * 0.12,
                projectTextH, 0.8, textStyleId);

            double nameTextH = Math.Min(6.5, textHeight * 1.35);
            AddText(tr, block, name.Label, 63.5, 18 + (14 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, name, 86.5, 18 + (14 - nameTextH) * 0.5 + nameTextH * 0.12,
                nameTextH, 0.8, textStyleId);

            AddText(tr, block, code.Label, 63.5, 8 + (10 - labelTextH) * 0.5 + labelTextH * 0.12,
                labelTextH, LayerTitle, textStyleId, false, 0.82);
            AddTitleAttr(tr, block, code, 86.5, 8 + (10 - textHeight) * 0.5 + textHeight * 0.12,
                textHeight, 0.8, textStyleId);

            // ---- Other information strip: scale + date -------------------
            AddLine(tr, block, 120, 0, 120, 8, LayerTitle);
            AddLine(tr, block, 140, 0, 140, 8, LayerTitle);
            double bottomTextH = Math.Max(1.9, textHeight * 0.85);
            double bottomY = (8 - bottomTextH) * 0.5 + bottomTextH * 0.12;
            // Slots F09 (比例, derived from Scale) and F10 (日期).
            AddText(tr, block, slots[8].Label, 63.5, bottomY, labelTextH, LayerTitle, textStyleId, false, 0.85);
            AddTitleAttr(tr, block, slots[8], 86.0, bottomY, bottomTextH, 0.8, textStyleId);
            AddText(tr, block, slots[9].Label, 121.5, bottomY, labelTextH, LayerTitle, textStyleId, false, 0.85);
            AddTitleAttr(tr, block, slots[9], 142.0, bottomY, bottomTextH, 0.8, textStyleId);
        }

        private static BlockReference InsertTitleBlock(Transaction tr, BlockTableRecord space, Database db,
            GbtSettings s, double x, double y, double geometryScale, ObjectId textStyleId, out int attributeCount, out string blockName)
        {
            // Slots (including 比例 "1:N") come from s.Scale; only the geometric insertion scale follows the placement.
            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            ObjectId blockId = EnsureTitleBlockDefinition(tr, db, s, slots, textStyleId, out blockName);
            List<AttributeDefinition> defs = GetAttributeDefinitions(tr, blockId);
            var byTag = new Dictionary<string, string>(StringComparer.Ordinal);
            var byPrompt = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (TitleBlockSlot slot in slots)
            {
                byTag[slot.Tag] = slot.Value ?? "";
                if (!byPrompt.ContainsKey(slot.Label)) byPrompt[slot.Label] = slot.Value ?? "";
            }

            var reference = new BlockReference(P(x, y), blockId)
            {
                Layer = LayerTitle,
                ScaleFactors = new Scale3d(geometryScale, geometryScale, geometryScale),
            };
            space.AppendEntity(reference);
            tr.AddNewlyCreatedDBObject(reference, true);

            attributeCount = 0;
            foreach (AttributeDefinition def in defs)
            {
                // Value by Tag (slot model), falling back to Prompt; never read raw s.Fields here.
                string value;
                if (def.Tag == null || !byTag.TryGetValue(def.Tag, out value))
                {
                    if (def.Prompt == null || !byPrompt.TryGetValue(def.Prompt, out value)) value = "";
                }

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

        /// <summary>
        /// Frame in the current space (V14-S3-R1-02 universal space guard, resolved before any write):
        /// model space → geometry × N; paper space → 1:1 geometry, no viewport; model space edited through
        /// a layout viewport on the active document → refused with nothing written.
        /// </summary>
        public static GbtFrameInfo CreateFrame(Transaction tr, Database db, GbtSettings s, Point3d origin)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");
            if (s == null) throw new ArgumentNullException("s");
            s.Normalize();
            if (GbtFrameSpace.IsFloatingModelOnDatabase(db))
                throw new InvalidOperationException(GbtFrameSpace.FloatingModelMessage);
            ObjectId currentSpaceId = db.CurrentSpaceId;
            ObjectId modelSpaceId = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
            if (currentSpaceId == modelSpaceId)
            {
                // TILEMODE 0 with model space current outside the active document means MSPACE through a viewport.
                if (!db.TileMode)
                    throw new InvalidOperationException(GbtFrameSpace.FloatingModelMessage);
                return CreateFrame(tr, db, s, origin, GbtFramePlacement.ForModelSpace(currentSpaceId, s.Scale));
            }
            return CreateFrame(tr, db, s, origin, GbtFramePlacement.ForPaperSpace(currentSpaceId, false, Point3d.Origin, null));
        }

        /// <summary>
        /// Frame into an explicit placement. Model: geometry and title block × N. Paper: 1:1 geometry, title block
        /// scale 1, attribute 比例 still "1:N", optional native viewport at 1/N. s.Scale is never mutated.
        /// </summary>
        internal static GbtFrameInfo CreateFrame(Transaction tr, Database db, GbtSettings s, Point3d origin, GbtFramePlacement placement)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");
            if (s == null) throw new ArgumentNullException("s");
            if (placement == null) throw new ArgumentNullException("placement");
            if (placement.Mode == GbtFrameSpaceMode.FloatingModel)
                throw new InvalidOperationException(GbtFrameSpace.FloatingModelMessage);
            if (placement.SpaceId.IsNull)
                throw new InvalidOperationException("图框目标空间无效。");
            s.Normalize();
            GbtFrameLayout layout;
            string layoutError;
            if (!GbtValidation.TryValidateFrameLayout(s, out layout, out layoutError))
                throw new InvalidOperationException(layoutError);

            bool paper = placement.Mode == GbtFrameSpaceMode.Paper;
            double g = paper ? 1.0 : placement.GeometryScale;
            if (!GbtValidation.IsFinite(g) || g <= 0)
                throw new InvalidOperationException("图框几何比例无效。");
            if (paper && placement.CreateViewport && placement.ViewportRect == null)
                throw new InvalidOperationException("纸空间视口矩形为空。");

            double width = layout.PaperWidthMm * g;
            double height = layout.PaperHeightMm * g;
            double left = s.MarginLeft * g;
            double right = s.MarginRight * g;
            double top = s.MarginTop * g;
            double bottom = s.MarginBottom * g;

            // V14-S4: font resolved before any layer/entity write; no available font → throws with nothing written.
            GbtResolvedFont resolvedFont;
            ObjectId textStyleId = GbtCadStyles.EnsureTextStyle(tr, db, s, out resolvedFont);
            EnsureLayer(tr, db, LayerFrame, LineWeight.LineWeight050);
            EnsureLayer(tr, db, LayerAux, LineWeight.LineWeight025);
            EnsureLayer(tr, db, LayerTitle, LineWeight.LineWeight025);

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(placement.SpaceId, OpenMode.ForWrite);
            int before = CountBlockEntities(space);

            // The four outer and four inner Lines are kept (no Polyline / Group): GBTSELFTEST relies on them.
            Line outerBottom = null;
            if (s.ShowOuterBorder)
            {
                outerBottom = AddLine(tr, space, origin.X, origin.Y, origin.X + width, origin.Y, LayerAux);
                AddLine(tr, space, origin.X + width, origin.Y, origin.X + width, origin.Y + height, LayerAux);
                AddLine(tr, space, origin.X + width, origin.Y + height, origin.X, origin.Y + height, LayerAux);
                AddLine(tr, space, origin.X, origin.Y + height, origin.X, origin.Y, LayerAux);
            }

            double ix1 = origin.X + left;
            double iy1 = origin.Y + bottom;
            double ix2 = origin.X + width - right;
            double iy2 = origin.Y + height - top;
            Line innerBottom = AddLine(tr, space, ix1, iy1, ix2, iy1, LayerFrame);
            AddLine(tr, space, ix2, iy1, ix2, iy2, LayerFrame);
            AddLine(tr, space, ix2, iy2, ix1, iy2, LayerFrame);
            AddLine(tr, space, ix1, iy2, ix1, iy1, LayerFrame);

            // Exactly one GBTOOLS anchor per frame: outer bottom edge, or inner bottom edge without outer border.
            Line anchor = outerBottom ?? innerBottom;

            var info = new GbtFrameInfo
            {
                Origin = origin,
                Width = width,
                Height = height,
                Scale = layout.Scale,
                FrameEntityCount = CountBlockEntities(space) - before,
                AnchorId = anchor.ObjectId,
                TitleBlockId = ObjectId.Null,
                ViewportId = ObjectId.Null,
                FontNotice = resolvedFont.Diagnostic ?? "",
            };

            if (s.ShowTitleBlock)
            {
                double tbX = origin.X + width - right - GbtCatalog.TitleBlockWidth * g;
                double tbY = iy1;
                int attCount;
                string blockName;
                BlockReference tbRef = InsertTitleBlock(tr, space, db, s, tbX, tbY, g, textStyleId, out attCount, out blockName);
                info.TitleBlockName = blockName;
                info.AttributeCount = attCount;
                info.TitleBlockId = tbRef != null ? tbRef.ObjectId : ObjectId.Null;
            }

            if (paper && placement.CreateViewport)
            {
                Viewport vp = GbtFrameSpace.CreatePaperViewport(tr, space, origin, placement.ViewportRect,
                    placement.ModelCenter, layout.Scale);
                info.ViewportId = vp.ObjectId;
            }

            // Written last, in the same transaction, once anchor, title block and viewport have valid handles.
            GbtFrameRecognition.Write(tr, db, anchor, new GbtFrameIdentity
            {
                Paper = GbtCatalog.GetPaper(s.Paper).Name,
                Landscape = s.Landscape,
                Scale = layout.Scale,
                TitleBlockId = info.TitleBlockId,
                IsPaperSpace = paper,
                ViewportId = info.ViewportId,
                HasOuterBorder = s.ShowOuterBorder,
                HasTitleBlock = s.ShowTitleBlock,
                HasViewport = !info.ViewportId.IsNull,
            });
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

        /// <summary>Canonical versioned block name (_v3 attribute symbols, _v2 valve/sprinkler, _v1 others).
        /// An incompatible same-named _v3 block makes the actual definition _v3_1, _v3_2, ...</summary>
        public static string SymbolBlockName(string key)
        {
            return GbtSymbolGeometry.GetBlockName(key);
        }

        private const double SymTol = 1e-3;

        private static bool SymNear(double a, double b) { return Math.Abs(a - b) <= SymTol; }

        // V14-S2-R1-01: block geometry lives on the local Z = 0 plane; a Z-drifted point is a mismatch.
        private static bool SymNear(Point3d p, double x, double y)
        {
            return SymNear(p.X, x) && SymNear(p.Y, y) && SymNear(p.Z, 0.0);
        }

        private static bool SymFlat(Vector3d n) { return SymNear(n.X, 0) && SymNear(n.Y, 0) && SymNear(Math.Abs(n.Z), 1.0); }

        private static double NormalizedRadians(double deg)
        {
            double d = deg % 360.0;
            if (d < 0) d += 360.0;
            return d * Math.PI / 180.0;
        }

        // A same-named _v3 block is reused only if it is structurally identical to the model and its attribute
        // definitions use the resolved text style (V14-S4). Attributes are matched by Tag (never by sorted index);
        // AttributeDefinition derives from DBText, so it is tested first.
        private static bool SymbolDefinitionMatches(Transaction tr, ObjectId blockId, GbtSymbolDefinition expected, ObjectId textStyleId)
        {
            BlockTableRecord record = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
            if (record.IsFromExternalReference || record.IsLayout) return false;

            var defs = new Dictionary<string, AttributeDefinition>(StringComparer.Ordinal);
            var lines = new List<Line>();
            var circles = new List<Circle>();
            var arcs = new List<Arc>();
            int texts = 0, others = 0;
            foreach (ObjectId id in record)
            {
                DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                AttributeDefinition ad = obj as AttributeDefinition;
                if (ad != null)
                {
                    if (ad.Tag == null || defs.ContainsKey(ad.Tag)) return false;
                    defs.Add(ad.Tag, ad);
                }
                else if (obj is DBText) texts++;
                else if (obj is Line) lines.Add((Line)obj);
                else if (obj is Circle) circles.Add((Circle)obj);
                else if (obj is Arc) arcs.Add((Arc)obj);
                else others++;
            }
            if (others != 0 || texts != expected.Texts.Count || defs.Count != expected.Attributes.Count ||
                lines.Count != expected.Lines.Count || circles.Count != expected.Circles.Count ||
                arcs.Count != expected.Arcs.Count) return false;

            foreach (GbtSymbolAttribute a in expected.Attributes)
            {
                AttributeDefinition ad;
                if (!defs.TryGetValue(a.Tag, out ad)) return false;
                if (!string.Equals(ad.Prompt, a.Prompt, StringComparison.Ordinal) ||
                    !string.Equals(ad.TextString, a.DefaultValue, StringComparison.Ordinal) ||
                    ad.Constant || ad.Invisible || !SymNear(ad.Height, a.Height)) return false;
                if (ad.TextStyleId != textStyleId) return false;
                bool aligned = a.Centered
                    ? ad.HorizontalMode == TextHorizontalMode.TextCenter && ad.VerticalMode == TextVerticalMode.TextVerticalMid &&
                      SymNear(ad.AlignmentPoint, a.X, a.Y)
                    : ad.HorizontalMode == TextHorizontalMode.TextLeft && ad.VerticalMode == TextVerticalMode.TextBase &&
                      SymNear(ad.Position, a.X, a.Y);
                if (!aligned) return false;
            }
            foreach (GbtSymbolLine l in expected.Lines)
            {
                if (!lines.Exists(x => (SymNear(x.StartPoint, l.X1, l.Y1) && SymNear(x.EndPoint, l.X2, l.Y2)) ||
                                       (SymNear(x.StartPoint, l.X2, l.Y2) && SymNear(x.EndPoint, l.X1, l.Y1)))) return false;
            }
            foreach (GbtSymbolCircle ci in expected.Circles)
            {
                if (!circles.Exists(x => SymFlat(x.Normal) && SymNear(x.Center, ci.Cx, ci.Cy) && SymNear(x.Radius, ci.Radius))) return false;
            }
            foreach (GbtSymbolArc ar in expected.Arcs)
            {
                if (!arcs.Exists(x => SymFlat(x.Normal) && SymNear(x.Center, ar.Cx, ar.Cy) && SymNear(x.Radius, ar.Radius) &&
                                      SymNear(x.StartAngle, NormalizedRadians(ar.StartDeg)) &&
                                      SymNear(x.EndAngle, NormalizedRadians(ar.EndDeg)))) return false;
            }
            return true;
        }

        private static void AddSymbolAttribute(Transaction tr, Database db, BlockTableRecord block, GbtSymbolAttribute a,
            ObjectId textStyleId)
        {
            var ad = new AttributeDefinition(P(a.X, a.Y), a.DefaultValue, a.Tag, a.Prompt, textStyleId)
            {
                Layer = LayerSymbol,
                Height = a.Height,
                Invisible = false,
                Constant = false,
            };
            if (a.Centered)
            {
                ad.HorizontalMode = TextHorizontalMode.TextCenter;
                ad.VerticalMode = TextVerticalMode.TextVerticalMid;
                ad.AlignmentPoint = P(a.X, a.Y);
            }
            else
            {
                ad.Position = P(a.X, a.Y);
            }
            block.AppendEntity(ad);
            tr.AddNewlyCreatedDBObject(ad, true);
            if (a.Centered) ad.AdjustAlignment(db);
        }

        // _v1/_v2 (no attributes): an existing same-named block is reused as before. _v3: reuse only a matching
        // definition; an incompatible one is never opened for write and name_1, name_2, ... is tried instead.
        private static ObjectId EnsureSymbolBlock(Transaction tr, Database db, GbtSymbolDefinition def, ObjectId textStyleId,
            out string actualName)
        {
            BlockTable table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            string name = def.BlockName;
            if (def.Attributes.Count == 0)
            {
                if (table.Has(name)) { actualName = name; return table[name]; }
            }
            else
            {
                for (int n = 1; table.Has(name); n++)
                {
                    ObjectId existing = table[name];
                    if (SymbolDefinitionMatches(tr, existing, def, textStyleId)) { actualName = name; return existing; }
                    if (n > 999) throw new InvalidOperationException("No free symbol block name for " + def.BlockName);
                    name = def.BlockName + "_" + n.ToString(Inv);
                }
            }
            actualName = name;

            EnsureLayer(tr, db, LayerSymbol, LineWeight.LineWeight025);
            ObjectId blockId = EnsureBlock(tr, db, name);
            BlockTableRecord b = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite);
            const string L = LayerSymbol;

            foreach (GbtSymbolLine line in def.Lines)
                AddLine(tr, b, line.X1, line.Y1, line.X2, line.Y2, L);
            foreach (GbtSymbolCircle circle in def.Circles)
                AddCircle(tr, b, circle.Cx, circle.Cy, circle.Radius, L);
            foreach (GbtSymbolArc arc in def.Arcs)
                AddArc(tr, b, arc.Cx, arc.Cy, arc.Radius, arc.StartDeg, arc.EndDeg, L);
            foreach (GbtSymbolText text in def.Texts)
                AddText(tr, b, text.Text, text.X, text.Y, text.Height, L, textStyleId, text.Centered);
            foreach (GbtSymbolAttribute attr in def.Attributes)
                AddSymbolAttribute(tr, db, b, attr, textStyleId);
            return blockId;
        }

        public static ObjectId InsertSymbol(Transaction tr, Database db, GbtSettings s, string key, Point3d point)
        {
            return InsertSymbol(tr, db, s, key, point, null);
        }

        /// <summary>Inserts one symbol; attribute values default per tag when missing from <paramref name="values"/>.</summary>
        public static ObjectId InsertSymbol(Transaction tr, Database db, GbtSettings s, string key, Point3d point,
            IReadOnlyDictionary<string, string> values)
        {
            string fontNotice;
            return InsertSymbol(tr, db, s, key, point, values, out fontNotice);
        }

        /// <summary>As above; <paramref name="fontNotice"/> is the Chinese font fallback note (empty when none).</summary>
        internal static ObjectId InsertSymbol(Transaction tr, Database db, GbtSettings s, string key, Point3d point,
            IReadOnlyDictionary<string, string> values, out string fontNotice)
        {
            s.Normalize();
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(key);
            // V14-S4: font resolved before any write. _v1/_v2 geometric blocks keep reusing the same-named
            // definition regardless of font; _v3 attribute blocks back off to _N when the style differs.
            GbtResolvedFont resolvedFont;
            ObjectId textStyleId = GbtCadStyles.EnsureTextStyle(tr, db, s, out resolvedFont);
            fontNotice = resolvedFont.Diagnostic ?? "";
            EnsureLayer(tr, db, LayerSymbol, LineWeight.LineWeight025);
            string blockName;
            ObjectId blockId = EnsureSymbolBlock(tr, db, def, textStyleId, out blockName);
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var reference = new BlockReference(point, blockId)
            {
                Layer = LayerSymbol,
                ScaleFactors = new Scale3d(s.Scale, s.Scale, s.Scale),
            };
            space.AppendEntity(reference);
            tr.AddNewlyCreatedDBObject(reference, true);
            if (def.Attributes.Count == 0) return reference.ObjectId;

            Dictionary<string, string> resolved = GbtSequence.CreateValues(def, values);
            foreach (AttributeDefinition ad in GetAttributeDefinitions(tr, blockId))
            {
                if (ad.Constant) continue;
                string value;
                if (ad.Tag == null || !resolved.TryGetValue(ad.Tag, out value)) value = ad.TextString;
                // SetAttributeFromBlock applies the reference transform once; never transform Position again.
                var att = new AttributeReference();
                att.SetAttributeFromBlock(ad, reference.BlockTransform);
                att.TextString = value ?? "";
                reference.AttributeCollection.AppendAttribute(att);
                tr.AddNewlyCreatedDBObject(att, true);
                if (ad.HorizontalMode != TextHorizontalMode.TextLeft || ad.VerticalMode != TextVerticalMode.TextBase)
                {
                    // Target anchor from the ORIGINAL definition point, transformed exactly once.
                    att.AlignmentPoint = ad.AlignmentPoint.TransformBy(reference.BlockTransform);
                    att.AdjustAlignment(db);
                }
            }
            return reference.ObjectId;
        }
    }
}
