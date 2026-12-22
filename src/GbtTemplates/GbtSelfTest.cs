using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using CommandFlags = Autodesk.AutoCAD.Runtime.CommandFlags;
using CommandMethodAttribute = Autodesk.AutoCAD.Runtime.CommandMethodAttribute;
#else
using Bricscad.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using AcadApp = Bricscad.ApplicationServices.Application;
using CommandFlags = Teigha.Runtime.CommandFlags;
using CommandMethodAttribute = Teigha.Runtime.CommandMethodAttribute;
#endif

namespace GbtTemplates
{
    /// <summary>
    /// GB-15 cross-version self-test. Every check reads back committed state in a fresh transaction; run it on a
    /// NEW blank drawing. The report starts with a freshness header and a write failure is never swallowed.
    /// </summary>
    public static class GbtSelfTest
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string LockedLayer = "GBT-SELFTEST-LOCKED";
        private const double Tol = 0.0011;
#if AUTOCAD
        private const string HostName = "AutoCAD";
#else
        private const string HostName = "BricsCAD";
#endif

        public static string ReportPath { get { return Path.Combine(GbtLog.DataDir, "selftest.txt"); } }

        private sealed class Ctx
        {
            public readonly List<string> Lines = new List<string>();
            public int Failures;

            public bool Check(bool ok, string label, string detail)
            {
                if (!ok) Failures++;
                Lines.Add((ok ? "PASS " : "FAIL ") + label + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
                return ok;
            }

            // A crashing section is a failure but does not hide the later sections.
            public void Section(string name, Action body)
            {
                Lines.Add("== " + name);
                try { body(); }
                catch (Exception ex)
                {
                    Failures++;
                    Lines.Add("FAIL " + name + " EXCEPTION=" + ex.GetType().Name + ": " + ex.Message);
                    GbtLog.Error(ex);
                }
            }
        }

        public static string Run(Document doc, string reportPathOverride = null)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            Database db = doc.Database;
            GbtSelfTestMetadata meta = GbtSelfTestMetadata.Create(HostName, ReadHostVersion(), ReadAssemblyPath());
            var c = new Ctx();
            c.Lines.AddRange(GbtSelfTestReport.FormatHeaderLines(meta));
            c.Lines.Add("disciplines=" + GbtCatalog.Disciplines.Length + " papers=" + GbtCatalog.Papers.Length +
                " symbols=" + GbtCatalog.Symbols.Length);

            // S6-R1-02: read-only guard before the first write; a non-blank drawing is refused untouched.
            List<string> conflicts = PreflightCleanDrawing(db);
            if (c.Check(conflicts.Count == 0, "clean-drawing-guard", conflicts.Count == 0 ? "blank drawing verified before any write" :
                "refused without modifying drawing: " + string.Join("; ", conflicts.ToArray())))
            {
                c.Section("0 restyle-all with 0 dimensions", delegate { CheckRestyleNoOp(c, doc); });
                c.Section("1 dimstyles", delegate { CheckDimStyles(c, db); });
                c.Section("2 GBTBUILD keeps existing", delegate { CheckBuildKeepsExisting(c, db); });
                c.Section("3 frames", delegate { CheckFrames(c, doc); });
                c.Section("4 symbols", delegate { CheckSymbols(c, db); });
                c.Section("5 restyle", delegate { CheckRestyle(c, doc); });
            }

            c.Lines.Add("RESULT=" + (c.Failures == 0 ? "PASS" : "FAIL") + " failures=" + c.Failures);
            string report = string.Join(Environment.NewLine, c.Lines);
            string target = string.IsNullOrWhiteSpace(reportPathOverride) ? ReportPath : reportPathOverride;
            try
            {
                GbtSelfTestReport.WriteReport(target, report);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                throw;
            }
            GbtLog.Info("SelfTest complete run_id=" + meta.RunId + " " + c.Lines[c.Lines.Count - 1] + " report=" + target);
            return report;
        }

        /// <summary>Read-only (no write, no commit-time change): layout entities and GBT names already in the drawing.</summary>
        private static List<string> PreflightCleanDrawing(Database db)
        {
            return Read(db, delegate(Transaction tr)
            {
                int entities = 0;
                var styles = new List<string>();
                var blocks = new List<string>();
                var layers = new List<string>();
                foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead))
                    styles.Add(((DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
                    layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                foreach (ObjectId id in (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!btr.IsLayout) blocks.Add(btr.Name);
                    else foreach (ObjectId entityId in btr) entities++;
                }
                return GbtSelfTestReport.FindPreflightConflicts(entities, styles, blocks, layers);
            });
        }

        private static string ReadHostVersion()
        {
            try
            {
                string text = Convert.ToString(AcadApp.GetSystemVariable("ACADVER"), Inv);
                return string.IsNullOrWhiteSpace(text) ? "unknown" : text;
            }
            catch (Exception) { return "unknown"; }
        }

        private static string ReadAssemblyPath()
        {
            Assembly asm = typeof(GbtSelfTest).Assembly;
            string location = null;
            try { location = asm.Location; } catch (NotSupportedException) { }
            return string.IsNullOrEmpty(location) ? asm.FullName : location;
        }

        private static GbtSettings MakeSettings(string discipline, string paper, double scale, bool setCurrent)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(discipline);
            PaperSpec p = GbtCatalog.GetPaper(paper);
            DimPreset dim = GbtCatalog.GetDimPreset(d, p, scale);
            var s = new GbtSettings
            {
                Discipline = d.Name, Paper = p.Name, Landscape = true, Scale = scale,
                ShowOuterBorder = true, ShowTitleBlock = true, BindingMargin = true,
                MarginLeft = p.DefaultLeft, MarginRight = p.DefaultRight, MarginTop = p.DefaultTop, MarginBottom = p.DefaultBottom,
                Fields = GbtTitleBlockModel.CreateDefaultFields(d, p, scale), ApplyDimStyle = true, SetDimStyleCurrent = setCurrent,
                DimTextHeight = dim.TextHeight, DimArrowSize = dim.ArrowSize, DimExtendBeyond = dim.ExtendBeyond,
                DimOffsetFromOrigin = dim.OffsetFromOrigin, DimTextGap = dim.TextGap, DimDecimals = dim.Decimals,
                DimTickSize = dim.TickSize, TitleTextHeight = dim.TextHeight,
                TitleBlockLayout = GbtTitleBlockModel.LayoutGeneric, LastSymbol = "index", SymbolScale = scale,
            };
            s.Normalize();
            return s;
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) < Tol; }
        private static bool Near(Point3d p, double x, double y) { return Near(p.X, x) && Near(p.Y, y); }
        private static string F(double v) { return v.ToString("0.###", Inv); }

        private static T Read<T>(Database db, Func<Transaction, T> read)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                T value = read(tr);
                tr.Commit();
                return value;
            }
        }

        private static void Inspect(Database db, Action<Transaction> read)
        {
            Read(db, delegate(Transaction tr) { read(tr); return 0; });
        }

        private static ObjectId Id(Transaction tr, ObjectId tableId, string name)
        {
            SymbolTable table = (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead);
            return table.Has(name) ? table[name] : ObjectId.Null;
        }

        private static DimStyleTableRecord Style(Transaction tr, Database db, string name, OpenMode mode)
        {
            ObjectId id = Id(tr, db.DimStyleTableId, name);
            return id.IsNull ? null : (DimStyleTableRecord)tr.GetObject(id, mode);
        }

        private static DimStyleTableRecord Style(Transaction tr, Database db, string name)
        {
            return Style(tr, db, name, OpenMode.ForRead);
        }

        private static void ApplyStyle(Database db, GbtSettings s)
        {
            Read(db, delegate(Transaction tr) { string name; GbtDrawing.ApplyDimStyle(tr, db, s, out name); return name; });
        }

        private static GbtFrameInfo Frame(Database db, GbtSettings s, double x, double y)
        {
            return Read(db, delegate(Transaction tr) { return GbtDrawing.CreateFrame(tr, db, s, new Point3d(x, y, 0)); });
        }

        /// <summary>Entities of type T in a block/space (attribute definitions excluded).</summary>
        private static List<T> Entities<T>(Transaction tr, ObjectId blockId) where T : Entity
        {
            var result = new List<T>();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead))
            {
                T e = tr.GetObject(id, OpenMode.ForRead) as T;
                if (e != null && !(e is AttributeDefinition)) result.Add(e);
            }
            return result;
        }

        private static bool HasSegment(List<Line> lines, string layer, double x1, double y1, double x2, double y2)
        {
            return lines.Exists(delegate(Line l)
            {
                if (layer != null && l.Layer != layer) return false;
                return (Near(l.StartPoint, x1, y1) && Near(l.EndPoint, x2, y2)) ||
                       (Near(l.StartPoint, x2, y2) && Near(l.EndPoint, x1, y1));
            });
        }

        private static int RectSegments(List<Line> lines, string layer, double x1, double y1, double x2, double y2)
        {
            return (HasSegment(lines, layer, x1, y1, x2, y1) ? 1 : 0) + (HasSegment(lines, layer, x2, y1, x2, y2) ? 1 : 0) +
                   (HasSegment(lines, layer, x2, y2, x1, y2) ? 1 : 0) + (HasSegment(lines, layer, x1, y2, x1, y1) ? 1 : 0);
        }

        private static BlockReference FindReference(Transaction tr, ObjectId spaceId, string name, double x, double y)
        {
            return Entities<BlockReference>(tr, spaceId).Find(delegate(BlockReference br) { return br.Name == name && Near(br.Position, x, y); });
        }

        private static List<AttributeReference> Attributes(Transaction tr, BlockReference br)
        {
            var result = new List<AttributeReference>();
            foreach (ObjectId id in br.AttributeCollection) result.Add((AttributeReference)tr.GetObject(id, OpenMode.ForRead));
            return result;
        }

        private static string Attr(List<AttributeReference> attrs, string tag)
        {
            AttributeReference a = attrs.Find(delegate(AttributeReference x) { return x.Tag == tag; });
            return a == null ? null : a.TextString;
        }

        private static ObjectId CreateBlock(Transaction tr, Database db, string name)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            var block = new BlockTableRecord { Name = name };
            ObjectId id = bt.Add(block);
            tr.AddNewlyCreatedDBObject(block, true);
            return id;
        }

        private static void Append(Transaction tr, ObjectId blockId, Entity entity)
        {
            ((BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite)).AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
        }

        // 1) 150 dimension styles verified after commit; DIMZIN 8/0 round trip.
        private static void CheckDimStyles(Ctx c, Database db)
        {
            var expected = new List<GbtSettings>();
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                foreach (PaperSpec p in GbtCatalog.Papers) expected.Add(MakeSettings(d.Name, p.Name, 1, false));
            Read(db, delegate(Transaction tr)
            {
                string name = null;
                foreach (GbtSettings s in expected) GbtDrawing.ApplyDimStyle(tr, db, s, out name);
                return name;
            });
            int verified = Read(db, delegate(Transaction tr)
            {
                int ok = 0;
                foreach (GbtSettings s in expected)
                {
                    string name = GbtDrawing.GetDimStyleName(s);
                    DimStyleTableRecord r = Style(tr, db, name);
                    bool good = r != null && Near(r.Dimtxt, s.DimTextHeight) && Near(r.Dimasz, s.DimArrowSize) &&
                        Near(r.Dimexe, s.DimExtendBeyond) && Near(r.Dimexo, s.DimOffsetFromOrigin) &&
                        Near(r.Dimgap, s.DimTextGap) && Near(r.Dimscale, s.Scale) && r.Dimdec == s.DimDecimals &&
                        r.Dimlunit == 2 && !r.Dimtxsty.IsNull && Near(r.Dimtsz, s.DimTickSize) &&
                        r.Dimzin == 8 && r.Dimtih && r.Dimtoh;
                    if (good) ok++;
                    else c.Check(false, "dimstyle " + name, r == null ? "missing" :
                        "Dimtxt=" + F(r.Dimtxt) + " Dimdec=" + r.Dimdec + " Dimzin=" + r.Dimzin + " Dimtih=" + r.Dimtih + " Dimtoh=" + r.Dimtoh);
                }
                return ok;
            });
            c.Check(expected.Count == 150 && verified == expected.Count, "dimstyles verified after commit", verified + "/" + expected.Count);

            GbtSettings z = MakeSettings("机械", "A4", 1, false);
            string zName = GbtDrawing.GetDimStyleName(z);
            foreach (bool suppress in new[] { false, true })
            {
                z.DimSuppressTrailingZeros = suppress;
                ApplyStyle(db, z);
                int zin = Read(db, delegate(Transaction tr) { return Style(tr, db, zName).Dimzin; });
                c.Check(zin == (suppress ? 8 : 0), suppress ? "DIMZIN suppress zeros" : "DIMZIN keep zeros", zName + " Dimzin=" + zin);
            }
        }

        // 2) GBTBUILD never overwrites an existing style nor changes the current one.
        private static void CheckBuildKeepsExisting(Ctx c, Database db)
        {
            GbtSettings preset = MakeSettings("机械", "A4", 1, false);
            string name = GbtDrawing.GetDimStyleName(preset);
            try
            {
                Read(db, delegate(Transaction tr) { Style(tr, db, name, OpenMode.ForWrite).Dimtxt = 9.9; return 0; });
                ObjectId currentBefore = db.Dimstyle;
                int skipped = 0;
                int created = Read(db, delegate(Transaction tr) { return GbtDrawing.BuildAllDimStyles(tr, db, out skipped, false); });
                double txt = Read(db, delegate(Transaction tr) { return Style(tr, db, name).Dimtxt; });
                c.Check(Near(txt, 9.9), "GBTBUILD keeps customized " + name, "Dimtxt=" + F(txt));
                c.Check(created == 0 && skipped == 150, "GBTBUILD counts", "created=" + created + " skippedExisting=" + skipped);
                c.Check(db.Dimstyle == currentBefore, "GBTBUILD keeps current dimstyle", null);
            }
            finally
            {
                ApplyStyle(db, preset);
            }
            double restored = Read(db, delegate(Transaction tr) { return Style(tr, db, name).Dimtxt; });
            c.Check(Near(restored, preset.DimTextHeight), "preset restored " + name, "Dimtxt=" + F(restored));
        }

        // 3) Frames: 150 combos committed on a side database, committed samples, incompatible _v3 block (S2-R1-03).
        private static void CheckFrames(Ctx c, Document doc)
        {
            Database db = doc.Database;
            CheckFrameCombinations(c);

            // Committed MECH A3 sample through the real action path.
            GbtSettings mech = MakeSettings("机械", "A3", 1, true);
            mech.Fields["工程名称"] = "GBTools 自检";
            mech.Fields["图样名称"] = "支座零件（示例）";
            mech.Fields["图样代号"] = "GBT-2026-001";
            c.Lines.Add("sample=" + GbtActions.Execute(doc, GbtAction.ApplyAll, mech, Point3d.Origin));
            string mechBlock = GbtDrawing.GetTitleBlockName(mech);
            Inspect(db, delegate(Transaction tr)
            {
                ObjectId spaceId = db.CurrentSpaceId;
                c.Check(db.Dimstyle == Id(tr, db.DimStyleTableId, "GBT-机械-A3"), "MECH A3 dimstyle current", null);
                List<Line> lines = Entities<Line>(tr, spaceId);
                int inner = RectSegments(lines, GbtDrawing.LayerFrame, 25, 5, 415, 292);
                int outer = RectSegments(lines, GbtDrawing.LayerAux, 0, 0, 420, 297);
                c.Check(inner == 4 && outer == 4, "MECH A3 borders", "inner=" + inner + "/4 outer=" + outer + "/4");
                BlockReference br = FindReference(tr, spaceId, mechBlock, 235, 5);
                c.Check(br != null && Near(br.ScaleFactors.X, 1) && Near(br.ScaleFactors.Y, 1) && Near(br.ScaleFactors.Z, 1),
                    "MECH A3 title block at (235,5) scale 1", mechBlock);
                if (br == null) return;
                List<AttributeReference> a = Attributes(tr, br);
                c.Check(a.Count == 12 && Attr(a, "F01") == "GBTools 自检" && Attr(a, "F02") == "支座零件（示例）" &&
                    Attr(a, "F03") == "GBT-2026-001" && Attr(a, "F05") == "1:1" && Attr(a, "F06") == "A3",
                    "MECH A3 attributes", "count=" + a.Count + " F05=" + Attr(a, "F05") + " F06=" + Attr(a, "F06"));
            });

            GbtSettings arch = MakeSettings("建筑", "A3", 2.5, false);
            arch.TitleBlockLayout = GbtTitleBlockModel.LayoutGb4;
            arch.Fields["审定"] = "赵总工";
            CheckScaledGb4(c, db, arch, 500, 100, "1:2.5", "F04", "赵总工");

            GbtSettings survey = MakeSettings("测绘", "A3", 50, false);
            survey.TitleBlockLayout = GbtTitleBlockModel.LayoutGb4;
            CheckScaledGb4(c, db, survey, 2000, 100, "1:50", null, null);

            CheckIncompatibleTitleBlock(c, db);
        }

        // S6-R1-01: all 150 combinations committed on an isolated side database, read back in a fresh transaction.
        private static void CheckFrameCombinations(Ctx c)
        {
            using (var sideDb = new Database(true, true))
            {
                Database prevWorking = HostApplicationServices.WorkingDatabase;
                HostApplicationServices.WorkingDatabase = sideDb;
                try
                {
                    var cases = new List<KeyValuePair<GbtSettings, Point3d>>();
                    foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                        foreach (PaperSpec p in GbtCatalog.Papers)
                            cases.Add(new KeyValuePair<GbtSettings, Point3d>(MakeSettings(d.Name, p.Name, 1, false),
                                new Point3d((cases.Count % 10) * 1500.0, (cases.Count / 10) * 1200.0, 0)));
                    Read(sideDb, delegate(Transaction tr)
                    {
                        foreach (KeyValuePair<GbtSettings, Point3d> k in cases) GbtDrawing.CreateFrame(tr, sideDb, k.Key, k.Value);
                        return cases.Count;
                    });
                    int comboOk = 0;
                    Inspect(sideDb, delegate(Transaction tr)
                    {
                        FrameIndex ix = IndexSpace(tr, sideDb);
                        foreach (KeyValuePair<GbtSettings, Point3d> k in cases)
                        {
                            string detail;
                            if (VerifyCommittedFrame(ix, k.Key, k.Value, out detail)) comboOk++;
                            else c.Check(false, "frame " + k.Key.Discipline + " " + k.Key.Paper, detail);
                        }
                    });
                    c.Check(cases.Count == 150 && comboOk == 150, "frame combinations committed read-back", comboOk + "/" + cases.Count);

                    // Negative control: erase one committed inner frame line of combo 0; the same read-back must fail.
                    GbtSettings s0 = cases[0].Key;
                    Point3d o0 = cases[0].Value;
                    PaperSpec p0 = GbtCatalog.GetPaper(s0.Paper);
                    bool erased = Read(sideDb, delegate(Transaction tr)
                    {
                        ObjectId lineId;
                        if (!IndexSpace(tr, sideDb).Segments.TryGetValue(SegKey(GbtDrawing.LayerFrame, o0.X + s0.MarginLeft,
                            o0.Y + s0.MarginBottom, o0.X + p0.Width - s0.MarginRight, o0.Y + s0.MarginBottom), out lineId)) return false;
                        tr.GetObject(lineId, OpenMode.ForWrite).Erase();
                        return true;
                    });
                    string negDetail = null;
                    bool negOk = Read(sideDb, delegate(Transaction tr) { return VerifyCommittedFrame(IndexSpace(tr, sideDb), s0, o0, out negDetail); });
                    c.Check(erased && !negOk, "frame read-back detects missing entity (negative control)", "erased=" + erased + " " + negDetail);
                }
                finally
                {
                    HostApplicationServices.WorkingDatabase = prevWorking;
                }
            }
        }

        private sealed class FrameIndex
        {
            public readonly Dictionary<string, ObjectId> Segments = new Dictionary<string, ObjectId>();
            public readonly Dictionary<string, BlockReference> Refs = new Dictionary<string, BlockReference>();
        }

        private static string Key(double x, double y) { return x.ToString("0.000", Inv) + "," + y.ToString("0.000", Inv); }

        private static string SegKey(string layer, double x1, double y1, double x2, double y2)
        {
            return layer + "|" + Key(x1, y1) + "|" + Key(x2, y2);
        }

        /// <summary>O(1) lookup of committed lines (both directions) and block references in the current space.</summary>
        private static FrameIndex IndexSpace(Transaction tr, Database db)
        {
            var ix = new FrameIndex();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead))
            {
                DBObject o = tr.GetObject(id, OpenMode.ForRead);
                Line l = o as Line;
                BlockReference br = o as BlockReference;
                if (l != null)
                {
                    ix.Segments[SegKey(l.Layer, l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y)] = id;
                    ix.Segments[SegKey(l.Layer, l.EndPoint.X, l.EndPoint.Y, l.StartPoint.X, l.StartPoint.Y)] = id;
                }
                else if (br != null) ix.Refs[Key(br.Position.X, br.Position.Y)] = br;
            }
            return ix;
        }

        private static int RectCount(FrameIndex ix, string layer, double x1, double y1, double x2, double y2)
        {
            int n = 0;
            foreach (string k in new[] { SegKey(layer, x1, y1, x2, y1), SegKey(layer, x2, y1, x2, y2),
                SegKey(layer, x2, y2, x1, y2), SegKey(layer, x1, y2, x1, y1) })
                if (ix.Segments.ContainsKey(k)) n++;
            return n;
        }

        private static bool VerifyCommittedFrame(FrameIndex ix, GbtSettings s, Point3d o, out string detail)
        {
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            int outer = RectCount(ix, GbtDrawing.LayerAux, o.X, o.Y, o.X + p.Width, o.Y + p.Height);
            int inner = RectCount(ix, GbtDrawing.LayerFrame, o.X + s.MarginLeft, o.Y + s.MarginBottom,
                o.X + p.Width - s.MarginRight, o.Y + p.Height - s.MarginTop);
            BlockReference br;
            ix.Refs.TryGetValue(Key(o.X + p.Width - s.MarginRight - GbtCatalog.TitleBlockWidth, o.Y + s.MarginBottom), out br);
            return GbtSelfTestReport.EvaluateFrameReadback(outer, inner, br != null, br == null ? null : br.Name,
                GbtDrawing.GetTitleBlockName(s), br == null ? 0 : br.ScaleFactors.X, 1.0,
                br == null ? 0 : br.AttributeCollection.Count, 12, out detail);
        }

        private static void CheckScaledGb4(Ctx c, Database db, GbtSettings s, double ox, double oy,
            string scaleText, string extraTag, string extraValue)
        {
            GbtFrameInfo info = Frame(db, s, ox, oy);
            DisciplineSpec d = GbtCatalog.GetDiscipline(s.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            double S = s.Scale;
            double tbX = ox + (p.Width - s.MarginRight - GbtCatalog.TitleBlockWidth) * S;
            double tbY = oy + s.MarginBottom * S;
            string label = d.Code + " GB4 1:" + F(S);
            string name = info.TitleBlockName;
            c.Check(name == GbtDrawing.GetTitleBlockName(s) && name.StartsWith("GBT_TB_" + d.Code + "_", StringComparison.Ordinal) &&
                name.EndsWith("_GB4_v3", StringComparison.Ordinal), label + " block name", name);
            Inspect(db, delegate(Transaction tr)
            {
                BlockReference br = FindReference(tr, db.CurrentSpaceId, name, tbX, tbY);
                c.Check(br != null && Near(br.ScaleFactors.X, S) && Near(br.ScaleFactors.Y, S),
                    label + " title block at (" + F(tbX) + "," + F(tbY) + ")", null);
                if (br == null) return;
                List<AttributeReference> a = Attributes(tr, br);
                bool extraOk = extraTag == null || Attr(a, extraTag) == extraValue;
                c.Check(a.Count == 10 && Attr(a, "F09") == scaleText && extraOk, label + " attributes",
                    "count=" + a.Count + " F09=" + Attr(a, "F09") + (extraTag == null ? "" : " " + extraTag + "=" + Attr(a, extraTag)));
                int outside = a.FindAll(delegate(AttributeReference x)
                {
                    return x.Position.X < tbX - 1 || x.Position.X > tbX + GbtCatalog.TitleBlockWidth * S + 1 ||
                           x.Position.Y < tbY - 1 || x.Position.Y > tbY + GbtCatalog.TitleBlockHeight * S + 1;
                }).Count;
                c.Check(outside == 0, label + " attributes inside title block", "outside=" + outside);
            });
        }

        // S2-R1-03: a same-named _v3 block with an incompatible schema is never reused or modified.
        private static void CheckIncompatibleTitleBlock(Ctx c, Database db)
        {
            GbtSettings chem = MakeSettings("化工", "A3", 1, false);
            string baseName = GbtDrawing.GetTitleBlockName(chem);
            Read(db, delegate(Transaction tr)
            {
                if (!Id(tr, db.BlockTableId, baseName).IsNull) return 0;
                Append(tr, CreateBlock(tr, db, baseName),
                    new AttributeDefinition(Point3d.Origin, "", "LEGACY_BAD", "旧版", ObjectId.Null) { Height = 2.5 });
                return 1;
            });
            GbtFrameInfo info = Frame(db, chem, 0, 400);
            Inspect(db, delegate(Transaction tr)
            {
                var tags = new List<string>();
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(Id(tr, db.BlockTableId, baseName), OpenMode.ForRead))
                {
                    AttributeDefinition def = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                    if (def != null) tags.Add(def.Tag);
                }
                c.Check(tags.Count == 1 && tags[0] == "LEGACY_BAD", "legacy " + baseName + " untouched", "tags=" + string.Join(",", tags.ToArray()));
                string expected = baseName + "_1";
                BlockReference br = FindReference(tr, db.CurrentSpaceId, expected, 235, 405);
                int count = br == null ? -1 : Attributes(tr, br).Count;
                c.Check(info.TitleBlockName == expected && count == 12, "incompatible _v3 falls back to _1",
                    "block=" + info.TitleBlockName + " attrs=" + count);
            });
        }

        // 4) 34 symbols (17 _v3 / 2 _v2 / 15 _v1); native attributes; legacy and incompatible blocks untouched.
        private static readonly string[] LegacySymbolBlocks =
            { "GBT_SYM_VALVE_v1", "GBT_SYM_SPRINKLER_v1", "GBT_SYM_PILE_v1", "GBT_SYM_PILE_v2", "GBT_SYM_INDEX_v1" };

        /// <summary>Attribute definitions of a block (Entities&lt;T&gt; deliberately excludes them).</summary>
        private static List<AttributeDefinition> AttrDefs(Transaction tr, ObjectId blockId)
        {
            var result = new List<AttributeDefinition>();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead))
            {
                AttributeDefinition d = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                if (d != null) result.Add(d);
            }
            return result;
        }

        /// <summary>Handles of each sentinel block and its single marker circle at (99+i, 99) r=1.23; null if any differs.</summary>
        private static string SentinelSignature(Transaction tr, Database db)
        {
            var parts = new List<string>();
            for (int i = 0; i < LegacySymbolBlocks.Length; i++)
            {
                ObjectId blockId = Id(tr, db.BlockTableId, LegacySymbolBlocks[i]);
                if (blockId.IsNull || AttrDefs(tr, blockId).Count != 0) return null;
                List<Entity> all = Entities<Entity>(tr, blockId);
                Circle circle = all.Count == 1 ? all[0] as Circle : null;
                if (circle == null || !Near(circle.Center, 99 + i, 99) || !Near(circle.Radius, 1.23)) return null;
                parts.Add(blockId.Handle + ":" + circle.ObjectId.Handle);
            }
            return string.Join(",", parts.ToArray());
        }

        private static Dictionary<string, string> Values(string tag, string value)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal) { { tag, value } };
        }

        private static string ActualSymbolBlock(string key)
        {
            string name = GbtDrawing.SymbolBlockName(key);
            // S2-09 / V14-S2-R1-01 seed incompatible GBT_SYM_EQUIP_TAG_v3 and Z-drifted GBT_SYM_DATUM_v3.
            return key == "equip_tag" || key == "datum" ? name + "_1" : name;
        }

        private static string CheckAttrDefs(Transaction tr, ObjectId blockId, GbtSymbolDefinition def)
        {
            List<AttributeDefinition> defs = AttrDefs(tr, blockId);
            if (defs.Count != def.Attributes.Count) return "defs=" + defs.Count;
            foreach (GbtSymbolAttribute a in def.Attributes)
            {
                List<AttributeDefinition> same = defs.FindAll(d => d.Tag == a.Tag);
                if (same.Count != 1) return a.Tag + " x" + same.Count;
                AttributeDefinition ad = same[0];
                bool mode = a.Centered
                    ? ad.HorizontalMode == TextHorizontalMode.TextCenter && ad.VerticalMode == TextVerticalMode.TextVerticalMid
                    : ad.HorizontalMode == TextHorizontalMode.TextLeft && ad.VerticalMode == TextVerticalMode.TextBase;
                if (ad.Prompt != a.Prompt || ad.TextString != a.DefaultValue || !Near(ad.Height, a.Height) || !mode ||
                    !Near(a.Centered ? ad.AlignmentPoint : ad.Position, a.X, a.Y) || ad.Invisible || ad.Constant)
                    return a.Tag + " mismatch";
            }
            return null;
        }

        private static string CheckAttrRefs(Transaction tr, BlockReference br, GbtSymbolDefinition def)
        {
            List<AttributeReference> attrs = Attributes(tr, br);
            if (attrs.Count != def.Attributes.Count) return "refs=" + attrs.Count;
            foreach (GbtSymbolAttribute a in def.Attributes)
            {
                string v = Attr(attrs, a.Tag);
                if (v != a.DefaultValue) return a.Tag + "=" + (v ?? "<missing>");
            }
            return null;
        }

        private static AttributeReference AttrRef(Transaction tr, ObjectId refId, string tag)
        {
            return Attributes(tr, (BlockReference)tr.GetObject(refId, OpenMode.ForRead)).Find(a => a.Tag == tag);
        }

        private static bool AttrAt(AttributeReference a, string value, bool centered, double x, double y, double h)
        {
            return a != null && a.TextString == value && Near(centered ? a.AlignmentPoint : a.Position, x, y) && Near(a.Height, h);
        }

        private static string Describe(AttributeReference a)
        {
            return a == null ? "missing" : a.Tag + "=" + a.TextString + " pos=" + F(a.Position.X) + "," + F(a.Position.Y) +
                " align=" + F(a.AlignmentPoint.X) + "," + F(a.AlignmentPoint.Y) + " h=" + F(a.Height);
        }

        private static void CheckSymbols(Ctx c, Database db)
        {
            string equipBase = GbtDrawing.SymbolBlockName("equip_tag");
            string badHandle = Read(db, delegate(Transaction tr)
            {
                for (int i = 0; i < LegacySymbolBlocks.Length; i++)
                    if (Id(tr, db.BlockTableId, LegacySymbolBlocks[i]).IsNull)
                        Append(tr, CreateBlock(tr, db, LegacySymbolBlocks[i]), new Circle(new Point3d(99 + i, 99, 0), Vector3d.ZAxis, 1.23));
                ObjectId bad = Id(tr, db.BlockTableId, equipBase);
                if (bad.IsNull)
                {
                    bad = CreateBlock(tr, db, equipBase);
                    Append(tr, bad, new AttributeDefinition(Point3d.Origin, "X", "WRONG_TAG", "旧版", ObjectId.Null) { Height = 2.5 });
                    Append(tr, bad, new DBText { Position = new Point3d(0, 5, 0), Height = 2.5, TextString = "LEGACY_EQUIP" });
                }
                return bad.Handle.ToString();
            });
            string sentinelsBefore = Read(db, delegate(Transaction tr) { return SentinelSignature(tr, db); });
            c.Check(sentinelsBefore != null, "legacy symbol sentinels present (precondition)", string.Join(",", LegacySymbolBlocks));

            // V14-S2-R1-01: seed GBT_SYM_DATUM_v3 identical to the model except DATUM AlignmentPoint.Z = 10.
            string datumBase = GbtDrawing.SymbolBlockName("datum");
            string datumHandle = Read(db, delegate(Transaction tr)
            {
                ObjectId drift = Id(tr, db.BlockTableId, datumBase);
                if (!drift.IsNull) return drift.Handle.ToString();
                if (Id(tr, db.LayerTableId, GbtDrawing.LayerSymbol).IsNull)
                {
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                    var layer = new LayerTableRecord { Name = GbtDrawing.LayerSymbol };
                    lt.Add(layer);
                    tr.AddNewlyCreatedDBObject(layer, true);
                }
                drift = CreateBlock(tr, db, datumBase);
                foreach (GbtSymbolLine l in GbtSymbolGeometry.GetDefinition("datum").Lines)
                    Append(tr, drift, new Line(new Point3d(l.X1, l.Y1, 0), new Point3d(l.X2, l.Y2, 0)) { Layer = GbtDrawing.LayerSymbol });
                var ad = new AttributeDefinition(new Point3d(3, 3, 0), "A", "DATUM", "基准代号", GbtDrawing.EnsureChineseTextStyle(tr, db))
                {
                    Layer = GbtDrawing.LayerSymbol, Height = 3.2,
                    HorizontalMode = TextHorizontalMode.TextCenter, VerticalMode = TextVerticalMode.TextVerticalMid,
                };
                ad.AlignmentPoint = new Point3d(3, 3, 10);
                Append(tr, drift, ad);
                return drift.Handle.ToString();
            });

            // S2-09: each insertion is its own committed transaction (as in the continuous loop).
            GbtSettings s = MakeSettings("机械", "A3", 1, false);
            var equipIds = new List<ObjectId>();
            foreach (string tag in new[] { "V-101", "V-102" })
                equipIds.Add(Read(db, tr => GbtDrawing.InsertSymbol(tr, db, s, "equip_tag",
                    new Point3d(500 + 50 * equipIds.Count, 100, 0), Values("EQUIP_TAG", tag))));

            var points = new List<Point3d>();
            var refIds = new List<ObjectId>();
            Read(db, delegate(Transaction tr)
            {
                foreach (SymbolSpec sym in GbtCatalog.Symbols)
                {
                    var pt = new Point3d(10 + (points.Count % 8) * 50, -60 - (points.Count / 8) * 40, 0);
                    points.Add(pt);
                    refIds.Add(GbtDrawing.InsertSymbol(tr, db, s, sym.Key, pt));
                }
                return refIds.Count;
            });
            Inspect(db, delegate(Transaction tr)
            {
                // S2-01..05/12: every returned id resolves to the committed reference; attributes read back by Tag.
                int refsOk = 0, v3 = 0, v2 = 0, v1 = 0, defsOk = 0, valuesOk = 0, noStatic = 0, plainOk = 0;
                for (int i = 0; i < GbtCatalog.Symbols.Length && i < refIds.Count; i++)
                {
                    string key = GbtCatalog.Symbols[i].Key;
                    GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(key);
                    ObjectId id = refIds[i];
                    BlockReference br = id.IsNull || id.IsErased ? null : tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (br == null || br.Name != ActualSymbolBlock(key) || !Near(br.Position, points[i].X, points[i].Y) ||
                        !Near(br.ScaleFactors.X, 1.0))
                    {
                        c.Check(false, "symbol reference " + key, br == null ? "missing" : br.Name + " at " + F(br.Position.X) + "," + F(br.Position.Y));
                        continue;
                    }
                    refsOk++;
                    if (def.Version == 3) v3++; else if (def.Version == 2) v2++; else v1++;
                    if (def.Version != 3)
                    {
                        if (AttrDefs(tr, br.BlockTableRecord).Count == 0 && br.AttributeCollection.Count == 0) plainOk++;
                        else c.Check(false, "plain symbol without attributes " + key, null);
                        continue;
                    }
                    string defError = CheckAttrDefs(tr, br.BlockTableRecord, def);
                    string refError = CheckAttrRefs(tr, br, def);
                    int statics = Entities<DBText>(tr, br.BlockTableRecord).Count;
                    if (defError == null) defsOk++; else c.Check(false, "attribute definitions " + key, defError);
                    if (refError == null) valuesOk++; else c.Check(false, "attribute references " + key, refError);
                    if (statics == 0) noStatic++; else c.Check(false, "no static text " + key, "texts=" + statics);
                }
                c.Check(refsOk == 34 && GbtCatalog.Symbols.Length == 34, "S2-01 symbol references verified after commit", refsOk + "/" + GbtCatalog.Symbols.Length);
                c.Check(v3 == 17 && v2 == 2 && v1 == 15, "S2-02 symbol versions", "v3=" + v3 + " v2=" + v2 + " v1=" + v1);
                c.Check(defsOk == 17, "S2-03 native attribute definitions", defsOk + "/17");
                c.Check(valuesOk == 17, "S2-04 attribute references carry values by Tag", valuesOk + "/17");
                c.Check(noStatic == 17, "S2-05 _v3 blocks have no static DBText", noStatic + "/17");
                c.Check(plainOk == 17, "S2-12 _v1/_v2 symbols carry no attributes", plainOk + "/17");

                List<DBText> nt = Entities<DBText>(tr, Id(tr, db.BlockTableId, GbtDrawing.SymbolBlockName("north")));
                List<DBText> ct = Entities<DBText>(tr, Id(tr, db.BlockTableId, GbtDrawing.SymbolBlockName("centerline")));
                c.Check(nt.Count == 1 && nt[0].TextString == "N" && ct.Count == 1 && ct[0].TextString == "CL",
                    "S2-05 north N / centerline CL static text kept", "north=" + nt.Count + " centerline=" + ct.Count);

                string sentinelsAfter = SentinelSignature(tr, db);
                c.Check(sentinelsAfter != null && sentinelsAfter == sentinelsBefore, "S2-10 legacy symbol blocks untouched", sentinelsAfter ?? "changed");

                BlockReference e1 = (BlockReference)tr.GetObject(equipIds[0], OpenMode.ForRead);
                BlockReference e2 = (BlockReference)tr.GetObject(equipIds[1], OpenMode.ForRead);
                string t1 = Attr(Attributes(tr, e1), "EQUIP_TAG"), t2 = Attr(Attributes(tr, e2), "EQUIP_TAG");
                c.Check(e1.Name == equipBase + "_1" && e2.BlockTableRecord == e1.BlockTableRecord && t1 == "V-101" && t2 == "V-102" &&
                    Id(tr, db.BlockTableId, equipBase + "_2").IsNull, "S2-09 incompatible _v3 falls back to _v3_1 and is reused",
                    "names=" + e1.Name + "," + e2.Name + " values=" + t1 + "," + t2);
                ObjectId badId = Id(tr, db.BlockTableId, equipBase);
                List<AttributeDefinition> bd = AttrDefs(tr, badId);
                List<DBText> btx = Entities<DBText>(tr, badId);
                c.Check(badId.Handle.ToString() == badHandle && bd.Count == 1 && bd[0].Tag == "WRONG_TAG" && bd[0].TextString == "X" &&
                    btx.Count == 1 && btx[0].TextString == "LEGACY_EQUIP" && Entities<Entity>(tr, badId).Count == 1,
                    "S2-09 incompatible " + equipBase + " untouched", "defs=" + bd.Count + " texts=" + btx.Count);

                ObjectId valve = Id(tr, db.BlockTableId, "GBT_SYM_VALVE_v2");
                List<Line> vl = Entities<Line>(tr, valve);
                bool mirrored = vl.TrueForAll(delegate(Line l)
                {
                    return HasSegment(vl, null, -l.StartPoint.X, l.StartPoint.Y, -l.EndPoint.X, l.EndPoint.Y);
                });
                c.Check(vl.Count == 10 && Entities<Circle>(tr, valve).Count == 0 && Entities<Arc>(tr, valve).Count == 0 &&
                    Entities<DBText>(tr, valve).Count == 0 && mirrored && !HasSegment(vl, null, 0, 4, 0, -4),
                    "VALVE_v2 geometry", "lines=" + vl.Count + " mirrored=" + mirrored);

                ObjectId sprinkler = Id(tr, db.BlockTableId, "GBT_SYM_SPRINKLER_v2");
                List<Line> sl = Entities<Line>(tr, sprinkler);
                List<Circle> sc = Entities<Circle>(tr, sprinkler);
                c.Check(sc.Count == 1 && Near(sc[0].Center, 0, 0) && Near(sc[0].Radius, 1.7) && sl.Count == 4 &&
                    !HasSegment(sl, null, 0, 9, 0, 5), "SPRINKLER_v2 geometry", "circles=" + sc.Count + " lines=" + sl.Count);

                ObjectId pile = Id(tr, db.BlockTableId, GbtDrawing.SymbolBlockName("pile"));
                List<Circle> pc = Entities<Circle>(tr, pile);
                List<AttributeDefinition> pd = AttrDefs(tr, pile);
                bool attrOk = pd.Count == 1 && pd[0].Tag == "PILE_NO" && Near(pd[0].Position, 5.2, 2.5) &&
                    Math.Sqrt(pd[0].Position.X * pd[0].Position.X + pd[0].Position.Y * pd[0].Position.Y) > 4.2;
                c.Check(pc.Count == 1 && Near(pc[0].Center, 0, 0) && Near(pc[0].Radius, 4.2) && Entities<Line>(tr, pile).Count == 2 &&
                    Entities<DBText>(tr, pile).Count == 0 && attrOk, "S2-11 PILE_v3 geometry", "circles=" + pc.Count + " defs=" + pd.Count);
            });

            // S2-06..08: values by Tag, shared definition, block transform applied exactly once (scale 2).
            GbtSettings s2 = MakeSettings("机械", "A3", 2, false);
            var scaled = new List<ObjectId>();
            Read(db, delegate(Transaction tr)
            {
                scaled.Add(GbtDrawing.InsertSymbol(tr, db, s2, "index", new Point3d(100, 200, 0), Values("DETAIL_NO", "009")));
                scaled.Add(GbtDrawing.InsertSymbol(tr, db, s2, "index", new Point3d(150, 200, 0), Values("DETAIL_NO", "010")));
                scaled.Add(GbtDrawing.InsertSymbol(tr, db, s2, "pile", new Point3d(100, 200, 0), Values("PILE_NO", "12")));
                scaled.Add(GbtDrawing.InsertSymbol(tr, db, s2, "elevation", new Point3d(100, 200, 0), Values("ELEVATION", "+3.600")));
                return 0;
            });
            Inspect(db, delegate(Transaction tr)
            {
                AttributeReference d1 = AttrRef(tr, scaled[0], "DETAIL_NO"), s1 = AttrRef(tr, scaled[0], "SHEET_NO");
                AttributeReference d2 = AttrRef(tr, scaled[1], "DETAIL_NO");
                ObjectId b1 = ((BlockReference)tr.GetObject(scaled[0], OpenMode.ForRead)).BlockTableRecord;
                ObjectId b2 = ((BlockReference)tr.GetObject(scaled[1], OpenMode.ForRead)).BlockTableRecord;
                AttributeDefinition def = AttrDefs(tr, b1).Find(a => a.Tag == "DETAIL_NO");
                c.Check(d1 != null && d2 != null && d1.TextString == "009" && d2.TextString == "010" && s1 != null && s1.TextString == "A" &&
                    b1 == b2 && def != null && def.TextString == "1", "S2-06 per-reference values share one definition",
                    Describe(d1) + " / " + Describe(d2));
                c.Check(AttrAt(d1, "009", true, 100, 204.4, 5.6) && AttrAt(s1, "A", true, 100, 195.6, 5.6) &&
                    AttrAt(d2, "010", true, 150, 204.4, 5.6), "S2-07 centered attributes transformed once",
                    Describe(d1) + " / " + Describe(s1) + " / " + Describe(d2));
                AttributeReference p = AttrRef(tr, scaled[2], "PILE_NO"), e = AttrRef(tr, scaled[3], "ELEVATION");
                c.Check(AttrAt(p, "12", false, 110.4, 205.0, 5.6) && AttrAt(e, "+3.600", false, 109, 209, 5.6),
                    "S2-08 left attributes transformed once", Describe(p) + " / " + Describe(e));
                string indexName = ((BlockReference)tr.GetObject(scaled[0], OpenMode.ForRead)).Name;
                c.Check(indexName == GbtDrawing.SymbolBlockName("index") && b1 == b2, "R1-01 compatible _v3 block reused (positive control)",
                    indexName);
            });

            // V14-S2-R1-01: the Z-drifted _v3 is rejected; two committed inserts both reuse _v3_1 on the Z = 0 plane.
            var datumIds = new List<ObjectId>();
            foreach (string v in new[] { "A", "B" })
                datumIds.Add(Read(db, tr => GbtDrawing.InsertSymbol(tr, db, s2, "datum", new Point3d(100, 200, 0), Values("DATUM", v))));
            Inspect(db, delegate(Transaction tr)
            {
                ObjectId driftId = Id(tr, db.BlockTableId, datumBase);
                List<AttributeDefinition> dd = AttrDefs(tr, driftId);
                c.Check(driftId.Handle.ToString() == datumHandle && dd.Count == 1 && dd[0].Tag == "DATUM" && Near(dd[0].AlignmentPoint.Z, 10.0) &&
                    Entities<Line>(tr, driftId).Count == GbtSymbolGeometry.GetDefinition("datum").Lines.Count,
                    "R1-01 Z-drifted " + datumBase + " untouched", "defs=" + dd.Count + (dd.Count == 1 ? " z=" + F(dd[0].AlignmentPoint.Z) : ""));

                BlockReference r1 = (BlockReference)tr.GetObject(datumIds[0], OpenMode.ForRead);
                BlockReference r2 = (BlockReference)tr.GetObject(datumIds[1], OpenMode.ForRead);
                c.Check(r1.Name == datumBase + "_1" && r2.Name == datumBase + "_1" && r1.BlockTableRecord == r2.BlockTableRecord &&
                    Id(tr, db.BlockTableId, datumBase + "_2").IsNull, "R1-01 Z-drifted _v3 falls back to _v3_1 and is reused",
                    r1.Name + "," + r2.Name);

                AttributeReference a1 = AttrRef(tr, datumIds[0], "DATUM"), a2 = AttrRef(tr, datumIds[1], "DATUM");
                c.Check(AttrAt(a1, "A", true, 106, 206, 6.4) && Near(a1.AlignmentPoint.Z, 0) &&
                    a2 != null && a2.TextString == "B" && Near(a2.AlignmentPoint.Z, 0), "R1-01 datum attributes on Z = 0",
                    Describe(a1) + " z=" + (a1 == null ? "-" : F(a1.AlignmentPoint.Z)) + " / " + Describe(a2));

                bool flat = Entities<Line>(tr, r1.BlockTableRecord).TrueForAll(l => Near(l.StartPoint.Z, 0) && Near(l.EndPoint.Z, 0)) &&
                    AttrDefs(tr, r1.BlockTableRecord).TrueForAll(d => Near(d.AlignmentPoint.Z, 0) && Near(d.Position.Z, 0));
                c.Check(flat, "R1-01 " + datumBase + "_1 geometry on Z = 0", null);
            });

            // S2-13: an aborted insertion leaves nothing behind and does not disturb committed symbols.
            int before = Read(db, tr => Entities<Entity>(tr, db.CurrentSpaceId).Count);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                GbtDrawing.InsertSymbol(tr, db, s, "axis", new Point3d(300, 300, 0), Values("AXIS_NO", "99"));
                tr.Abort();
            }
            Inspect(db, delegate(Transaction tr)
            {
                int after = Entities<Entity>(tr, db.CurrentSpaceId).Count;
                BlockReference ghost = FindReference(tr, db.CurrentSpaceId, GbtDrawing.SymbolBlockName("axis"), 300, 300);
                var kept = new List<ObjectId>(refIds);
                kept.AddRange(scaled);
                kept.AddRange(equipIds);
                kept.AddRange(datumIds);
                bool intact = kept.TrueForAll(id => !id.IsNull && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is BlockReference);
                c.Check(after == before && ghost == null && intact, "S2-13 aborted insertion leaves no residue",
                    "before=" + before + " after=" + after + " ghost=" + (ghost != null) + " intact=" + intact);
            });
        }

        // 0) S6-R1-04: GBTRESTYLEALL with 0 dimensions on a clean style table creates no style and changes nothing.
        private static int CountDimStyles(Transaction tr, Database db)
        {
            int n = 0;
            foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead)) n++;
            return n;
        }

        private static void CheckRestyleNoOp(Ctx c, Document doc)
        {
            Database db = doc.Database;
            const string target = "GBT-通用-A3";
            int countBefore = Read(db, delegate(Transaction tr) { return CountDimStyles(tr, db); });
            bool hadTargetBefore = Read(db, delegate(Transaction tr) { return !Id(tr, db.DimStyleTableId, target).IsNull; });
            ObjectId currentBefore = db.Dimstyle;
            int skippedLocked;
            string styleName;
            int changed = GbtCommands.RunRestyleAll(doc, MakeSettings("通用", "A3", 1, false), out skippedLocked, out styleName);
            Inspect(db, delegate(Transaction tr)
            {
                int countAfter = CountDimStyles(tr, db);
                bool created = !Id(tr, db.DimStyleTableId, target).IsNull;
                c.Check(changed == 0 && skippedLocked == 0 && !hadTargetBefore && !created && countAfter == countBefore &&
                    db.Dimstyle == currentBefore, "restyle-all with 0 dimensions is a no-op",
                    "changed=" + changed + " skippedLocked=" + skippedLocked + " targetCreated=" + created +
                    " dimstyles=" + countBefore + "->" + countAfter + " currentKept=" + (db.Dimstyle == currentBefore));
            });
        }

        // 5) GBTRESTYLE / GBTRESTYLEALL (S4-R1-01: pickfirst, locked layers, non-dimensions).
        private static void CheckRestyle(Ctx c, Document doc)
        {
            Database db = doc.Database;
            GbtSettings gen = MakeSettings("通用", "A3", 1, false);
            string genName = GbtDrawing.GetDimStyleName(gen);
            int changed, skippedLocked;
            string styleName;

            MethodInfo restyle = typeof(GbtCommands).GetMethod("GbtRestyle");
            object[] attrs = restyle == null ? new object[0] : restyle.GetCustomAttributes(typeof(CommandMethodAttribute), false);
            bool pickSet = attrs.Length == 1 && (((CommandMethodAttribute)attrs[0]).Flags & CommandFlags.UsePickSet) == CommandFlags.UsePickSet;
            c.Check(pickSet, "GBTRESTYLE declares CommandFlags.UsePickSet", null);

            try
            {
                ObjectId dim1, dim2, dimLocked, nonDim, mechA3;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Style(tr, db, genName, OpenMode.ForWrite).Dimtxt = 7.7;
                    mechA3 = Id(tr, db.DimStyleTableId, "GBT-机械-A3");
                    db.Dimstyle = mechA3;
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    LayerTableRecord locked;
                    if (lt.Has(LockedLayer)) locked = (LayerTableRecord)tr.GetObject(lt[LockedLayer], OpenMode.ForWrite);
                    else
                    {
                        lt.UpgradeOpen();
                        locked = new LayerTableRecord { Name = LockedLayer };
                        lt.Add(locked);
                        tr.AddNewlyCreatedDBObject(locked, true);
                    }
                    locked.IsLocked = false;
                    ObjectId space = db.CurrentSpaceId;
                    dim1 = AddDim(tr, db, space, 0, "0");
                    dim2 = AddDim(tr, db, space, 60, "0");
                    dimLocked = AddDim(tr, db, space, 120, LockedLayer);
                    var line = new Line(new Point3d(0, -330, 0), new Point3d(40, -330, 0));
                    Append(tr, space, line);
                    nonDim = line.ObjectId;
                    locked.IsLocked = true;
                    tr.Commit();
                }

                doc.Editor.SetImpliedSelection(new[] { dim1, dimLocked, nonDim });
                bool ok = GbtCommands.RunRestyleSelection(doc, gen, false, out changed, out skippedLocked, out styleName);
                CheckRestyleReadBack(c, db, "pickfirst restyle", genName, mechA3, dim1, new[] { dim2, dimLocked });
                c.Check(ok && changed == 1 && skippedLocked == 1, "pickfirst restyle counts",
                    "ok=" + ok + " changed=" + changed + " skippedLocked=" + skippedLocked);

                // Safe: the clean-drawing guard proved there were no user dimensions before the first write.
                try { doc.Editor.SetImpliedSelection(new ObjectId[0]); }
                catch (Exception ex) { c.Lines.Add("note: clearing pickfirst failed: " + ex.Message); }
                changed = GbtCommands.RunRestyleAll(doc, gen, out skippedLocked, out styleName);
                CheckRestyleReadBack(c, db, "restyle-all", genName, mechA3, dim2, new[] { dimLocked });
                c.Check(changed >= 1 && skippedLocked == 1, "restyle-all counts", "changed=" + changed + " skippedLocked=" + skippedLocked);
            }
            finally
            {
                ApplyStyle(db, gen);
            }
        }

        private static ObjectId AddDim(Transaction tr, Database db, ObjectId space, double x, string layer)
        {
            var dim = new RotatedDimension(0, new Point3d(x, -300, 0), new Point3d(x + 40, -300, 0),
                new Point3d(x + 20, -290, 0), "", db.Dimstyle) { Layer = layer };
            Append(tr, space, dim);
            return dim.ObjectId;
        }

        // restyled uses the target style, the others do not, the customized target (Dimtxt 7.7) is reused
        // and db.Dimstyle is unchanged.
        private static void CheckRestyleReadBack(Ctx c, Database db, string label, string genName, ObjectId current,
            ObjectId restyled, ObjectId[] untouched)
        {
            Inspect(db, delegate(Transaction tr)
            {
                ObjectId genId = Id(tr, db.DimStyleTableId, genName);
                bool target = ((Dimension)tr.GetObject(restyled, OpenMode.ForRead)).DimensionStyle == genId;
                bool others = Array.TrueForAll(untouched, delegate(ObjectId id)
                {
                    return ((Dimension)tr.GetObject(id, OpenMode.ForRead)).DimensionStyle != genId;
                });
                double txt = Style(tr, db, genName).Dimtxt;
                c.Check(target && others && Near(txt, 7.7) && db.Dimstyle == current, label + " read-back",
                    "target=" + target + " othersUnchanged=" + others + " Dimtxt=" + F(txt) + " currentKept=" + (db.Dimstyle == current));
            });
        }
    }
}
