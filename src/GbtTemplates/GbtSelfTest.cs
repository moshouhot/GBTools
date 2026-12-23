using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using CommandFlags = Autodesk.AutoCAD.Runtime.CommandFlags;
using CommandMethodAttribute = Autodesk.AutoCAD.Runtime.CommandMethodAttribute;
#else
using Bricscad.ApplicationServices;
using Teigha.Colors;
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
    public static partial class GbtSelfTest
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
            // V15-S1c: the whole self-test runs against builtin-gb whatever pack the user has active; the user's pack
            // selection, cache (%LocalAppData%\GBTools\packs) and settings are never read or written.
            using (GbtPackRuntime.UsePackScope(GbtStandardPack.CreateBuiltin()))
            {
                return RunCore(doc, reportPathOverride);
            }
        }

        private static string RunCore(Document doc, string reportPathOverride)
        {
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
                c.Section("3a extended frame sizes", delegate { CheckExtendedFrames(c); });
                c.Section("3b box-fit", delegate { CheckBoxFit(c); });
                c.Section("3c frame XData", delegate { CheckFrameXData(c); });
                c.Section("3d paper space", delegate { CheckPaperSpace(c, doc); });
                c.Section("3e rollback and save/reopen", delegate { CheckRollbackAndReopen(c, db); });
                c.Section("4 symbols", delegate { CheckSymbols(c, db); });
                c.Section("5 restyle", delegate { CheckRestyle(c, doc); });
                c.Section("6 optional dim text alignment", delegate { CheckDimTextAlignment(c); });
                c.Section("7 TTF/SHX font coexistence", delegate { CheckFontCoexistence(c); });
                c.Section("8 discipline layers", delegate { CheckDisciplineLayers(c, db); });
                c.Section("9 standard pack runtime", delegate { CheckStandardPackRuntime(c); });
                c.Section("10 attribute mapping and external DWG resources", delegate { CheckMappingAndResources(c); });
                c.Section("11 read-only DWG standard extraction", delegate { RunExportPackTests(c); });
                c.Section("12 modern UI isolation and pack restyle", delegate { CheckModernUiAndRestyle(c, doc); });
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
                List<string> conflicts = GbtSelfTestReport.FindPreflightConflicts(entities, styles, blocks, layers);
                // V14-S4: GBT-* text styles (GBT-仿宋, GBT-中文-SHX, ...) would make section 7 reuse foreign styles.
                foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead))
                {
                    string name = ((TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
                    if (name != null && name.StartsWith("GBT-", StringComparison.OrdinalIgnoreCase)) conflicts.Add("textstyle:" + name);
                }
                return conflicts;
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

        // ------------------------------------------------------------------
        // V14-S3 sections 3a–3e. Each runs on its own side database; the user's drawing is never touched.
        // ------------------------------------------------------------------

        private static string F6(double v) { return v.ToString("0.######", Inv); }
        private static string Pt(Point3d p) { return F6(p.X) + "," + F6(p.Y) + "," + F6(p.Z); }

        private static void WithDb(Database db, Action<Database> body)
        {
            Database prevWorking = HostApplicationServices.WorkingDatabase;
            HostApplicationServices.WorkingDatabase = db;
            try { body(db); }
            finally { HostApplicationServices.WorkingDatabase = prevWorking; }
        }

        private static void WithSideDb(Action<Database> body)
        {
            using (var sideDb = new Database(true, true)) WithDb(sideDb, body);
        }

        private static ObjectId ModelSpaceId(Transaction tr, Database db)
        {
            return ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
        }

        /// <summary>Non-erased entities owned by a block/space (attribute references are owned by their block reference).</summary>
        private static int CountIds(Transaction tr, ObjectId blockId)
        {
            int n = 0;
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead)) n++;
            return n;
        }

        private static List<ObjectId> ViewportIds(Transaction tr, ObjectId blockId)
        {
            var result = new List<ObjectId>();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead))
                if (tr.GetObject(id, OpenMode.ForRead) is Viewport) result.Add(id);
            return result;
        }

        private sealed class PaperLayoutInfo
        {
            public string Name;
            public ObjectId LayoutId;
            public ObjectId BlockId;
            public PlotPaperUnit Units;
            public int LayoutCount;
        }

        /// <summary>First paper layout by tab order, found through the layout dictionary (no localized layout name assumed).</summary>
        private static PaperLayoutInfo FirstPaperLayout(Transaction tr, Database db)
        {
            ObjectId modelId = ModelSpaceId(tr, db);
            DBDictionary layouts = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            PaperLayoutInfo best = null;
            int bestTab = int.MaxValue, count = 0;
            foreach (DBDictionaryEntry entry in layouts)
            {
                count++;
                Layout layout = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                if (layout == null || layout.BlockTableRecordId.IsNull || layout.BlockTableRecordId == modelId ||
                    string.Equals(entry.Key, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                if (best != null && layout.TabOrder >= bestTab) continue;
                bestTab = layout.TabOrder;
                best = new PaperLayoutInfo
                {
                    Name = layout.LayoutName, LayoutId = entry.Value, BlockId = layout.BlockTableRecordId, Units = layout.PlotPaperUnits,
                };
            }
            if (best != null) best.LayoutCount = count;
            return best;
        }

        /// <summary>null when the 4 outer (if shown) + 4 inner lines and the title block (if shown) match geometry scale g.</summary>
        private static string FrameGeometryError(Transaction tr, ObjectId spaceId, GbtSettings s, Point3d o, double g,
            out BlockReference titleBlock)
        {
            titleBlock = null;
            GbtFrameLayout layout;
            string error;
            if (!GbtValidation.TryValidateFrameLayout(s, out layout, out error)) return "layout invalid: " + error;
            double w = layout.PaperWidthMm * g, h = layout.PaperHeightMm * g;
            List<Line> lines = Entities<Line>(tr, spaceId);
            int outer = RectSegments(lines, GbtDrawing.LayerAux, o.X, o.Y, o.X + w, o.Y + h);
            int inner = RectSegments(lines, GbtDrawing.LayerFrame, o.X + s.MarginLeft * g, o.Y + s.MarginBottom * g,
                o.X + w - s.MarginRight * g, o.Y + h - s.MarginTop * g);
            int expectedOuter = s.ShowOuterBorder ? 4 : 0;
            if (outer != expectedOuter || inner != 4) return "outer=" + outer + "/" + expectedOuter + " inner=" + inner + "/4";
            if (!s.ShowTitleBlock) return null;
            string name = GbtDrawing.GetTitleBlockName(s);
            double tbX = o.X + w - (s.MarginRight + GbtCatalog.TitleBlockWidth) * g, tbY = o.Y + s.MarginBottom * g;
            titleBlock = FindReference(tr, spaceId, name, tbX, tbY);
            if (titleBlock == null) return "title block " + name + " missing at (" + F(tbX) + "," + F(tbY) + ")";
            if (!Near(titleBlock.ScaleFactors.X, g) || !Near(titleBlock.ScaleFactors.Y, g))
                return "title block scale=" + F(titleBlock.ScaleFactors.X) + " expected " + F(g);
            return null;
        }

        /// <summary>TryRead in the caller's (fresh) transaction, judged by the CAD-free evaluator. Returns the identity or null.</summary>
        private static GbtFrameIdentity CheckIdentity(Ctx c, Transaction tr, Database db, ObjectId anchorId, string label,
            string paper, bool landscape, double scale, bool paperSpace, bool outer,
            bool title, ObjectId expectedTitleId, bool viewport, ObjectId expectedViewportId)
        {
            GbtFrameIdentity id;
            string reason;
            bool ok = GbtFrameRecognition.TryRead(tr, db, anchorId, out id, out reason);
            bool titleResolved = id != null && !id.TitleBlockId.IsNull && id.TitleBlockId == expectedTitleId;
            bool viewportResolved = id != null && !id.ViewportId.IsNull && id.ViewportId == expectedViewportId;
            string detail;
            bool pass = GbtSelfTestReport.EvaluateFrameIdentityReadback(ok,
                id == null ? null : id.Paper, paper, id != null && id.Landscape, landscape, id == null ? 0 : id.Scale, scale,
                id != null && id.IsPaperSpace, paperSpace, id != null && id.HasOuterBorder, outer,
                id != null && id.HasTitleBlock, title, titleResolved,
                id != null && id.HasViewport, viewport, viewportResolved, out detail);
            c.Check(pass, label, ok ? detail : "reason=" + reason + " " + detail);
            return ok ? id : null;
        }

        private static bool CheckViewport(Ctx c, Transaction tr, ObjectId vpId, string label, double centerX, double centerY,
            GbtPaperRect rect, double plotScale, double targetX, double targetY)
        {
            Viewport vp = vpId.IsNull || vpId.IsErased ? null : tr.GetObject(vpId, OpenMode.ForRead) as Viewport;
            string detail;
            bool pass = GbtSelfTestReport.EvaluateViewportReadback(vp != null,
                vp == null ? 0 : vp.CenterPoint.X, vp == null ? 0 : vp.CenterPoint.Y, centerX, centerY,
                vp == null ? 0 : vp.Width, vp == null ? 0 : vp.Height, rect.Width, rect.Height,
                vp == null ? 0 : vp.CustomScale, plotScale, vp == null ? 0 : vp.ViewHeight,
                vp == null ? 0 : vp.ViewTarget.X, vp == null ? 0 : vp.ViewTarget.Y, targetX, targetY,
                vp == null ? 0 : vp.ViewCenter.X, vp == null ? 0 : vp.ViewCenter.Y, vp != null && vp.On, out detail);
            return c.Check(pass, label, detail);
        }

        /// <summary>Viewport rectangle (relative to the frame origin) lies inside one drawable region of the frame.</summary>
        private static bool InsideDrawable(Viewport vp, Point3d origin, GbtSettings s, out string detail)
        {
            detail = null;
            GbtFrameLayout layout;
            string error;
            if (vp == null) { detail = "viewport missing"; return false; }
            if (!GbtValidation.TryValidateFrameLayout(s, out layout, out error)) { detail = error; return false; }
            double x1 = vp.CenterPoint.X - vp.Width / 2 - origin.X, y1 = vp.CenterPoint.Y - vp.Height / 2 - origin.Y;
            double x2 = x1 + vp.Width, y2 = y1 + vp.Height;
            detail = "vp=(" + F(x1) + "," + F(y1) + ")-(" + F(x2) + "," + F(y2) + ")";
            foreach (GbtDrawableRegion r in GbtFrameRecommendation.GetDrawableRegions(s, layout))
            {
                if (x1 >= r.Rect.X - Tol && y1 >= r.Rect.Y - Tol && x2 <= r.Rect.Right + Tol && y2 <= r.Rect.Top + Tol)
                {
                    detail += " in " + r.Region;
                    return true;
                }
            }
            return false;
        }

        private static bool RectIs(GbtPaperRect r, double x, double y, double w, double h)
        {
            return r != null && Near(r.X, x) && Near(r.Y, y) && Near(r.Width, w) && Near(r.Height, h);
        }

        private static string RectText(GbtPaperRect r)
        {
            return r == null ? "rect=null" : "rect=(" + F(r.X) + "," + F(r.Y) + "," + F(r.Width) + "," + F(r.Height) + ")";
        }

        /// <summary>Handle → state of every viewport in a paper space (CustomScale is derived from ViewHeight, so not read).</summary>
        private static Dictionary<string, string> ViewportSignatures(Transaction tr, ObjectId paperSpaceId)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ObjectId id in ViewportIds(tr, paperSpaceId))
            {
                Viewport vp = (Viewport)tr.GetObject(id, OpenMode.ForRead);
                result[vp.Handle.ToString()] = Pt(vp.CenterPoint) + " " + F6(vp.Width) + "x" + F6(vp.Height) + " vh=" + F6(vp.ViewHeight) +
                    " target=" + Pt(vp.ViewTarget) + " vc=" + F6(vp.ViewCenter.X) + "," + F6(vp.ViewCenter.Y) + " on=" + vp.On;
            }
            return result;
        }

        private static string ChangedSignatures(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            var changed = new List<string>();
            foreach (KeyValuePair<string, string> kv in before)
            {
                string now;
                if (!after.TryGetValue(kv.Key, out now)) changed.Add(kv.Key + " removed");
                else if (now != kv.Value) changed.Add(kv.Key + " " + kv.Value + " -> " + now);
            }
            return string.Join("; ", changed.ToArray());
        }

        /// <summary>Id, handle, type, layer and extents (Xline: base point and direction) — proves an entity was not modified.</summary>
        private static string EntitySignature(Transaction tr, ObjectId id)
        {
            if (id.IsNull || id.IsErased) return "erased";
            Entity e = (Entity)tr.GetObject(id, OpenMode.ForRead);
            string head = e.Handle + ":" + e.GetType().Name + ":" + e.Layer;
            Xline x = e as Xline;
            if (x != null) return head + " base=" + Pt(x.BasePoint) + " dir=" + F6(x.UnitDir.X) + "," + F6(x.UnitDir.Y);
            Extents3d ext = e.GeometricExtents;
            string sig = head + " " + Pt(ext.MinPoint) + " " + Pt(ext.MaxPoint);
            BlockReference br = e as BlockReference;
            if (br != null) sig += " pos=" + Pt(br.Position) + " rot=" + F6(br.Rotation);
            return sig;
        }

        private static string Signatures(Transaction tr, List<ObjectId> ids)
        {
            var parts = new List<string>();
            foreach (ObjectId id in ids) parts.Add(EntitySignature(tr, id));
            return string.Join(" | ", parts.ToArray());
        }

        private static ObjectId ResolveHandle(Database db, string hex)
        {
            long value;
            ObjectId id;
            if (string.IsNullOrEmpty(hex) || !long.TryParse(hex, NumberStyles.HexNumber, Inv, out value) || value <= 0) return ObjectId.Null;
            try { id = db.GetObjectId(false, new Handle(value), 0); }
            catch (Exception) { return ObjectId.Null; }
            return id.IsNull || id.IsErased ? ObjectId.Null : id;
        }

        private static bool DeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // 3a) 10 extended papers × landscape/portrait committed on a side database.
        private static void CheckExtendedFrames(Ctx c)
        {
            var cases = new List<KeyValuePair<GbtSettings, Point3d>>();
            foreach (PaperSpec paper in GbtCatalog.FramePapers)
            {
                if (GbtCatalog.IsBasePaper(paper)) continue;
                foreach (bool landscape in new[] { true, false })
                {
                    GbtSettings s = MakeSettings("机械", "A3", 1, false);
                    GbtTitleBlockModel.ApplyPaperChange(s, paper.Name);
                    s.Landscape = landscape;
                    s.Normalize();
                    cases.Add(new KeyValuePair<GbtSettings, Point3d>(s,
                        new Point3d((cases.Count % 4) * 2000.0, (cases.Count / 4) * 2000.0, 0)));
                }
            }
            c.Check(cases.Count == 20, "extended papers x orientations", cases.Count + "/20");

            WithSideDb(delegate(Database db)
            {
                ObjectId modelId = Read(db, tr => ModelSpaceId(tr, db));
                List<GbtFrameInfo> infos = Read(db, delegate(Transaction tr)
                {
                    var list = new List<GbtFrameInfo>();
                    foreach (KeyValuePair<GbtSettings, Point3d> k in cases) list.Add(GbtDrawing.CreateFrame(tr, db, k.Key, k.Value));
                    return list;
                });

                int ok = 0;
                var blockNames = new Dictionary<string, string>(StringComparer.Ordinal);
                var sheetLabels = new Dictionary<string, string>(StringComparer.Ordinal);
                Inspect(db, delegate(Transaction tr)
                {
                    for (int i = 0; i < cases.Count; i++)
                    {
                        GbtSettings s = cases[i].Key;
                        Point3d o = cases[i].Value;
                        PaperSpec p = GbtCatalog.GetPaper(s.Paper);
                        double ew = s.Landscape ? p.Width : p.Height, eh = s.Landscape ? p.Height : p.Width;
                        BlockReference tb;
                        string geo = FrameGeometryError(tr, modelId, s, o, 1, out tb);
                        List<AttributeReference> a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                        string blockName = tb == null ? null : tb.Name;
                        bool good = geo == null && Near(infos[i].Width, ew) && Near(infos[i].Height, eh) && a.Count == 12 &&
                            Attr(a, "F06") == p.Name && Attr(a, "F05") == "1:1" && blockName != null &&
                            blockName.IndexOf("_" + p.CadKey + "_", StringComparison.Ordinal) >= 0;
                        if (good) ok++;
                        else c.Check(false, "frame " + p.Name + (s.Landscape ? " landscape" : " portrait"), (geo ?? "geometry ok") +
                            " size=" + F(infos[i].Width) + "x" + F(infos[i].Height) + " expected " + F(ew) + "x" + F(eh) +
                            " block=" + blockName + " attrs=" + a.Count + " F05=" + Attr(a, "F05") + " F06=" + Attr(a, "F06"));
                        if (s.Landscape && blockName != null)
                        {
                            blockNames[p.Name] = blockName;
                            sheetLabels[p.Name] = Attr(a, "F06");
                        }
                    }
                });
                c.Check(ok == cases.Count, "extended frames committed read-back (borders, title block, 图幅, 比例)", ok + "/" + cases.Count);

                string[] exactNames = { "A3×4", "A0+1/2", "A1+1/2" };
                double[,] exactSizes = { { 1189, 420 }, { 1783, 841 }, { 1261, 594 } };
                for (int j = 0; j < exactNames.Length; j++)
                {
                    string name = exactNames[j];
                    int i = cases.FindIndex(k => k.Key.Paper == name && k.Key.Landscape);
                    bool exact = i >= 0 && Near(infos[i].Width, exactSizes[j, 0]) && Near(infos[i].Height, exactSizes[j, 1]);
                    c.Check(exact, name + " landscape is exactly " + F(exactSizes[j, 0]) + "x" + F(exactSizes[j, 1]),
                        i < 0 ? "missing" : F(infos[i].Width) + "x" + F(infos[i].Height));
                }

                string quarter, quarterSheet, a2Half, a3x3;
                blockNames.TryGetValue("A0+1/4", out quarter);
                sheetLabels.TryGetValue("A0+1/4", out quarterSheet);
                c.Check(quarter != null && quarter.StartsWith("GBT_TB_", StringComparison.Ordinal) &&
                    quarter.IndexOf("_A0_P1_4_", StringComparison.Ordinal) >= 0 && quarterSheet == "A0+1/4",
                    "A0+1/4 block uses CadKey A0_P1_4, 图幅 reads A0+1/4", "block=" + quarter + " F06=" + quarterSheet);
                blockNames.TryGetValue("A2+1/2", out a2Half);
                blockNames.TryGetValue("A3×3", out a3x3);
                c.Check(a2Half != null && a3x3 != null && a2Half != a3x3, "A2+1/2 and A3×3 (both 891x420) use distinct title blocks",
                    a2Half + " / " + a3x3);

                // ShowOuterBorder=false: 4 inner lines only, anchor = inner bottom edge.
                GbtSettings bare = MakeSettings("机械", "A3", 1, false);
                GbtTitleBlockModel.ApplyPaperChange(bare, "A3×4");
                bare.ShowOuterBorder = false;
                bare.Normalize();
                Point3d bareOrigin = new Point3d(0, -3000, 0);
                GbtFrameInfo bareInfo = Read(db, tr => GbtDrawing.CreateFrame(tr, db, bare, bareOrigin));
                Inspect(db, delegate(Transaction tr)
                {
                    BlockReference tb;
                    string geo = FrameGeometryError(tr, modelId, bare, bareOrigin, 1, out tb);
                    Line anchor = bareInfo.AnchorId.IsNull ? null : tr.GetObject(bareInfo.AnchorId, OpenMode.ForRead) as Line;
                    double innerY = bareOrigin.Y + bare.MarginBottom;
                    bool anchorOk = anchor != null && anchor.Layer == GbtDrawing.LayerFrame &&
                        Near(anchor.StartPoint.Y, innerY) && Near(anchor.EndPoint.Y, innerY);
                    c.Check(geo == null && bareInfo.FrameEntityCount == 4 && anchorOk,
                        "A3×4 without outer border: 4 inner lines + inner-bottom anchor",
                        (geo ?? "geometry ok") + " frameEntities=" + bareInfo.FrameEntityCount + " anchorOk=" + anchorOk);
                    CheckIdentity(c, tr, db, bareInfo.AnchorId, "A3×4 without outer border XData", "A3×4", true, 1, false, false,
                        true, bareInfo.TitleBlockId, false, ObjectId.Null);
                });
            });
        }

        private sealed class BoxFitOutcome
        {
            public string Stage; // "bounds", "recommend" or "frame"
            public string Error;
            public GbtSelectionBounds Bounds;
            public GbtFrameFitResult Fit;
            public GbtFrameInfo Info;
            public double OriginX;
            public double OriginY;
        }

        private static GbtFrameFitRequest BoxFitRequest()
        {
            return new GbtFrameFitRequest
            {
                Template = MakeSettings("机械", "A3", 1, false),
                Orientation = GbtFrameOrientation.Landscape,
                AllowedPapers = new[] { "A3" },
                AllowedScales = new double[] { 1, 2, 5, 10, 20, 50, 100 },
            };
        }

        /// <summary>The GBTBOXFIT pipeline without prompts: read-only bounds → pure recommendation → origin → frame.</summary>
        private static BoxFitOutcome RunBoxFitPipeline(Database db, ObjectId modelId, ObjectId[] ids, GbtFrameFitRequest request)
        {
            var o = new BoxFitOutcome { Stage = "bounds" };
            Inspect(db, delegate(Transaction tr)
            {
                GbtSelectionBounds b;
                string error;
                if (GbtSelectionExtents.TryGetSelectionBounds(tr, db, modelId, ids, out b, out error)) o.Bounds = b;
                else o.Error = error;
            });
            if (o.Bounds == null) return o;

            o.Stage = "recommend";
            request.Width = o.Bounds.Width;
            request.Height = o.Bounds.Height;
            GbtFrameFitResult fit;
            string fitError;
            if (!GbtFrameRecommendation.TryRecommend(request, out fit, out fitError))
            {
                o.Error = fitError;
                return o;
            }
            o.Fit = fit;

            o.Stage = "frame";
            GbtFrameFitResult.ComputeFrameOrigin(o.Bounds.CenterX, o.Bounds.CenterY, fit.ContentRect, fit.Settings.Scale,
                out o.OriginX, out o.OriginY);
            o.Info = Read(db, tr => GbtDrawing.CreateFrame(tr, db, fit.Settings, new Point3d(o.OriginX, o.OriginY, 0),
                GbtFramePlacement.ForModelSpace(modelId, fit.Settings.Scale)));
            return o;
        }

        /// <summary>Diagonal Line spanning exactly (x,y)-(x+w,y+h), inner Circle, 30° rotated BlockReference and an Xline.</summary>
        private static ObjectId[] MakeBox(Transaction tr, ObjectId modelId, ObjectId blockId, double x, double y, double w, double h)
        {
            var centre = new Point3d(x + w / 2, y + h / 2, 0);
            Entity[] parts =
            {
                new Line(new Point3d(x, y, 0), new Point3d(x + w, y + h, 0)),
                new Circle(centre, Vector3d.ZAxis, Math.Min(w, h) / 4),
                new BlockReference(centre, blockId) { Rotation = Math.PI / 6 },
                new Xline { BasePoint = centre, UnitDir = new Vector3d(1, 0.5, 0).GetNormal() },
            };
            var ids = new ObjectId[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                Append(tr, modelId, parts[i]);
                ids[i] = parts[i].ObjectId;
            }
            return ids;
        }

        // 3b) Box-fit: wide / tall / negative-coordinate selections framed; originals untouched; refusals add nothing.
        private static void CheckBoxFit(Ctx c)
        {
            WithSideDb(delegate(Database db)
            {
                ObjectId modelId = Read(db, tr => ModelSpaceId(tr, db));
                var boxes = new List<ObjectId[]>();
                double[][] boxRects = { new double[] { 0, 0, 300, 100 }, new double[] { 2000, 0, 150, 260 }, new double[] { -30000, -20000, 3000, 1000 } };
                ObjectId[] pointIds = null, hugeIds = null, xlineIds = null;
                ObjectId erasedId = ObjectId.Null;
                Read(db, delegate(Transaction tr)
                {
                    ObjectId blockId = CreateBlock(tr, db, "GBT_SELFTEST_BOXFIT");
                    Append(tr, blockId, new Line(new Point3d(-5, -5, 0), new Point3d(5, 5, 0)));
                    foreach (double[] r in boxRects) boxes.Add(MakeBox(tr, modelId, blockId, r[0], r[1], r[2], r[3]));
                    var p1 = new DBPoint(new Point3d(5000, 5000, 0));
                    var p2 = new DBPoint(new Point3d(5000, 5000, 0));
                    Append(tr, modelId, p1);
                    Append(tr, modelId, p2);
                    pointIds = new[] { p1.ObjectId, p2.ObjectId };
                    var huge = new Line(new Point3d(0, 100000, 0), new Point3d(10000000, 100000, 0));
                    Append(tr, modelId, huge);
                    hugeIds = new[] { huge.ObjectId };
                    var doomed = new Line(new Point3d(0, 200000, 0), new Point3d(10, 200010, 0));
                    Append(tr, modelId, doomed);
                    erasedId = doomed.ObjectId;
                    var xl = new Xline { BasePoint = new Point3d(0, 300000, 0), UnitDir = Vector3d.XAxis };
                    Append(tr, modelId, xl);
                    xlineIds = new[] { xl.ObjectId };
                    return 0;
                });
                Read(db, delegate(Transaction tr) { tr.GetObject(erasedId, OpenMode.ForWrite).Erase(); return 0; });

                var originals = new List<ObjectId>();
                foreach (ObjectId[] ids in boxes) originals.AddRange(ids);
                string signaturesBefore = Read(db, tr => Signatures(tr, originals));

                string[] names = { "wide", "tall", "negative" };
                double[] expectedScale = { 1, 1, 10 };
                GbtFrameRegion[] expectedRegion = { GbtFrameRegion.AboveTitle, GbtFrameRegion.LeftOfTitle, GbtFrameRegion.AboveTitle };
                for (int i = 0; i < boxes.Count; i++)
                {
                    string label = "box-fit " + names[i];
                    int countBefore = Read(db, tr => CountIds(tr, modelId));
                    BoxFitOutcome o = RunBoxFitPipeline(db, modelId, boxes[i], BoxFitRequest());
                    int added = Read(db, tr => CountIds(tr, modelId)) - countBefore;
                    if (!c.Check(o.Info != null, label + " pipeline", "stage=" + o.Stage + " " + o.Error)) continue;

                    GbtSelectionBounds b = o.Bounds;
                    double[] e = boxRects[i];
                    c.Check(Near(b.MinX, e[0]) && Near(b.MinY, e[1]) && Near(b.Width, e[2]) && Near(b.Height, e[3]) &&
                        b.EntityCount == 3 && b.ExcludedInfiniteCount == 1, label + " bounds (Line, Circle, rotated block; Xline excluded)",
                        "min=" + F(b.MinX) + "," + F(b.MinY) + " size=" + F(b.Width) + "x" + F(b.Height) +
                        " entities=" + b.EntityCount + " excluded=" + b.ExcludedInfiniteCount);

                    GbtSettings s = o.Fit.Settings;
                    double g = s.Scale;
                    c.Check(s.Paper == "A3" && s.Landscape && Near(g, expectedScale[i]) && o.Fit.Region == expectedRegion[i],
                        label + " recommends A3 landscape 1:" + F(expectedScale[i]) + " " + expectedRegion[i],
                        "paper=" + s.Paper + " landscape=" + s.Landscape + " scale=" + F(g) + " region=" + o.Fit.Region);

                    GbtPaperRect r = o.Fit.ContentRect;
                    double rx1 = o.OriginX + r.X * g, ry1 = o.OriginY + r.Y * g, rx2 = o.OriginX + r.Right * g, ry2 = o.OriginY + r.Top * g;
                    bool inside = b.MinX >= rx1 - Tol && b.MinY >= ry1 - Tol && b.MaxX <= rx2 + Tol && b.MaxY <= ry2 + Tol;
                    bool centred = Near((rx1 + rx2) / 2, b.CenterX) && Near((ry1 + ry2) / 2, b.CenterY);
                    c.Check(inside && centred, label + " content centred inside " + o.Fit.Region,
                        "origin=" + F(o.OriginX) + "," + F(o.OriginY) + " region=(" + F(rx1) + "," + F(ry1) + ")-(" + F(rx2) + "," + F(ry2) + ")");
                    c.Check(added == 9 && o.Info.FrameEntityCount == 8, label + " adds 4 outer + 4 inner lines + 1 title block",
                        "added=" + added + " frameEntities=" + o.Info.FrameEntityCount);

                    Inspect(db, delegate(Transaction tr)
                    {
                        BlockReference tb;
                        string geo = FrameGeometryError(tr, modelId, s, new Point3d(o.OriginX, o.OriginY, 0), g, out tb);
                        c.Check(geo == null, label + " frame geometry at 1:" + F(g), geo);
                        string f05 = tb == null ? null : Attr(Attributes(tr, tb), "F05");
                        c.Check(f05 == "1:" + F(g), label + " 比例 attribute", "F05=" + f05);
                        CheckIdentity(c, tr, db, o.Info.AnchorId, label + " XData", "A3", true, g, false, true,
                            true, o.Info.TitleBlockId, false, ObjectId.Null);
                    });
                }

                string signaturesAfter = Read(db, tr => Signatures(tr, originals));
                c.Check(signaturesAfter == signaturesBefore, "box-fit originals unchanged (id, handle, extents)",
                    signaturesAfter == signaturesBefore ? originals.Count + " entities" : "before=" + signaturesBefore + " after=" + signaturesAfter);

                var refusals = new List<KeyValuePair<string, ObjectId[]>>
                {
                    new KeyValuePair<string, ObjectId[]>("empty selection", new ObjectId[0]),
                    new KeyValuePair<string, ObjectId[]>("points only", pointIds),
                    new KeyValuePair<string, ObjectId[]>("huge extents", hugeIds),
                    new KeyValuePair<string, ObjectId[]>("erased entity", new[] { erasedId }),
                    new KeyValuePair<string, ObjectId[]>("xline only", xlineIds),
                };
                foreach (KeyValuePair<string, ObjectId[]> k in refusals)
                {
                    bool huge = k.Key == "huge extents";
                    int countBefore = Read(db, tr => CountIds(tr, modelId));
                    BoxFitOutcome o = RunBoxFitPipeline(db, modelId, k.Value, BoxFitRequest());
                    int countAfter = Read(db, tr => CountIds(tr, modelId));
                    bool refused = o.Info == null && !string.IsNullOrEmpty(o.Error) && o.Stage == (huge ? "recommend" : "bounds") &&
                        (!huge || o.Error == GbtFrameRecommendation.NoFitMessage);
                    c.Check(refused && countAfter == countBefore, "box-fit refuses " + k.Key + " (0 entities added)",
                        "stage=" + o.Stage + " added=" + (countAfter - countBefore) + " error=" + o.Error);
                }
            });
        }

        // 3c) GBTOOLS XData: one RegApp, fresh-transaction TryRead, and strict negatives.
        private static void CheckFrameXData(Ctx c)
        {
            WithSideDb(delegate(Database db)
            {
                ObjectId modelId = Read(db, tr => ModelSpaceId(tr, db));
                PaperLayoutInfo paper = Read(db, tr => FirstPaperLayout(tr, db));
                GbtSettings sa = MakeSettings("机械", "A3", 1, false);
                GbtSettings sb = MakeSettings("机械", "A3", 2, false);
                sb.ShowTitleBlock = false;
                GbtSettings sc = MakeSettings("机械", "A3", 1, false);
                GbtTitleBlockModel.ApplyPaperChange(sc, "A3×4");
                GbtSettings sd = MakeSettings("机械", "A3", 1, false);
                GbtFrameInfo fa = null, fb = null, fc = null, fd = null;
                Read(db, delegate(Transaction tr)
                {
                    fa = GbtDrawing.CreateFrame(tr, db, sa, new Point3d(0, 0, 0));
                    fb = GbtDrawing.CreateFrame(tr, db, sb, new Point3d(2000, 0, 0));
                    fc = GbtDrawing.CreateFrame(tr, db, sc, new Point3d(0, 2000, 0));
                    fd = GbtDrawing.CreateFrame(tr, db, sd, new Point3d(4000, 0, 0));
                    return 0;
                });

                Inspect(db, delegate(Transaction tr)
                {
                    int regApps = 0;
                    foreach (ObjectId id in (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead))
                        if (string.Equals(((RegAppTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name, GbtFrameRecognition.RegAppName,
                            StringComparison.OrdinalIgnoreCase)) regApps++;
                    c.Check(regApps == 1, "one GBTOOLS RegApp shared by all frames", "count=" + regApps);
                });

                Inspect(db, delegate(Transaction tr)
                {
                    GbtFrameIdentity ia = CheckIdentity(c, tr, db, fa.AnchorId, "XData A3 1:1 read in fresh transaction", "A3", true, 1,
                        false, true, true, fa.TitleBlockId, false, ObjectId.Null);
                    BlockReference tb = ia == null || ia.TitleBlockId.IsNull ? null : tr.GetObject(ia.TitleBlockId, OpenMode.ForRead) as BlockReference;
                    string f05 = tb == null ? null : Attr(Attributes(tr, tb), "F05");
                    c.Check(tb != null && tb.Name == fa.TitleBlockName && f05 == "1:1", "XData title block resolves to BlockReference (比例 1:1)",
                        "block=" + (tb == null ? null : tb.Name) + " F05=" + f05);

                    GbtFrameIdentity ib = CheckIdentity(c, tr, db, fb.AnchorId, "XData A3 1:2 without title block", "A3", true, 2,
                        false, true, false, ObjectId.Null, false, ObjectId.Null);
                    c.Check(ib != null && ib.TitleBlockId.IsNull && !ib.HasTitleBlock && fb.TitleBlockId.IsNull,
                        "no title block → TitleBlockId null", null);

                    CheckIdentity(c, tr, db, fc.AnchorId, "XData A3×4 (Unicode paper name)", "A3×4", true, 1,
                        false, true, true, fc.TitleBlockId, false, ObjectId.Null);
                });

                ObjectId legacyId = ObjectId.Null, foreignId = ObjectId.Null;
                Read(db, delegate(Transaction tr)
                {
                    var legacy = new Line(new Point3d(0, -1000, 0), new Point3d(420, -1000, 0)) { Layer = GbtDrawing.LayerAux };
                    Append(tr, modelId, legacy);
                    legacyId = legacy.ObjectId;
                    tr.GetObject(fd.TitleBlockId, OpenMode.ForWrite).Erase();
                    if (paper != null)
                    {
                        // A paper-space anchor whose XData points at a model-space title block.
                        var foreign = new Line(new Point3d(0, 0, 0), new Point3d(420, 0, 0)) { Layer = GbtDrawing.LayerAux };
                        Append(tr, paper.BlockId, foreign);
                        foreignId = foreign.ObjectId;
                        GbtFrameRecognition.Write(tr, db, foreign, new GbtFrameIdentity
                        {
                            Paper = "A3", Landscape = true, Scale = 1, TitleBlockId = fa.TitleBlockId, IsPaperSpace = true,
                            ViewportId = ObjectId.Null, HasOuterBorder = true, HasTitleBlock = true, HasViewport = false,
                        });
                    }
                    return 0;
                });

                Inspect(db, delegate(Transaction tr)
                {
                    GbtFrameIdentity ignored;
                    string reason;
                    bool legacyRead = GbtFrameRecognition.TryRead(tr, db, legacyId, out ignored, out reason);
                    c.Check(!legacyRead, "legacy Line without XData not recognized", reason);
                    bool erasedRead = GbtFrameRecognition.TryRead(tr, db, fd.AnchorId, out ignored, out reason);
                    c.Check(!erasedRead, "erased title block → frame not recognized", reason);
                    if (paper == null)
                    {
                        c.Check(false, "title block handle from another space → not recognized", "no paper layout in side database");
                        return;
                    }
                    bool foreignRead = GbtFrameRecognition.TryRead(tr, db, foreignId, out ignored, out reason);
                    c.Check(!foreignRead, "title block handle from another space → not recognized", reason);
                });

                CheckAnchorBoundTitleBlock(c, db, fc);
            });
        }

        // V14-S3-R1-01: a same-space title block handle must belong to THIS frame (paper key, scale, attributes, position).
        private static void CheckAnchorBoundTitleBlock(Ctx c, Database db, GbtFrameInfo a3x4)
        {
            GbtSettings se = MakeSettings("机械", "A3", 1, false);
            GbtSettings sf = MakeSettings("机械", "A3", 1, false);
            GbtSettings sg = MakeSettings("机械", "A3", 1, false);
            sg.TitleBlockLayout = GbtTitleBlockModel.LayoutGb4;
            sg.Normalize();
            GbtSettings sh = MakeSettings("化工", "A3", 1, false);
            string conflictBase = GbtDrawing.GetTitleBlockName(sh);
            // Incompatible same-named _v3 block committed first, so the frame below backs off to "_v3_1".
            Read(db, delegate(Transaction tr)
            {
                if (!Id(tr, db.BlockTableId, conflictBase).IsNull) return 0;
                Append(tr, CreateBlock(tr, db, conflictBase),
                    new AttributeDefinition(Point3d.Origin, "", "LEGACY_BAD", "旧版", ObjectId.Null) { Height = 2.5 });
                return 1;
            });
            GbtFrameInfo fe = null, ff = null, fg = null, fh = null;
            Read(db, delegate(Transaction tr)
            {
                fe = GbtDrawing.CreateFrame(tr, db, se, new Point3d(6000, 0, 0));
                ff = GbtDrawing.CreateFrame(tr, db, sf, new Point3d(8000, 0, 0));
                fg = GbtDrawing.CreateFrame(tr, db, sg, new Point3d(10000, 0, 0));
                fh = GbtDrawing.CreateFrame(tr, db, sh, new Point3d(12000, 0, 0));
                return 0;
            });

            // Positive controls: untouched frames (GEN 12 / GB4 10 attributes / conflict-backoff name) are recognized.
            Inspect(db, delegate(Transaction tr)
            {
                CheckIdentity(c, tr, db, fe.AnchorId, "R1-01 positive: A3 frame at X=6000 recognized before swap", "A3", true, 1,
                    false, true, true, fe.TitleBlockId, false, ObjectId.Null);
                CheckIdentity(c, tr, db, ff.AnchorId, "R1-01 positive: A3 frame at X=8000 recognized before swap", "A3", true, 1,
                    false, true, true, ff.TitleBlockId, false, ObjectId.Null);
                CheckIdentity(c, tr, db, fg.AnchorId, "R1-01 positive: GB4 title block (10 attributes) recognized", "A3", true, 1,
                    false, true, true, fg.TitleBlockId, false, ObjectId.Null);
                c.Check(fh.TitleBlockName == conflictBase + "_1" && fh.TitleBlockName.EndsWith("_v3_1", StringComparison.Ordinal),
                    "R1-01 conflict-backoff title block is _v3_1", "block=" + fh.TitleBlockName);
                CheckIdentity(c, tr, db, fh.AnchorId, "R1-01 positive: conflict-backoff _v3_1 title block recognized", "A3", true, 1,
                    false, true, true, fh.TitleBlockId, false, ObjectId.Null);
            });

            // Same-space swaps: identity otherwise valid, only the title block handle points at another frame.
            Read(db, delegate(Transaction tr)
            {
                GbtFrameRecognition.Write(tr, db, (Entity)tr.GetObject(fe.AnchorId, OpenMode.ForWrite), new GbtFrameIdentity
                {
                    Paper = "A3", Landscape = true, Scale = 1, TitleBlockId = a3x4.TitleBlockId, IsPaperSpace = false,
                    ViewportId = ObjectId.Null, HasOuterBorder = true, HasTitleBlock = true, HasViewport = false,
                });
                GbtFrameRecognition.Write(tr, db, (Entity)tr.GetObject(ff.AnchorId, OpenMode.ForWrite), new GbtFrameIdentity
                {
                    Paper = "A3", Landscape = true, Scale = 1, TitleBlockId = fe.TitleBlockId, IsPaperSpace = false,
                    ViewportId = ObjectId.Null, HasOuterBorder = true, HasTitleBlock = true, HasViewport = false,
                });
                return 0;
            });
            Inspect(db, delegate(Transaction tr)
            {
                GbtFrameIdentity ignored;
                string reason;
                bool otherPaper = GbtFrameRecognition.TryRead(tr, db, fe.AnchorId, out ignored, out reason);
                c.Check(!otherPaper && reason != null, "R1-01 negative: A3 anchor → A3×4 title block (same space) not recognized", reason);
                bool neighbour = GbtFrameRecognition.TryRead(tr, db, ff.AnchorId, out ignored, out reason);
                c.Check(!neighbour && reason != null, "R1-01 negative: A3 anchor → adjacent A3 title block at X=6000 not recognized", reason);
            });
        }

        // 3d) Paper space: 1:1 frame, optional native viewport at 1/N; existing viewports, layouts and units untouched.
        private static void CheckPaperSpace(Ctx c, Document doc)
        {
            c.Check(GbtFrameSpace.ClassifySpace(false, 2) == GbtFrameSpaceMode.FloatingModel &&
                GbtFrameSpace.ClassifySpace(false, 1) == GbtFrameSpaceMode.Paper &&
                GbtFrameSpace.ClassifySpace(true, 1) == GbtFrameSpaceMode.Model &&
                GbtFrameSpace.ClassifySpace(true, 2) == GbtFrameSpaceMode.Model,
                "ClassifySpace (TILEMODE first; floating model space refused)",
                "ClassifySpace(false,2)=" + GbtFrameSpace.ClassifySpace(false, 2));

            WithSideDb(delegate(Database db)
            {
                ObjectId modelId = Read(db, tr => ModelSpaceId(tr, db));
                PaperLayoutInfo paper = Read(db, tr => FirstPaperLayout(tr, db));
                if (!c.Check(paper != null, "first paper layout found via layout dictionary",
                    paper == null ? "none" : paper.Name + " units=" + paper.Units + " layouts=" + paper.LayoutCount)) return;
                ObjectId psId = paper.BlockId;
                UnitsValue insunits = db.Insunits;

                // Sentinel: a pre-existing viewport that must survive unchanged.
                Read(db, delegate(Transaction tr)
                {
                    var sentinel = new Viewport();
                    Append(tr, psId, sentinel);
                    sentinel.CenterPoint = new Point3d(-500, -500, 0);
                    sentinel.Width = 60;
                    sentinel.Height = 40;
                    sentinel.ViewTarget = new Point3d(7, 8, 0);
                    sentinel.CustomScale = 0.5;
                    return 0;
                });
                Dictionary<string, string> existingViewports = Read(db, tr => ViewportSignatures(tr, psId));

                GbtSettings s50 = MakeSettings("机械", "A3", 50, false);
                GbtFrameLayout layout;
                string error;
                if (!c.Check(GbtValidation.TryValidateFrameLayout(s50, out layout, out error), "A3 1:50 layout valid", error)) return;

                GbtPaperRect rect;
                string rectError;
                bool okDefault = GbtFrameSpace.TrySelectViewportRect(s50, layout, 0, 0, false, out rect, out rectError);
                c.Check(okDefault && RectIs(rect, 27, 63, 386, 227), "viewport rect without bounds = AboveTitle (27,63,386,227)",
                    RectText(rect) + " " + rectError);
                GbtPaperRect aboveTitle = rect;
                bool okWide = GbtFrameSpace.TrySelectViewportRect(s50, layout, 10000, 5000, true, out rect, out rectError);
                c.Check(okWide && RectIs(rect, 27, 63, 386, 227), "viewport rect for 10000x5000 @1:50 = AboveTitle",
                    RectText(rect) + " " + rectError);
                bool okTall = GbtFrameSpace.TrySelectViewportRect(s50, layout, 7500, 13000, true, out rect, out rectError);
                c.Check(okTall && RectIs(rect, 27, 7, 206, 283), "viewport rect for 7500x13000 @1:50 = LeftOfTitle (27,7,206,283)",
                    RectText(rect) + " " + rectError);
                bool okHuge = GbtFrameSpace.TrySelectViewportRect(s50, layout, 30000, 20000, true, out rect, out rectError);
                c.Check(!okHuge && rectError == GbtFrameSpace.ViewportNoFitMessage, "viewport rect refuses 30000x20000 @1:50",
                    "ok=" + okHuge + " " + rectError);

                // Paper frame without viewport, and the same settings in model space.
                int vpCount0 = Read(db, tr => ViewportIds(tr, psId).Count);
                GbtFrameInfo p0 = Read(db, tr => GbtDrawing.CreateFrame(tr, db, s50, Point3d.Origin,
                    GbtFramePlacement.ForPaperSpace(psId, false, Point3d.Origin, null)));
                int vpCount1 = Read(db, tr => ViewportIds(tr, psId).Count);
                c.Check(vpCount1 == vpCount0 && p0.ViewportId.IsNull && Near(s50.Scale, 50),
                    "paper frame without viewport adds no viewport; settings scale stays 50",
                    "viewports " + vpCount0 + "->" + vpCount1 + " scale=" + F(s50.Scale));
                GbtFrameInfo m50 = Read(db, tr => GbtDrawing.CreateFrame(tr, db, s50, Point3d.Origin,
                    GbtFramePlacement.ForModelSpace(modelId, s50.Scale)));
                Inspect(db, delegate(Transaction tr)
                {
                    BlockReference tb;
                    string geo = FrameGeometryError(tr, psId, s50, Point3d.Origin, 1, out tb);
                    List<AttributeReference> a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                    c.Check(geo == null && Near(p0.Width, 420) && Near(p0.Height, 297) && Attr(a, "F05") == "1:50" && Attr(a, "F06") == "A3",
                        "paper A3 1:50: outer 420x297, title block scale 1, 比例 1:50",
                        (geo ?? "geometry ok") + " size=" + F(p0.Width) + "x" + F(p0.Height) + " F05=" + Attr(a, "F05"));
                    CheckIdentity(c, tr, db, p0.AnchorId, "paper frame XData (paper space, scale 50, no viewport)", "A3", true, 50,
                        true, true, true, p0.TitleBlockId, false, ObjectId.Null);

                    geo = FrameGeometryError(tr, modelId, s50, Point3d.Origin, 50, out tb);
                    a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                    c.Check(geo == null && Near(m50.Width, 21000) && Near(m50.Height, 14850) && Attr(a, "F05") == "1:50",
                        "model A3 1:50: outer 21000x14850, title block scale 50",
                        (geo ?? "geometry ok") + " size=" + F(m50.Width) + "x" + F(m50.Height) + " F05=" + Attr(a, "F05"));
                    CheckIdentity(c, tr, db, m50.AnchorId, "model frame XData (model space, scale 50)", "A3", true, 50,
                        false, true, true, m50.TitleBlockId, false, ObjectId.Null);
                });

                // Paper frames with one native viewport each.
                GbtSettings s25 = MakeSettings("机械", "A3", 2.5, false);
                var viewportCases = new[]
                {
                    new { Label = "1:50", S = s50, Origin = new Point3d(1000, 0, 0), Center = new Point3d(10000, 5000, 0), Rect = aboveTitle },
                    new { Label = "1:2.5", S = s25, Origin = new Point3d(2000, 0, 0), Center = new Point3d(-5000, -3000, 0),
                        Rect = new GbtPaperRect(40, 70, 200, 100) },
                };
                var viewportFrames = new List<GbtFrameInfo>();
                foreach (var v in viewportCases)
                {
                    string label = "paper viewport " + v.Label;
                    if (!c.Check(v.Rect != null, label + " rect available", null)) continue;
                    int countBefore = Read(db, tr => ViewportIds(tr, psId).Count);
                    GbtFrameInfo info = Read(db, tr => GbtDrawing.CreateFrame(tr, db, v.S, v.Origin,
                        GbtFramePlacement.ForPaperSpace(psId, true, v.Center, v.Rect)));
                    viewportFrames.Add(info);
                    int countAfter = Read(db, tr => ViewportIds(tr, psId).Count);
                    c.Check(countAfter == countBefore + 1 && !info.ViewportId.IsNull, label + " adds exactly 1 viewport",
                        countBefore + " -> " + countAfter);
                    Inspect(db, delegate(Transaction tr)
                    {
                        CheckViewport(c, tr, info.ViewportId, label + " readback (centre, size, 1/N, ViewHeight, target)",
                            v.Origin.X + v.Rect.CenterX, v.Origin.Y + v.Rect.CenterY, v.Rect, v.S.Scale, v.Center.X, v.Center.Y);
                        CheckIdentity(c, tr, db, info.AnchorId, label + " XData", "A3", true, v.S.Scale,
                            true, true, true, info.TitleBlockId, true, info.ViewportId);
                        Viewport vp = info.ViewportId.IsNull ? null : tr.GetObject(info.ViewportId, OpenMode.ForRead) as Viewport;
                        string insideDetail;
                        c.Check(InsideDrawable(vp, v.Origin, v.S, out insideDetail), label + " inside drawable rect", insideDetail);
                    });
                }

                // V14-S3-R1-01: same-layout viewport swap. Frame 1 (1:50 at X=1000) is rewritten to reference frame 2's
                // viewport (1:2.5 at X=2000); everything else in its identity stays valid.
                if (c.Check(viewportFrames.Count == 2 && !viewportFrames[0].ViewportId.IsNull && !viewportFrames[1].ViewportId.IsNull,
                    "R1-01 viewport swap setup (two paper frames with viewports)", "frames=" + viewportFrames.Count))
                {
                    GbtFrameInfo first = viewportFrames[0], second = viewportFrames[1];
                    Read(db, delegate(Transaction tr)
                    {
                        GbtFrameRecognition.Write(tr, db, (Entity)tr.GetObject(first.AnchorId, OpenMode.ForWrite), new GbtFrameIdentity
                        {
                            Paper = "A3", Landscape = true, Scale = 50, TitleBlockId = first.TitleBlockId, IsPaperSpace = true,
                            ViewportId = second.ViewportId, HasOuterBorder = true, HasTitleBlock = true, HasViewport = true,
                        });
                        return 0;
                    });
                    Inspect(db, delegate(Transaction tr)
                    {
                        GbtFrameIdentity ignored;
                        string reason;
                        bool swapped = GbtFrameRecognition.TryRead(tr, db, first.AnchorId, out ignored, out reason);
                        c.Check(!swapped && reason != null, "R1-01 negative: 1:50 anchor → other frame's 1:2.5 viewport not recognized", reason);
                        CheckIdentity(c, tr, db, second.AnchorId, "R1-01 positive: 1:2.5 frame still recognized after swap", "A3", true, 2.5,
                            true, true, true, second.TitleBlockId, true, second.ViewportId);
                    });
                }

                Dictionary<string, string> viewportsAfter = Read(db, tr => ViewportSignatures(tr, psId));
                string changed = ChangedSignatures(existingViewports, viewportsAfter);
                c.Check(existingViewports.Count >= 1 && changed.Length == 0 && viewportsAfter.Count == existingViewports.Count + 2,
                    "pre-existing viewports untouched", "existing=" + existingViewports.Count + " after=" + viewportsAfter.Count + " " + changed);
                PaperLayoutInfo paperAfter = Read(db, tr => FirstPaperLayout(tr, db));
                c.Check(paperAfter != null && paperAfter.LayoutId == paper.LayoutId && paperAfter.Units == paper.Units &&
                    paperAfter.LayoutCount == paper.LayoutCount && db.Insunits == insunits,
                    "layouts, PlotPaperUnits and INSUNITS unchanged",
                    paperAfter == null ? "layout missing" : "units=" + paperAfter.Units + " layouts=" + paperAfter.LayoutCount + " insunits=" + db.Insunits);
            });

            CheckActiveSpaceEntrypoints(c, doc);
        }

        private static HashSet<ObjectId> IdSet(Transaction tr, ObjectId blockId)
        {
            var set = new HashSet<ObjectId>();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead)) set.Add(id);
            return set;
        }

        private static List<ObjectId> NewIds(Transaction tr, ObjectId blockId, HashSet<ObjectId> before)
        {
            var added = new List<ObjectId>();
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead))
                if (!before.Contains(id)) added.Add(id);
            return added;
        }

        /// <summary>The Line carrying GBTOOLS XData among <paramref name="ids"/>, or ObjectId.Null.</summary>
        private static ObjectId FindAnchor(Transaction tr, List<ObjectId> ids)
        {
            foreach (ObjectId id in ids)
            {
                Line l = tr.GetObject(id, OpenMode.ForRead) as Line;
                if (l == null) continue;
                using (ResultBuffer rb = l.GetXDataForApplication(GbtFrameRecognition.RegAppName))
                    if (rb != null) return id;
            }
            return ObjectId.Null;
        }

        private static int ViewportCount(Transaction tr, List<ObjectId> ids)
        {
            int n = 0;
            foreach (ObjectId id in ids) if (tr.GetObject(id, OpenMode.ForRead) is Viewport) n++;
            return n;
        }

        /// <summary>Erases test entities (never pre-existing ones) so later sections see the drawing as before.</summary>
        private static void EraseTestEntities(Ctx c, Database db, List<ObjectId> ids, string label)
        {
            if (ids == null || ids.Count == 0) return;
            try
            {
                Inspect(db, delegate(Transaction tr)
                {
                    foreach (ObjectId id in ids)
                        if (!id.IsNull && !id.IsErased) tr.GetObject(id, OpenMode.ForWrite).Erase();
                });
            }
            catch (Exception ex)
            {
                c.Check(false, label + " cleanup", ex.GetType().Name + ": " + ex.Message);
            }
        }

        // V14-S3-R1-02: the REAL public entry points (4-arg GbtActions.Execute, 4-arg GbtDrawing.CreateFrame) resolve
        // the active space before any write. Runs on the blank self-test document; every entity it adds is erased,
        // and the previous layout / PSPACE state is restored in finally.
        private static void CheckActiveSpaceEntrypoints(Ctx c, Document doc)
        {
            Database db = doc.Database;
            ObjectId modelId = Read(db, tr => ModelSpaceId(tr, db));
            GbtSettings s50 = MakeSettings("机械", "A3", 50, false);

            // Model tab: Execute → model frame × 50.
            if (c.Check(db.TileMode, "R1-02 self-test document starts on the Model tab", "TILEMODE=" + (db.TileMode ? 1 : 0)))
            {
                HashSet<ObjectId> model0 = Read(db, tr => IdSet(tr, modelId));
                var pm = new Point3d(-100000, -100000, 0);
                List<ObjectId> added = null;
                try
                {
                    string msg = GbtActions.Execute(doc, GbtAction.InsertFrame, s50, pm);
                    Inspect(db, delegate(Transaction tr)
                    {
                        added = NewIds(tr, modelId, model0);
                        BlockReference tb;
                        string geo = FrameGeometryError(tr, modelId, s50, pm, 50, out tb);
                        List<AttributeReference> a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                        c.Check(geo == null && Attr(a, "F05") == "1:50",
                            "R1-02 Execute on Model tab: outer 21000x14850, title block scale 50, 比例 1:50",
                            (geo ?? "geometry ok") + " F05=" + Attr(a, "F05") + " msg=" + msg);
                        CheckIdentity(c, tr, db, FindAnchor(tr, added), "R1-02 Execute on Model tab: XData IsPaperSpace=false, scale 50",
                            "A3", true, 50, false, true, true, tb == null ? ObjectId.Null : tb.ObjectId, false, ObjectId.Null);
                    });
                }
                finally
                {
                    if (added == null) added = Read(db, tr => NewIds(tr, modelId, model0));
                    EraseTestEntities(c, db, added, "R1-02 model frame");
                }
            }

            PaperLayoutInfo paper = Read(db, tr => FirstPaperLayout(tr, db));
            if (!c.Check(paper != null, "R1-02 document paper layout found", null)) return;

            LayoutManager lm = LayoutManager.Current;
            string prevLayout = lm.CurrentLayout;
            var paperAdded = new List<ObjectId>();
            ObjectId tempVp = ObjectId.Null;
            bool floating = false;
            try
            {
                lm.CurrentLayout = paper.Name;
                if (GbtFrameSpace.GetActiveMode(db) == GbtFrameSpaceMode.FloatingModel) doc.Editor.SwitchToPaperSpace();
                GbtFrameSpaceMode mode = GbtFrameSpace.GetActiveMode(db);
                if (!c.Check(!db.TileMode && mode == GbtFrameSpaceMode.Paper && db.CurrentSpaceId == paper.BlockId,
                    "R1-02 switched to paper layout " + paper.Name + " (PSPACE)",
                    "TILEMODE=" + (db.TileMode ? 1 : 0) + " mode=" + mode + " units=" + paper.Units)) return;

                ObjectId psId = paper.BlockId;
                PlotPaperUnit activeUnits = Read(db, tr => ((Layout)tr.GetObject(paper.LayoutId, OpenMode.ForRead)).PlotPaperUnits);
                HashSet<ObjectId> paper0 = Read(db, tr => IdSet(tr, psId));
                int modelCount0 = Read(db, tr => CountIds(tr, modelId));

                if (activeUnits == PlotPaperUnit.Inches)
                {
                    // Inch layouts are refused by the same pre-write resolution (page setup never changed).
                    string refusal = null;
                    try { GbtActions.Execute(doc, GbtAction.InsertFrame, s50, new Point3d(3000, 3000, 0)); }
                    catch (InvalidOperationException ex) { refusal = ex.Message; }
                    List<ObjectId> leaked = Read(db, tr => NewIds(tr, psId, paper0));
                    paperAdded.AddRange(leaked);
                    c.Check(refusal == GbtFrameSpace.InchLayoutMessage && leaked.Count == 0,
                        "R1-02 Execute on inch layout refused with nothing written", "units=" + activeUnits + " added=" + leaked.Count + " " + refusal);
                }
                else
                {
                    // Execute in PSPACE → 1:1 paper frame, no viewport.
                    var pp = new Point3d(3000, 3000, 0);
                    string msg = GbtActions.Execute(doc, GbtAction.InsertFrame, s50, pp);
                    Inspect(db, delegate(Transaction tr)
                    {
                        List<ObjectId> added = NewIds(tr, psId, paper0);
                        paperAdded.AddRange(added);
                        BlockReference tb;
                        string geo = FrameGeometryError(tr, psId, s50, pp, 1, out tb);
                        List<AttributeReference> a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                        int modelCount1 = CountIds(tr, modelId);
                        c.Check(geo == null && Attr(a, "F05") == "1:50" && ViewportCount(tr, added) == 0 && modelCount1 == modelCount0,
                            "R1-02 Execute on paper layout: outer 420x297, title block scale 1, 比例 1:50, no viewport, model untouched",
                            (geo ?? "geometry ok") + " F05=" + Attr(a, "F05") + " viewports=" + ViewportCount(tr, added) +
                            " model " + modelCount0 + "->" + modelCount1 + " msg=" + msg);
                        CheckIdentity(c, tr, db, FindAnchor(tr, added), "R1-02 Execute on paper layout: XData IsPaperSpace=true, scale 50",
                            "A3", true, 50, true, true, true, tb == null ? ObjectId.Null : tb.ObjectId, false, ObjectId.Null);
                    });

                    // Public 4-arg CreateFrame directly in PSPACE → same 1:1 paper frame.
                    var pq = new Point3d(4000, 3000, 0);
                    HashSet<ObjectId> paper1 = Read(db, tr => IdSet(tr, psId));
                    GbtFrameInfo q = Read(db, tr => GbtDrawing.CreateFrame(tr, db, s50, pq));
                    Inspect(db, delegate(Transaction tr)
                    {
                        List<ObjectId> added = NewIds(tr, psId, paper1);
                        paperAdded.AddRange(added);
                        BlockReference tb;
                        string geo = FrameGeometryError(tr, psId, s50, pq, 1, out tb);
                        c.Check(geo == null && Near(q.Width, 420) && Near(q.Height, 297) && q.ViewportId.IsNull && CountIds(tr, modelId) == modelCount0,
                            "R1-02 4-arg CreateFrame on paper layout: 420x297, title block scale 1, no viewport",
                            (geo ?? "geometry ok") + " size=" + F(q.Width) + "x" + F(q.Height));
                        CheckIdentity(c, tr, db, q.AnchorId, "R1-02 4-arg CreateFrame on paper layout: XData IsPaperSpace=true",
                            "A3", true, 50, true, true, true, q.TitleBlockId, false, ObjectId.Null);
                    });
                }

                // FloatingModel: a temporary On viewport lets MSPACE be entered even when the layout has none.
                tempVp = Read(db, delegate(Transaction tr)
                {
                    var vp = new Viewport();
                    Append(tr, psId, vp);
                    vp.CenterPoint = new Point3d(6000, 3000, 0);
                    vp.Width = 100;
                    vp.Height = 80;
                    vp.On = true;
                    return vp.ObjectId;
                });
                string enterError = null;
                try
                {
                    doc.Editor.SwitchToModelSpace();
                    floating = GbtFrameSpace.GetActiveMode(db) == GbtFrameSpaceMode.FloatingModel;
                }
                catch (Exception ex) { enterError = ex.GetType().Name + ": " + ex.Message; }
                if (!floating)
                {
                    c.Lines.Add("NOTE R1-02 floating-model refusal not exercised: could not enter model space through a viewport" +
                        (enterError == null ? "" : " (" + enterError + ")"));
                    return;
                }

                GbtSettings s37 = MakeSettings("机械", "A3", 37, false);
                string styleName = GbtDrawing.GetDimStyleName(s37);
                int model0Count = Read(db, tr => CountIds(tr, modelId));
                int paper0Count = Read(db, tr => CountIds(tr, psId));
                int styles0 = Read(db, tr => CountDimStyles(tr, db));
                bool styleBefore = Read(db, tr => !Id(tr, db.DimStyleTableId, styleName).IsNull);
                foreach (GbtAction action in new[] { GbtAction.InsertFrame, GbtAction.ApplyAll })
                {
                    string refusal = null;
                    try { GbtActions.Execute(doc, action, s37, new Point3d(-200000, -200000, 0)); }
                    catch (InvalidOperationException ex) { refusal = ex.Message; }
                    int m = Read(db, tr => CountIds(tr, modelId));
                    int p = Read(db, tr => CountIds(tr, psId));
                    int st = Read(db, tr => CountDimStyles(tr, db));
                    bool styleAfter = Read(db, tr => !Id(tr, db.DimStyleTableId, styleName).IsNull);
                    c.Check(refusal == GbtFrameSpace.FloatingModelMessage && m == model0Count && p == paper0Count && st == styles0 &&
                        styleAfter == styleBefore,
                        "R1-02 Execute " + action + " in floating model space refused, 0 entities / 0 dim styles written",
                        "model " + model0Count + "->" + m + " paper " + paper0Count + "->" + p + " styles " + styles0 + "->" + st +
                        " refusal=" + refusal);
                }

                string direct = null;
                using (Transaction aborted = db.TransactionManager.StartTransaction())
                {
                    try { GbtDrawing.CreateFrame(aborted, db, s37, new Point3d(-200000, -200000, 0)); }
                    catch (InvalidOperationException ex) { direct = ex.Message; }
                    // Disposed without Commit.
                }
                int m2 = Read(db, tr => CountIds(tr, modelId));
                int p2 = Read(db, tr => CountIds(tr, psId));
                c.Check(direct == GbtFrameSpace.FloatingModelMessage && m2 == model0Count && p2 == paper0Count,
                    "R1-02 4-arg CreateFrame in floating model space refused, 0 entities written",
                    "model " + model0Count + "->" + m2 + " paper " + paper0Count + "->" + p2 + " refusal=" + direct);
            }
            finally
            {
                if (floating)
                {
                    try { doc.Editor.SwitchToPaperSpace(); }
                    catch (Exception ex) { c.Check(false, "R1-02 restore PSPACE", ex.GetType().Name + ": " + ex.Message); }
                }
                if (!tempVp.IsNull) paperAdded.Add(tempVp);
                EraseTestEntities(c, db, paperAdded, "R1-02 paper frames");
                try { lm.CurrentLayout = prevLayout; }
                catch (Exception ex) { c.Check(false, "R1-02 restore layout " + prevLayout, ex.GetType().Name + ": " + ex.Message); }
                c.Check(lm.CurrentLayout == prevLayout && db.TileMode, "R1-02 previous layout restored (" + prevLayout + ")",
                    "current=" + lm.CurrentLayout + " TILEMODE=" + (db.TileMode ? 1 : 0));
            }
        }

        // 3e) Aborted transaction leaves nothing on a document database (real undo filer);
        // committed paper frame survives SaveAs + ReadDwgFile on an isolated side database.
        private static void CheckRollbackAndReopen(Ctx c, Database docDb)
        {
            string path = Path.Combine(Path.GetTempPath(), "gbt_selftest_" + Guid.NewGuid().ToString("N") + ".dwg");
            try
            {
                GbtSettings s = MakeSettings("机械", "A3", 50, false);
                GbtTitleBlockModel.ApplyPaperChange(s, "A3×4");
                s.Normalize();
                GbtFrameLayout layout;
                string error;
                bool layoutOk = GbtValidation.TryValidateFrameLayout(s, out layout, out error);
                GbtPaperRect rect = null;
                bool rectOk = layoutOk && GbtFrameSpace.TrySelectViewportRect(s, layout, 0, 0, false, out rect, out error);
                if (!c.Check(rectOk, "A3×4 1:50 viewport rect", RectText(rect) + " " + error)) return;
                var centre = new Point3d(10000, 5000, 0);

                // Rollback check runs on the real document database (side Databases disable AutoCAD undo recording).
                ObjectId docModelId = Read(docDb, tr => ModelSpaceId(tr, docDb));
                PaperLayoutInfo docPaper = Read(docDb, tr => FirstPaperLayout(tr, docDb));
                if (c.Check(docPaper != null, "document paper layout found for rollback check", null))
                {
                    ObjectId docPsId = docPaper.BlockId;
                    int model0 = Read(docDb, tr => CountIds(tr, docModelId));
                    int paper0 = Read(docDb, tr => CountIds(tr, docPsId));
                    using (Transaction aborted = docDb.TransactionManager.StartTransaction())
                    {
                        GbtDrawing.CreateFrame(aborted, docDb, s, Point3d.Origin, GbtFramePlacement.ForPaperSpace(docPsId, true, centre, rect));
                        GbtDrawing.CreateFrame(aborted, docDb, s, Point3d.Origin, GbtFramePlacement.ForModelSpace(docModelId, s.Scale));
                        // Disposed without Commit: everything above is rolled back.
                    }
                    int model1 = Read(docDb, tr => CountIds(tr, docModelId));
                    int paper1 = Read(docDb, tr => CountIds(tr, docPsId));
                    c.Check(model1 == model0 && paper1 == paper0, "aborted transaction leaves 0 new entities",
                        "model " + model0 + "->" + model1 + " paper " + paper0 + "->" + paper1);
                }

                bool saved = false;
                string anchorHandle = null, tbHandle = null, vpHandle = null;
                WithSideDb(delegate(Database db)
                {
                    PaperLayoutInfo paper = Read(db, tr => FirstPaperLayout(tr, db));
                    if (!c.Check(paper != null, "first paper layout found", null)) return;
                    ObjectId psId = paper.BlockId;

                    GbtFrameInfo info = Read(db, tr => GbtDrawing.CreateFrame(tr, db, s, Point3d.Origin,
                        GbtFramePlacement.ForPaperSpace(psId, true, centre, rect)));
                    Inspect(db, delegate(Transaction tr)
                    {
                        anchorHandle = tr.GetObject(info.AnchorId, OpenMode.ForRead).Handle.ToString();
                        tbHandle = info.TitleBlockId.IsNull ? null : tr.GetObject(info.TitleBlockId, OpenMode.ForRead).Handle.ToString();
                        vpHandle = info.ViewportId.IsNull ? null : tr.GetObject(info.ViewportId, OpenMode.ForRead).Handle.ToString();
                    });
                    db.SaveAs(path, DwgVersion.Current);
                    saved = File.Exists(path);
                });
                if (!c.Check(saved, "SaveAs temp DWG", path)) return;

                using (var reopened = new Database(false, true))
                {
                    reopened.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                    reopened.CloseInput(true);
                    WithDb(reopened, delegate(Database db)
                    {
                        Inspect(db, delegate(Transaction tr)
                        {
                            ObjectId anchorId = ResolveHandle(db, anchorHandle);
                            ObjectId tbId = ResolveHandle(db, tbHandle);
                            ObjectId vpId = ResolveHandle(db, vpHandle);
                            c.Check(!anchorId.IsNull && !tbId.IsNull && !vpId.IsNull, "reopened handles resolve",
                                "anchor=" + anchorHandle + " tb=" + tbHandle + " vp=" + vpHandle);
                            GbtFrameIdentity id = CheckIdentity(c, tr, db, anchorId, "reopened XData (A3×4, 1:50, paper, title block, viewport)",
                                "A3×4", true, 50, true, true, true, tbId, true, vpId);
                            c.Check(id != null && id.TitleBlockId == tbId && id.ViewportId == vpId,
                                "reopened XData points at the saved title block and viewport handles", "tb=" + tbHandle + " vp=" + vpHandle);
                            BlockReference tb = tbId.IsNull ? null : tr.GetObject(tbId, OpenMode.ForRead) as BlockReference;
                            List<AttributeReference> a = tb == null ? new List<AttributeReference>() : Attributes(tr, tb);
                            c.Check(Attr(a, "F06") == "A3×4" && Attr(a, "F05") == "1:50", "reopened 图幅 A3×4 / 比例 1:50",
                                "F06=" + Attr(a, "F06") + " F05=" + Attr(a, "F05"));
                            Viewport vp = vpId.IsNull ? null : tr.GetObject(vpId, OpenMode.ForRead) as Viewport;
                            c.Check(vp != null && Math.Abs(vp.CustomScale - 0.02) <= 1e-12 && Near(vp.ViewTarget, 10000, 5000),
                                "reopened viewport CustomScale 0.02, ViewTarget (10000,5000)",
                                vp == null ? "viewport missing" : "CustomScale=" + vp.CustomScale.ToString("R", Inv) + " target=" + Pt(vp.ViewTarget));
                        });
                    });
                }
            }
            finally
            {
                bool deleted = DeleteQuietly(path) & DeleteQuietly(Path.ChangeExtension(path, ".bak"));
                if (!deleted) c.Lines.Add("NOTE temp DWG could not be deleted: " + path);
            }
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

        // ------------------------------------------------------------------
        // V14-S4 sections 6–8. Side databases unless stated; every write is committed and read back in a fresh transaction.
        // ------------------------------------------------------------------

        private static string Bit(bool v) { return v ? "1" : "0"; }

        private static string Orientation(Transaction tr, Database db, string styleName)
        {
            DimStyleTableRecord r = Style(tr, db, styleName);
            return r == null ? "missing" : Bit(r.Dimtih) + "/" + Bit(r.Dimtoh);
        }

        /// <summary>ApplyDimStyle in its own committed transaction; returns the font fallback note (empty when none).</summary>
        private static string ApplyStyleNotice(Database db, GbtSettings s)
        {
            return Read(db, delegate(Transaction tr)
            {
                string name, notice;
                GbtDrawing.ApplyDimStyle(tr, db, s, out name, out notice);
                return notice ?? "";
            });
        }

        // 6) DIMTIH/DIMTOH follow AlignDimTextWithDimensionLine (default false = 1/1); GBTBUILD keeps customized styles.
        private static void CheckDimTextAlignment(Ctx c)
        {
            WithSideDb(delegate(Database db)
            {
                GbtSettings s = MakeSettings("机械", "A4", 1, false);
                string name = GbtDrawing.GetDimStyleName(s);

                ApplyStyle(db, s);
                string o = Read(db, tr => Orientation(tr, db, name));
                c.Check(!s.AlignDimTextWithDimensionLine && o == "1/1", "D1 default settings -> DIMTIH/DIMTOH 1/1", name + " " + o);

                s.AlignDimTextWithDimensionLine = true;
                ApplyStyle(db, s);
                o = Read(db, tr => Orientation(tr, db, name));
                c.Check(o == "0/0", "D2 AlignDimTextWithDimensionLine=true -> 0/0", name + " " + o);

                s.AlignDimTextWithDimensionLine = false;
                ApplyStyle(db, s);
                o = Read(db, tr => Orientation(tr, db, name));
                c.Check(o == "1/1", "D3 toggled back to false -> 1/1", name + " " + o);

                s.AlignDimTextWithDimensionLine = true;
                GbtTitleBlockModel.LoadDimPreset(s);
                bool reset = !s.AlignDimTextWithDimensionLine;
                ApplyStyle(db, s);
                o = Read(db, tr => Orientation(tr, db, name));
                c.Check(reset && o == "1/1", "D4 LoadDimPreset resets the flag -> 1/1", "flagReset=" + reset + " " + o);

                // D6: SetDimStyleCurrent=false never moves db.Dimstyle nor changes the current style's DIMZIN.
                GbtSettings cur = MakeSettings("建筑", "A3", 1, true);
                string curName = GbtDrawing.GetDimStyleName(cur);
                ApplyStyle(db, cur);
                ObjectId curId = Read(db, tr => db.Dimstyle);
                int curZin = Read(db, tr => Style(tr, db, curName).Dimzin);
                GbtSettings other = MakeSettings("机械", "A4", 1, false);
                other.AlignDimTextWithDimensionLine = true;
                ApplyStyle(db, other);
                other.AlignDimTextWithDimensionLine = false;
                ApplyStyle(db, other);
                Inspect(db, delegate(Transaction tr)
                {
                    DimStyleTableRecord curRec = Style(tr, db, curName);
                    DimStyleTableRecord otherRec = Style(tr, db, name);
                    int expectedZin = GbtValidation.ResolveDimZin(other.DimSuppressTrailingZeros);
                    bool ok = curRec != null && otherRec != null && db.Dimstyle == curId && curId == curRec.ObjectId &&
                              curRec.Dimzin == curZin && otherRec.Dimzin == expectedZin;
                    c.Check(ok, "D6 toggle with SetDimStyleCurrent=false keeps db.Dimstyle and DIMZIN",
                        "current=" + curName + " kept=" + (db.Dimstyle == curId) + " currentDimzin=" + curZin + "->" +
                        (curRec == null ? "missing" : curRec.Dimzin.ToString(Inv)) + " " + name + ".Dimzin=" +
                        (otherRec == null ? "missing" : otherRec.Dimzin.ToString(Inv)) + " expected=" + expectedZin);
                });
            });

            // D5: GBTBUILD (non-overwriting) keeps a customized 0/0 style; newly created styles are 1/1.
            WithSideDb(delegate(Database db)
            {
                GbtSettings s = MakeSettings("机械", "A4", 1, false);
                s.AlignDimTextWithDimensionLine = true;
                string custom = GbtDrawing.GetDimStyleName(s);
                ApplyStyle(db, s);
                int total = GbtCatalog.Disciplines.Length * GbtCatalog.Papers.Length;
                int skipped = 0;
                int created = Read(db, delegate(Transaction tr) { int sk; int n = GbtDrawing.BuildAllDimStyles(tr, db, out sk, false); skipped = sk; return n; });
                string missingName = GbtDrawing.GetDimStyleName(MakeSettings("建筑", "A3", 1, false));
                string oCustom = Read(db, tr => Orientation(tr, db, custom));
                string oNew = Read(db, tr => Orientation(tr, db, missingName));
                c.Check(created == total - 1 && skipped == 1 && oCustom == "0/0" && oNew == "1/1",
                    "D5 GBTBUILD keeps customized 0/0, creates missing styles 1/1",
                    "created=" + created + "/" + (total - 1) + " skipped=" + skipped + " " + custom + "=" + oCustom + " " + missingName + "=" + oNew);
            });
        }

        private static GbtSettings FontSettings(string mode)
        {
            GbtSettings s = MakeSettings("机械", "A3", 1, false);
            s.FontMode = mode;
            s.TtfFontFile = GbtValidation.DefaultTtfFontFile;
            s.ShxFontFile = GbtValidation.DefaultShxFontFile;
            s.BigFontFile = GbtValidation.DefaultBigFontFile;
            s.Normalize();
            return s;
        }

        private static string FontText(GbtResolvedFont r)
        {
            if (r == null) return "resolved=null";
            return "requested=" + r.RequestedMode + " actual=" + r.ActualMode + " primary=" + r.PrimaryFont +
                   " big=" + (string.IsNullOrEmpty(r.BigFont) ? "-" : r.BigFont) + " fallback=" + r.UsedFallback +
                   (string.IsNullOrEmpty(r.Diagnostic) ? "" : " diag=" + r.Diagnostic);
        }

        private static string StyleText(Transaction tr, ObjectId id)
        {
            TextStyleTableRecord r = id.IsNull ? null : tr.GetObject(id, OpenMode.ForRead) as TextStyleTableRecord;
            return r == null ? "missing" : r.Name + "(" + r.FileName + (string.IsNullOrEmpty(r.BigFontFileName) ? "" : "+" + r.BigFontFileName) + ")";
        }

        private static string StyleName(Transaction tr, ObjectId id)
        {
            TextStyleTableRecord r = id.IsNull ? null : tr.GetObject(id, OpenMode.ForRead) as TextStyleTableRecord;
            return r == null ? null : r.Name;
        }

        private static int CountTextStyles(Transaction tr, Database db)
        {
            int n = 0;
            foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead)) n++;
            return n;
        }

        private static bool FileIs(string actual, string expected)
        {
            if (string.IsNullOrEmpty(expected)) return string.IsNullOrEmpty(actual);
            if (string.IsNullOrEmpty(actual)) return false;
            string name;
            try { name = Path.GetFileName(actual); } catch (ArgumentException) { name = actual; }
            return string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static ObjectId AddTextStyle(Database db, string name, string file, string bigFont)
        {
            return Read(db, delegate(Transaction tr)
            {
                TextStyleTable table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                var rec = new TextStyleTableRecord { Name = name, FileName = file, BigFontFileName = bigFont };
                ObjectId id = table.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
                return id;
            });
        }

        private static ObjectId EnsureStyleProbed(Database db, GbtSettings s, Func<string, bool> ttf, Func<string, bool> shx, out GbtResolvedFont resolved)
        {
            GbtResolvedFont r = null;
            ObjectId id = Read(db, delegate(Transaction tr)
            {
                GbtResolvedFont inner;
                ObjectId styleId = GbtCadStyles.EnsureTextStyle(tr, db, s, ttf, shx, out inner);
                r = inner;
                return styleId;
            });
            resolved = r;
            return id;
        }

        /// <summary>
        /// Calls the production EnsureTextStyle and commits on purpose (proves nothing was written before the throw).
        /// True only when InvalidOperationException was thrown.
        /// </summary>
        private static bool ExpectNoFontStyle(Database db, GbtSettings s, Func<string, bool> ttf, Func<string, bool> shx, out string thrown)
        {
            bool expected = false;
            string text = "none";
            Inspect(db, delegate(Transaction tr)
            {
                try
                {
                    GbtResolvedFont r;
                    ObjectId id = GbtCadStyles.EnsureTextStyle(tr, db, s, ttf, shx, out r);
                    text = "returned " + StyleText(tr, id) + " " + FontText(r);
                }
                catch (InvalidOperationException ex) { expected = true; text = ex.GetType().Name + ": " + ex.Message; }
                catch (Exception ex) { text = ex.GetType().Name + ": " + ex.Message; }
            });
            thrown = text;
            return expected;
        }

        // 7) Dual-track text styles: TTF and SHX+BigFont coexist; same-named foreign styles are never rewritten.
        private static void CheckFontCoexistence(Ctx c)
        {
            Func<string, bool> all = delegate(string f) { return true; };
            Func<string, bool> none = delegate(string f) { return false; };
            bool shxHere = false;

            // F1 + F2: real ApplyDimStyle with the host font probes.
            WithSideDb(delegate(Database db)
            {
                GbtSettings ttf = FontSettings(GbtValidation.FontModeTtf);
                GbtResolvedFont plan = GbtFontSelection.Resolve(ttf,
                    f => GbtCadStyles.IsTtfAvailable(db, f), f => GbtCadStyles.IsShxAvailable(db, f));
                string notice = ApplyStyleNotice(db, ttf);
                string expectedName = plan.Resolved && string.Equals(plan.PrimaryFont, GbtValidation.DefaultTtfFontFile, StringComparison.OrdinalIgnoreCase)
                    ? GbtCadStyles.LegacyTextStyleName : GbtCadStyles.TtfTextStyleName;
                c.Lines.Add("INFO F1 font " + FontText(plan) + (notice.Length == 0 ? "" : " notice=" + notice));
                Inspect(db, delegate(Transaction tr)
                {
                    DimStyleTableRecord dim = Style(tr, db, GbtDrawing.GetDimStyleName(ttf));
                    ObjectId styleId = Id(tr, db.TextStyleTableId, expectedName);
                    TextStyleTableRecord ts = styleId.IsNull ? null : (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
                    c.Check(plan.Resolved && plan.ActualMode == GbtValidation.FontModeTtf && ts != null && dim != null &&
                            FileIs(ts.FileName, plan.PrimaryFont) && string.IsNullOrEmpty(ts.BigFontFileName) && dim.Dimtxsty == styleId,
                        "F1 default TTF -> " + expectedName + " and Dimtxsty", dim == null ? "dimstyle missing" : "Dimtxsty=" + StyleText(tr, dim.Dimtxsty));
                });

                GbtSettings shx = FontSettings(GbtValidation.FontModeShx);
                shx.Discipline = "建筑";
                shx.Normalize();
                shxHere = GbtCadStyles.IsShxAvailable(db, GbtValidation.DefaultShxFontFile) &&
                          GbtCadStyles.IsShxAvailable(db, GbtValidation.DefaultBigFontFile);
                GbtResolvedFont shxPlan = GbtFontSelection.Resolve(shx,
                    f => GbtCadStyles.IsTtfAvailable(db, f), f => GbtCadStyles.IsShxAvailable(db, f));
                string shxNotice = ApplyStyleNotice(db, shx);
                c.Lines.Add("INFO F2 font " + FontText(shxPlan) + " simplex+gbcbig found=" + shxHere +
                    (shxNotice.Length == 0 ? "" : " notice=" + shxNotice));
                if (!shxHere)
                {
                    c.Lines.Add("NOTE F2 SHX assertions skipped: simplex.shx/gbcbig.shx not found on this host (fallback is never counted as SHX)");
                    c.Check(shxPlan.ActualMode != GbtValidation.FontModeShx || !string.Equals(shxPlan.PrimaryFont, GbtValidation.DefaultShxFontFile, StringComparison.OrdinalIgnoreCase),
                        "F2 missing SHX is not reported as SHX success", FontText(shxPlan));
                    return;
                }
                Inspect(db, delegate(Transaction tr)
                {
                    DimStyleTableRecord dim = Style(tr, db, GbtDrawing.GetDimStyleName(shx));
                    ObjectId styleId = Id(tr, db.TextStyleTableId, GbtCadStyles.ShxTextStyleName);
                    TextStyleTableRecord ts = styleId.IsNull ? null : (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
                    c.Check(shxPlan.ActualMode == GbtValidation.FontModeShx && ts != null && dim != null &&
                            FileIs(ts.FileName, GbtValidation.DefaultShxFontFile) && FileIs(ts.BigFontFileName, GbtValidation.DefaultBigFontFile) &&
                            dim.Dimtxsty == styleId,
                        "F2 SHX simplex+gbcbig -> " + GbtCadStyles.ShxTextStyleName + " and Dimtxsty",
                        "style=" + StyleText(tr, styleId) + " Dimtxsty=" + (dim == null ? "missing" : StyleText(tr, dim.Dimtxsty)));
                });
            });

            // F3: a user-customized GBT-仿宋 (simhei) is never rewritten; simfang goes to GBT-仿宋_1, reused on repeat.
            WithSideDb(delegate(Database db)
            {
                ObjectId original = AddTextStyle(db, GbtCadStyles.LegacyTextStyleName, "simhei.ttf", "");
                GbtResolvedFont r1, r2;
                ObjectId first = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeTtf), all, all, out r1);
                ObjectId second = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeTtf), all, all, out r2);
                string backoff = GbtCadStyles.LegacyTextStyleName + "_1";
                Inspect(db, delegate(Transaction tr)
                {
                    TextStyleTableRecord orig = (TextStyleTableRecord)tr.GetObject(original, OpenMode.ForRead);
                    bool origOk = Id(tr, db.TextStyleTableId, GbtCadStyles.LegacyTextStyleName) == original &&
                                  FileIs(orig.FileName, "simhei.ttf") && string.IsNullOrEmpty(orig.BigFontFileName);
                    TextStyleTableRecord b = (TextStyleTableRecord)tr.GetObject(first, OpenMode.ForRead);
                    bool backoffOk = b.Name == backoff && FileIs(b.FileName, GbtValidation.DefaultTtfFontFile) && string.IsNullOrEmpty(b.BigFontFileName);
                    bool reuse = second == first && Id(tr, db.TextStyleTableId, GbtCadStyles.LegacyTextStyleName + "_2").IsNull;
                    c.Check(origOk && backoffOk && reuse, "F3 custom GBT-仿宋(simhei) untouched, simfang -> " + backoff + ", repeat reuses it",
                        "original=" + StyleText(tr, original) + " new=" + StyleText(tr, first) + " repeat=" + StyleText(tr, second));
                });
            });

            // F4: an incompatible GBT-中文-SHX (txt.shx, no big font) is never rewritten; simplex+gbcbig -> _1, reused.
            WithSideDb(delegate(Database db)
            {
                ObjectId original = AddTextStyle(db, GbtCadStyles.ShxTextStyleName, "txt.shx", "");
                GbtResolvedFont r1, r2;
                ObjectId first = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeShx), all, all, out r1);
                ObjectId second = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeShx), all, all, out r2);
                string backoff = GbtCadStyles.ShxTextStyleName + "_1";
                Inspect(db, delegate(Transaction tr)
                {
                    TextStyleTableRecord orig = (TextStyleTableRecord)tr.GetObject(original, OpenMode.ForRead);
                    bool origOk = Id(tr, db.TextStyleTableId, GbtCadStyles.ShxTextStyleName) == original &&
                                  FileIs(orig.FileName, "txt.shx") && string.IsNullOrEmpty(orig.BigFontFileName);
                    TextStyleTableRecord b = (TextStyleTableRecord)tr.GetObject(first, OpenMode.ForRead);
                    bool backoffOk = b.Name == backoff && FileIs(b.FileName, GbtValidation.DefaultShxFontFile) &&
                                     FileIs(b.BigFontFileName, GbtValidation.DefaultBigFontFile);
                    bool reuse = second == first && Id(tr, db.TextStyleTableId, GbtCadStyles.ShxTextStyleName + "_2").IsNull;
                    c.Check(origOk && backoffOk && reuse, "F4 incompatible GBT-中文-SHX(txt.shx) untouched, simplex+gbcbig -> " + backoff + ", repeat reuses it",
                        "original=" + StyleText(tr, original) + " new=" + StyleText(tr, first) + " repeat=" + StyleText(tr, second));
                });
            });

            // F5: injected probes (same production code; host font files are never touched).
            WithSideDb(delegate(Database db)
            {
                GbtResolvedFont r;
                ObjectId id = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeShx), all,
                    f => !string.Equals(f, GbtValidation.DefaultShxFontFile, StringComparison.OrdinalIgnoreCase), out r);
                string text = Read(db, tr => StyleText(tr, id));
                c.Check(r.Resolved && r.ActualMode == GbtValidation.FontModeTtf && r.UsedFallback &&
                        string.Equals(r.PrimaryFont, GbtValidation.DefaultTtfFontFile, StringComparison.OrdinalIgnoreCase) &&
                        Read(db, tr => StyleName(tr, id)) == GbtCadStyles.LegacyTextStyleName,
                    "F5a missing primary SHX -> TTF fallback", FontText(r) + " style=" + text);

                id = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeShx), all,
                    f => !string.Equals(f, GbtValidation.DefaultBigFontFile, StringComparison.OrdinalIgnoreCase), out r);
                text = Read(db, tr => StyleText(tr, id));
                bool altBig = r.Resolved && r.ActualMode == GbtValidation.FontModeShx && r.UsedFallback &&
                              !string.IsNullOrEmpty(r.BigFont) && !string.Equals(r.BigFont, GbtValidation.DefaultBigFontFile, StringComparison.OrdinalIgnoreCase);
                bool ttfBack = r.Resolved && r.ActualMode == GbtValidation.FontModeTtf && r.UsedFallback;
                c.Check(altBig || ttfBack, "F5b missing BigFont -> alternate BigFont or TTF fallback", FontText(r) + " style=" + text);

                id = EnsureStyleProbed(db, FontSettings(GbtValidation.FontModeShx), all,
                    f => string.Equals(f, GbtValidation.DefaultShxFontFile, StringComparison.OrdinalIgnoreCase), out r);
                text = Read(db, tr => StyleText(tr, id));
                c.Check(r.Resolved && r.ActualMode == GbtValidation.FontModeTtf && r.UsedFallback,
                    "F5c no BigFont at all -> TTF fallback", FontText(r) + " style=" + text);
            });

            // F6: nothing available on a drawing without GBT-仿宋 -> InvalidOperationException, 0 styles added.
            WithSideDb(delegate(Database db)
            {
                int before = Read(db, tr => CountTextStyles(tr, db));
                string thrown = "none";
                bool expected = false;
                Inspect(db, delegate(Transaction tr)
                {
                    try
                    {
                        GbtResolvedFont r;
                        GbtCadStyles.EnsureTextStyle(tr, db, FontSettings(GbtValidation.FontModeShx), none, none, out r);
                    }
                    catch (InvalidOperationException ex) { expected = true; thrown = ex.GetType().Name + ": " + ex.Message; }
                    catch (Exception ex) { thrown = ex.GetType().Name + ": " + ex.Message; }
                    // Committed on purpose: proves nothing was written before the throw.
                });
                int after = Read(db, tr => CountTextStyles(tr, db));
                c.Check(expected && after == before, "F6 all fonts missing -> InvalidOperationException, 0 styles added",
                    "textStyles " + before + "->" + after + " thrown=" + thrown);
            });

            // F6b (V14-S4-R1-01 negative): an existing GBT-仿宋 = simplex.shx without a BigFont is never reused as "TTF".
            WithSideDb(delegate(Database db)
            {
                ObjectId legacy = AddTextStyle(db, GbtCadStyles.LegacyTextStyleName, GbtValidation.DefaultShxFontFile, "");
                string[] builtInTtf = { "simfang.ttf", "simsun.ttc", "simhei.ttf" };
                Func<string, bool> onlySimplex = f => string.Equals(f, GbtValidation.DefaultShxFontFile, StringComparison.OrdinalIgnoreCase);
                Func<string, bool> hostTtfNoBuiltIn = f =>
                    Array.FindIndex(builtInTtf, b => string.Equals(b, f, StringComparison.OrdinalIgnoreCase)) < 0 &&
                    GbtCadStyles.IsTtfAvailable(db, f);

                bool hostShxNotTtf = !GbtCadStyles.IsTtfAvailable(db, GbtValidation.DefaultShxFontFile);
                c.Check(hostShxNotTtf, "F6b IsTtfAvailable(simplex.shx) == false", "IsTtfAvailable=" + !hostShxNotTtf);

                int before = Read(db, tr => CountTextStyles(tr, db));
                string thrownLying, thrownHost;
                // (1) Lying TTF probe says simplex.shx is a TTF: TryReuseLegacyStyle itself must reject the .shx extension.
                bool lyingRejected = ExpectNoFontStyle(db, FontSettings(GbtValidation.FontModeTtf), onlySimplex, onlySimplex, out thrownLying);
                // (2) Real host TTF probe (built-in TTFs masked) with simplex.shx available as SHX.
                bool hostRejected = ExpectNoFontStyle(db, FontSettings(GbtValidation.FontModeTtf), hostTtfNoBuiltIn, onlySimplex, out thrownHost);
                int after = Read(db, tr => CountTextStyles(tr, db));
                Inspect(db, delegate(Transaction tr)
                {
                    TextStyleTableRecord rec = (TextStyleTableRecord)tr.GetObject(legacy, OpenMode.ForRead);
                    bool untouched = Id(tr, db.TextStyleTableId, GbtCadStyles.LegacyTextStyleName) == legacy &&
                                     FileIs(rec.FileName, GbtValidation.DefaultShxFontFile) && string.IsNullOrEmpty(rec.BigFontFileName);
                    c.Check(lyingRejected && hostRejected && after == before && untouched,
                        "F6b GBT-仿宋(simplex.shx, no BigFont) not reused -> InvalidOperationException, 0 styles added, record untouched",
                        "textStyles " + before + "->" + after + " legacy=" + StyleText(tr, legacy) +
                        " lying=" + thrownLying + " host=" + thrownHost);
                });
            });

            // F6c (positive): an existing GBT-仿宋 with an available custom TTF is reused as-is.
            WithSideDb(delegate(Database db)
            {
                const string customTtf = "custom_legacy_cn.ttf";
                ObjectId legacy = AddTextStyle(db, GbtCadStyles.LegacyTextStyleName, customTtf, "");
                int before = Read(db, tr => CountTextStyles(tr, db));
                GbtResolvedFont r = null;
                ObjectId id = ObjectId.Null;
                string thrown = "none";
                Inspect(db, delegate(Transaction tr)
                {
                    try
                    {
                        id = GbtCadStyles.EnsureTextStyle(tr, db, FontSettings(GbtValidation.FontModeTtf),
                            f => string.Equals(f, customTtf, StringComparison.OrdinalIgnoreCase), none, out r);
                    }
                    catch (Exception ex) { thrown = ex.GetType().Name + ": " + ex.Message; }
                });
                int after = Read(db, tr => CountTextStyles(tr, db));
                c.Check(id == legacy && after == before && r != null && r.Resolved &&
                        r.ActualMode == GbtValidation.FontModeTtf && r.PrimaryFont == customTtf &&
                        r.BigFont == "" && r.UsedFallback,
                    "F6c GBT-仿宋(" + customTtf + ") reused as TTF fallback",
                    (r == null ? "resolved=null" : FontText(r)) + " sameId=" + (id == legacy) +
                    " textStyles " + before + "->" + after + " thrown=" + thrown);
            });

            // F6d (positive): an existing GBT-仿宋 = simplex.shx + available custom BigFont is reused as SHX.
            WithSideDb(delegate(Database db)
            {
                const string customBig = "custom_legacy_big.shx";
                ObjectId legacy = AddTextStyle(db, GbtCadStyles.LegacyTextStyleName, GbtValidation.DefaultShxFontFile, customBig);
                int before = Read(db, tr => CountTextStyles(tr, db));
                GbtResolvedFont r = null;
                ObjectId id = ObjectId.Null;
                string thrown = "none";
                Inspect(db, delegate(Transaction tr)
                {
                    try
                    {
                        id = GbtCadStyles.EnsureTextStyle(tr, db, FontSettings(GbtValidation.FontModeShx), none,
                            f => string.Equals(f, GbtValidation.DefaultShxFontFile, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(f, customBig, StringComparison.OrdinalIgnoreCase), out r);
                    }
                    catch (Exception ex) { thrown = ex.GetType().Name + ": " + ex.Message; }
                });
                int after = Read(db, tr => CountTextStyles(tr, db));
                c.Check(id == legacy && after == before && r != null && r.Resolved &&
                        r.ActualMode == GbtValidation.FontModeShx && r.PrimaryFont == GbtValidation.DefaultShxFontFile &&
                        r.BigFont == customBig && r.UsedFallback,
                    "F6d GBT-仿宋(simplex.shx + " + customBig + ") reused as SHX fallback",
                    (r == null ? "resolved=null" : FontText(r)) + " sameId=" + (id == legacy) +
                    " textStyles " + before + "->" + after + " thrown=" + thrown);
            });

            // F7 + F8: TTF -> SHX -> TTF on one drawing (title block + _v3 attribute symbol), then SaveAs/ReadDwgFile.
            if (!shxHere)
            {
                c.Lines.Add("NOTE F7/F8 skipped: simplex.shx/gbcbig.shx not found on this host");
                return;
            }
            CheckFontRoundTrip(c);
        }

        private sealed class FontStep
        {
            public string TitleBlockName;
            public ObjectId TitleBlockDefId;
            public ObjectId TitleRefId;
            public string SymbolBlockName;
            public ObjectId SymbolDefId;
            public ObjectId SymbolRefId;
        }

        private static FontStep PlaceFrameAndSymbol(Database db, GbtSettings s, double x)
        {
            var step = new FontStep();
            GbtFrameInfo info = Read(db, tr => GbtDrawing.CreateFrame(tr, db, s, new Point3d(x, 0, 0)));
            ObjectId symRef = Read(db, tr => GbtDrawing.InsertSymbol(tr, db, s, "index", new Point3d(x, -500, 0)));
            Inspect(db, delegate(Transaction tr)
            {
                step.TitleBlockName = info.TitleBlockName;
                step.TitleRefId = info.TitleBlockId;
                BlockReference tb = info.TitleBlockId.IsNull ? null : tr.GetObject(info.TitleBlockId, OpenMode.ForRead) as BlockReference;
                step.TitleBlockDefId = tb == null ? ObjectId.Null : tb.BlockTableRecord;
                step.SymbolRefId = symRef;
                BlockReference sr = tr.GetObject(symRef, OpenMode.ForRead) as BlockReference;
                step.SymbolDefId = sr == null ? ObjectId.Null : sr.BlockTableRecord;
                step.SymbolBlockName = sr == null ? null : ((BlockTableRecord)tr.GetObject(sr.BlockTableRecord, OpenMode.ForRead)).Name;
            });
            return step;
        }

        /// <summary>True when the reference has attributes and every one uses <paramref name="styleId"/>.</summary>
        private static bool AttributesUse(Transaction tr, ObjectId refId, ObjectId styleId, out string detail)
        {
            BlockReference br = refId.IsNull ? null : tr.GetObject(refId, OpenMode.ForRead) as BlockReference;
            if (br == null) { detail = "reference missing"; return false; }
            List<AttributeReference> attrs = Attributes(tr, br);
            int bad = attrs.FindAll(a => a.TextStyleId != styleId).Count;
            detail = "attrs=" + attrs.Count + " otherStyle=" + bad;
            return attrs.Count > 0 && bad == 0;
        }

        private static void CheckFontRoundTrip(Ctx c)
        {
            string path = Path.Combine(Path.GetTempPath(), "gbt_selftest_" + Guid.NewGuid().ToString("N") + ".dwg");
            try
            {
                bool saved = false;
                string ttfName = null, ttfFile = null, shxName = GbtCadStyles.ShxTextStyleName;
                string ttfDim = null, shxDim = null;
                WithSideDb(delegate(Database db)
                {
                    GbtSettings ttf = FontSettings(GbtValidation.FontModeTtf);
                    GbtSettings shx = FontSettings(GbtValidation.FontModeShx);
                    GbtSettings shxDimSettings = FontSettings(GbtValidation.FontModeShx);
                    shxDimSettings.Discipline = "建筑";
                    shxDimSettings.Normalize();
                    ttfDim = GbtDrawing.GetDimStyleName(ttf);
                    shxDim = GbtDrawing.GetDimStyleName(shxDimSettings);

                    ApplyStyle(db, ttf);
                    FontStep a = PlaceFrameAndSymbol(db, ttf, 0);
                    ApplyStyle(db, shxDimSettings);
                    FontStep b = PlaceFrameAndSymbol(db, shx, 1000);
                    FontStep d = PlaceFrameAndSymbol(db, ttf, 2000);

                    Inspect(db, delegate(Transaction tr)
                    {
                        ObjectId ttfId = Style(tr, db, ttfDim).Dimtxsty;
                        ObjectId shxId = Id(tr, db.TextStyleTableId, shxName);
                        ttfName = StyleName(tr, ttfId);
                        TextStyleTableRecord ttfRec = (TextStyleTableRecord)tr.GetObject(ttfId, OpenMode.ForRead);
                        ttfFile = ttfRec.FileName;
                        c.Lines.Add("INFO F7 TTF style=" + StyleText(tr, ttfId) + " SHX style=" + StyleText(tr, shxId) +
                            " title blocks " + a.TitleBlockName + " / " + b.TitleBlockName + " / " + d.TitleBlockName +
                            " symbols " + a.SymbolBlockName + " / " + b.SymbolBlockName + " / " + d.SymbolBlockName);

                        string da, ds, db2, dbs, dd, dds;
                        bool oldTitle = AttributesUse(tr, a.TitleRefId, ttfId, out da);
                        bool oldSym = AttributesUse(tr, a.SymbolRefId, ttfId, out ds);
                        c.Check(oldTitle && oldSym, "F7 old TTF title block and symbol keep the TTF TextStyleId",
                            "title " + da + " symbol " + ds);

                        bool shxTitle = AttributesUse(tr, b.TitleRefId, shxId, out db2);
                        bool shxSym = AttributesUse(tr, b.SymbolRefId, shxId, out dbs);
                        bool shxNames = b.TitleBlockName == a.TitleBlockName + "_1" && b.SymbolBlockName == a.SymbolBlockName + "_1" &&
                                        b.TitleBlockDefId != a.TitleBlockDefId && b.SymbolDefId != a.SymbolDefId;
                        c.Check(!shxId.IsNull && shxTitle && shxSym && shxNames, "F7 SHX frame and symbol back off to _1 with the SHX TextStyleId",
                            b.TitleBlockName + " " + db2 + "; " + b.SymbolBlockName + " " + dbs);

                        bool backTitle = AttributesUse(tr, d.TitleRefId, ttfId, out dd);
                        bool backSym = AttributesUse(tr, d.SymbolRefId, ttfId, out dds);
                        bool reused = d.TitleBlockDefId == a.TitleBlockDefId && d.SymbolDefId == a.SymbolDefId &&
                                      d.TitleBlockName == a.TitleBlockName && d.SymbolBlockName == a.SymbolBlockName;
                        c.Check(backTitle && backSym && reused, "F7 switching back to TTF reuses the original block definitions",
                            d.TitleBlockName + " " + dd + "; " + d.SymbolBlockName + " " + dds);

                        // Old references re-checked after all three steps.
                        bool stillOld = AttributesUse(tr, a.TitleRefId, ttfId, out da) & AttributesUse(tr, a.SymbolRefId, ttfId, out ds);
                        c.Check(stillOld, "F7 old TTF references unchanged after SHX/TTF round trip", "title " + da + " symbol " + ds);
                    });

                    db.SaveAs(path, DwgVersion.Current);
                    saved = File.Exists(path);
                });
                if (!c.Check(saved, "F8 SaveAs temp DWG", path)) return;

                using (var reopened = new Database(false, true))
                {
                    reopened.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                    reopened.CloseInput(true);
                    WithDb(reopened, delegate(Database db)
                    {
                        Inspect(db, delegate(Transaction tr)
                        {
                            ObjectId ttfId = Id(tr, db.TextStyleTableId, ttfName ?? "");
                            ObjectId shxId = Id(tr, db.TextStyleTableId, shxName);
                            TextStyleTableRecord t = ttfId.IsNull ? null : (TextStyleTableRecord)tr.GetObject(ttfId, OpenMode.ForRead);
                            TextStyleTableRecord s = shxId.IsNull ? null : (TextStyleTableRecord)tr.GetObject(shxId, OpenMode.ForRead);
                            DimStyleTableRecord dt = Style(tr, db, ttfDim);
                            DimStyleTableRecord ds = Style(tr, db, shxDim);
                            bool ok = t != null && s != null && dt != null && ds != null &&
                                      FileIs(t.FileName, Path.GetFileName(ttfFile ?? "")) && string.IsNullOrEmpty(t.BigFontFileName) &&
                                      FileIs(s.FileName, GbtValidation.DefaultShxFontFile) && FileIs(s.BigFontFileName, GbtValidation.DefaultBigFontFile) &&
                                      dt.Dimtxsty == ttfId && ds.Dimtxsty == shxId;
                            c.Check(ok, "F8 reopened DWG keeps TTF/SHX FileName, BigFontFileName and Dimtxsty",
                                "ttf=" + StyleText(tr, ttfId) + " shx=" + StyleText(tr, shxId) +
                                " " + ttfDim + ".Dimtxsty=" + (dt == null ? "missing" : StyleName(tr, dt.Dimtxsty)) +
                                " " + shxDim + ".Dimtxsty=" + (ds == null ? "missing" : StyleName(tr, ds.Dimtxsty)));
                        });
                    });
                }
            }
            finally
            {
                bool deleted = DeleteQuietly(path) & DeleteQuietly(Path.ChangeExtension(path, ".bak"));
                if (!deleted) c.Lines.Add("NOTE temp DWG could not be deleted: " + path);
            }
        }

        private static string LinetypeName(Transaction tr, LayerTableRecord ltr)
        {
            LinetypeTableRecord lt = tr.GetObject(ltr.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord;
            return lt == null ? "?" : lt.Name;
        }

        private static int CountLayers(Transaction tr, Database db)
        {
            int n = 0;
            foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead)) n++;
            return n;
        }

        private static int CountLinetypes(Transaction tr, Database db)
        {
            int n = 0;
            foreach (ObjectId id in (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead)) n++;
            return n;
        }

        private static GbtLayerInitResult InitLayers(Database db, string discipline, string linetypeFile)
        {
            return Read(db, tr => GbtCadStyles.InitializeLayers(tr, db, discipline, linetypeFile));
        }

        private static string LayerResultText(GbtLayerInitResult r)
        {
            return "created=" + r.CreatedCount + " skipped=" + r.SkippedExistingCount + " fallbacks=" + r.LinetypeFallbacks.Count +
                   (r.LinetypeFallbacks.Count == 0 ? "" : " [" + string.Join("; ", r.LinetypeFallbacks.ToArray()) + "]");
        }

        // 8) GBTLAYERS: only missing GBT-* layers are added; existing layers and CLAYER are never touched.
        private static void CheckDisciplineLayers(Ctx c, Database docDb)
        {
            const string Lin = "acadiso.lin";
            List<GbtLayerSpec> mech = GbtLayerCatalog.GetLayers("机械");

            // L1–L3 on a fresh side database.
            WithSideDb(delegate(Database db)
            {
                ObjectId clayer0 = Read(db, tr => db.Clayer);
                GbtLayerInitResult r1 = InitLayers(db, "机械", Lin);
                c.Lines.Add("INFO L1 机械 " + LayerResultText(r1));
                c.Check(r1.CreatedCount == mech.Count && mech.Count == 10 && r1.SkippedExistingCount == 0,
                    "L1 first 机械 run creates 10 layers", LayerResultText(r1));
                Inspect(db, delegate(Transaction tr)
                {
                    foreach (GbtLayerSpec spec in mech)
                    {
                        ObjectId id = Id(tr, db.LayerTableId, spec.Name);
                        LayerTableRecord l = id.IsNull ? null : (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        string lt = l == null ? "?" : LinetypeName(tr, l);
                        bool ok = l != null && l.Color.ColorIndex == spec.Aci &&
                                  string.Equals(lt, spec.Linetype, StringComparison.OrdinalIgnoreCase) &&
                                  (int)l.LineWeight == spec.LineWeightHundredthsMm && l.IsPlottable == spec.IsPlottable;
                        c.Check(ok, "L1 " + spec.Name + " ACI " + spec.Aci + " " + spec.Linetype + " LW " + spec.LineWeightHundredthsMm +
                            " plot=" + Bit(spec.IsPlottable),
                            l == null ? "missing" : "ACI=" + l.Color.ColorIndex + " lt=" + lt + " LW=" + (int)l.LineWeight + " plot=" + Bit(l.IsPlottable));
                    }
                    ObjectId cid = Id(tr, db.LayerTableId, "GBT-构造线");
                    c.Check(!cid.IsNull && !((LayerTableRecord)tr.GetObject(cid, OpenMode.ForRead)).IsPlottable, "L1 GBT-构造线 is not plottable", null);
                    c.Check(db.Clayer == clayer0, "L1 CLAYER unchanged", null);
                });

                GbtLayerInitResult r2 = InitLayers(db, "机械", Lin);
                c.Check(r2.CreatedCount == 0 && r2.SkippedExistingCount == 10, "L2 second 机械 run is a no-op (0 created, 10 skipped)", LayerResultText(r2));

                GbtLayerInitResult r3 = InitLayers(db, "建筑", Lin);
                c.Check(r3.CreatedCount == 2 && r3.SkippedExistingCount == 8, "L3 建筑 run adds 2, skips 8", LayerResultText(r3));
                c.Check(Read(db, tr => db.Clayer) == clayer0, "L2/L3 CLAYER unchanged", null);
            });

            // L4 + L5: customized GBT-细实线 and a user current layer survive exactly.
            WithSideDb(delegate(Database db)
            {
                ObjectId thinId = ObjectId.Null, userId = ObjectId.Null;
                Inspect(db, delegate(Transaction tr)
                {
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                    var thin = new LayerTableRecord
                    {
                        Name = "GBT-细实线",
                        Color = Color.FromColorIndex(ColorMethod.ByAci, 5),
                        LineWeight = LineWeight.LineWeight050,
                        IsPlottable = false,
                    };
                    thinId = lt.Add(thin);
                    tr.AddNewlyCreatedDBObject(thin, true);
                    var user = new LayerTableRecord { Name = "USER-CUR" };
                    userId = lt.Add(user);
                    tr.AddNewlyCreatedDBObject(user, true);
                    db.Clayer = userId;
                    thin.IsFrozen = true;
                    thin.IsLocked = true;
                    thin.IsOff = true;
                });
                GbtLayerInitResult r = InitLayers(db, "机械", Lin);
                Inspect(db, delegate(Transaction tr)
                {
                    ObjectId id = Id(tr, db.LayerTableId, "GBT-细实线");
                    LayerTableRecord l = id.IsNull ? null : (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    bool ok = l != null && id == thinId && l.Color.ColorIndex == 5 && l.IsLocked && l.IsFrozen && l.IsOff &&
                              !l.IsPlottable && l.LineWeight == LineWeight.LineWeight050;
                    c.Check(ok && r.CreatedCount == 9 && r.SkippedExistingCount == 1, "L4 customized GBT-细实线 keeps ObjectId and every property",
                        LayerResultText(r) + (l == null ? " missing" : " ACI=" + l.Color.ColorIndex + " locked=" + Bit(l.IsLocked) +
                        " frozen=" + Bit(l.IsFrozen) + " off=" + Bit(l.IsOff) + " plot=" + Bit(l.IsPlottable) + " LW=" + (int)l.LineWeight));
                    c.Check(db.Clayer == userId, "L5 CLAYER stays USER-CUR",
                        "Clayer=" + ((LayerTableRecord)tr.GetObject(db.Clayer, OpenMode.ForRead)).Name);
                });
            });

            // L6: missing linetypes and a missing .lin file fall back to Continuous with a note.
            WithSideDb(delegate(Database db)
            {
                bool absent = Read(db, delegate(Transaction tr)
                {
                    LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                    return !ltt.Has(GbtLayerCatalog.Center) && !ltt.Has(GbtLayerCatalog.Dashed);
                });
                if (!c.Check(absent, "L6 precondition: CENTER and DASHED absent on the fresh side database", null)) return;
                GbtLayerInitResult r = InitLayers(db, "机械", "gbt_definitely_missing_linetype_file.lin");
                c.Lines.Add("INFO L6 " + LayerResultText(r));
                Inspect(db, delegate(Transaction tr)
                {
                    var parts = new List<string>();
                    bool all = true;
                    foreach (string name in new[] { "GBT-中心线", "GBT-虚线", "GBT-机械-隐藏线" })
                    {
                        ObjectId id = Id(tr, db.LayerTableId, name);
                        string lt = id.IsNull ? "missing" : LinetypeName(tr, (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead));
                        all &= string.Equals(lt, GbtLayerCatalog.Continuous, StringComparison.OrdinalIgnoreCase);
                        parts.Add(name + "=" + lt);
                    }
                    c.Check(r.CreatedCount == 10 && all && r.LinetypeFallbacks.Count > 0,
                        "L6 missing linetype file -> 10 layers, Continuous fallback with notes", string.Join(" ", parts.ToArray()) + " " + LayerResultText(r));
                });
            });

            // L7: aborted transaction on the DOCUMENT database (side databases disable undo) leaves nothing behind.
            int layers0 = Read(docDb, tr => CountLayers(tr, docDb));
            int linetypes0 = Read(docDb, tr => CountLinetypes(tr, docDb));
            ObjectId clayerDoc = Read(docDb, tr => docDb.Clayer);
            List<string> absentBefore = Read(docDb, tr => mech.FindAll(spec => Id(tr, docDb.LayerTableId, spec.Name).IsNull).ConvertAll(spec => spec.Name));
            int createdInside;
            using (Transaction aborted = docDb.TransactionManager.StartTransaction())
            {
                createdInside = GbtCadStyles.InitializeLayers(aborted, docDb, "机械").CreatedCount;
                // Disposed without Commit.
            }
            int layers1 = Read(docDb, tr => CountLayers(tr, docDb));
            int linetypes1 = Read(docDb, tr => CountLinetypes(tr, docDb));
            int leftBehind = Read(docDb, tr => absentBefore.FindAll(n => !Id(tr, docDb.LayerTableId, n).IsNull).Count);
            ObjectId clayerAfter = Read(docDb, tr => docDb.Clayer);
            c.Check(createdInside > 0 && layers1 == layers0 && linetypes1 == linetypes0 && leftBehind == 0 && clayerAfter == clayerDoc,
                "L7 aborted transaction on doc.Database leaves 0 new layers and CLAYER unchanged",
                "createdInside=" + createdInside + " layers " + layers0 + "->" + layers1 + " linetypes " + linetypes0 + "->" + linetypes1 +
                " leftBehind=" + leftBehind + " clayerKept=" + (clayerAfter == clayerDoc));
        }

        // ------------------------------------------------------------------ 9) V15-S1c standard pack runtime

        private const string PackTestId = "gbt-selftest.yb-pack";
        private const string PackTestDiscipline = "院标结构";
        private const string PackTestBeamLayer = "YB-结构主梁";
        private const double PackTestTextHeightScale = 1.2;
        private static readonly string[] PackTestCoreFiles = { "disciplines.json", "layers.json", "styles.json", "titleblocks.json", "checks.json" };
        private static readonly TimeSpan PackTestSyncTimeout = TimeSpan.FromSeconds(15);

        // 9) PACK-01..08: builtin-gb baseline, an external temp pack (load, sync, offline recovery, update, tamper,
        // moved source) and CAD application inside a scope, then builtin-gb again. Everything lives in a unique
        // temp directory deleted in finally; the user's pack cache and settings are never touched.
        private static void CheckStandardPackRuntime(Ctx c)
        {
            CheckBuiltinPackBaseline(c, "PACK-01");

            string temp = Path.Combine(Path.GetTempPath(), "gbt-selftest-pack-" + Guid.NewGuid().ToString("N"));
            try
            {
                string source = Path.Combine(temp, "source");
                string cacheRoot = Path.Combine(temp, "cache");
                if (!c.Check(!SamePath(cacheRoot, GbtPackCache.DefaultCacheRoot) && !SamePath(temp, GbtPackCache.DefaultCacheRoot),
                    "PACK isolation: temp cache is not the user pack cache", cacheRoot)) return;

                // PACK-02: external pack with 院标结构 (YBJG), YB-结构主梁 ACI 6, dim text scale and a text style.
                WritePackTestSource(source, "1.0.0", 6);
                GbtStandardPack loaded;
                string loadError;
                bool loadedOk = GbtPackLoader.TryLoad(source, GbtStandardPack.CurrentPluginVersion, out loaded, out loadError);
                if (c.Check(loadedOk && loaded != null, "PACK-02 external temp pack loads with TryLoad", loadError))
                {
                    DisciplineSpec yb = loaded.HasDiscipline(PackTestDiscipline) ? loaded.GetDiscipline(PackTestDiscipline) : null;
                    GbtLayerSpec beam = FindLayerSpec(loaded.GetLayers(PackTestDiscipline), PackTestBeamLayer);
                    c.Check(!loaded.IsBuiltin && loaded.Manifest.Id == PackTestId && loaded.Manifest.Version == new Version(1, 0, 0),
                        "PACK-02 manifest id/version", loaded.Manifest.Id + " " + loaded.Manifest.Version);
                    c.Check(yb != null && yb.Code == "YBJG", "PACK-02 discipline 院标结构 code YBJG", yb == null ? "missing" : yb.Code);
                    c.Check(beam != null && beam.Aci == 6, "PACK-02 layer YB-结构主梁 ACI 6", beam == null ? "missing" : "ACI=" + beam.Aci);
                    c.Check(loaded.DimStyle.TextHeightScale.HasValue && Near(loaded.DimStyle.TextHeightScale.Value, PackTestTextHeightScale),
                        "PACK-02 dim textHeightScale 1.2", loaded.DimStyle.TextHeightScale.HasValue ? F(loaded.DimStyle.TextHeightScale.Value) : "null");
                    c.Check(loaded.TextStyle.FontMode == GbtValidation.FontModeTtf && loaded.TextStyle.TtfFontFile == "simfang.ttf",
                        "PACK-02 text style TTF simfang.ttf", loaded.TextStyle.FontMode + " " + loaded.TextStyle.TtfFontFile);
                }

                // PACK-03: bind + sync into the temp cache; a brand-new runtime on the same cache recovers v1.0.0 offline.
                var runtime = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                GbtPackSyncResult r3 = runtime.BindAndSyncSource(source, PackTestSyncTimeout, System.Threading.CancellationToken.None);
                c.Check(r3.Succeeded && IsPackTest(runtime.Current, 1, 0, 0) && runtime.ActiveSourceKind == GbtPackSyncResult.SourceSynced,
                    "PACK-03 bind+sync v1.0.0 into the temp cache", DescribeSync(r3) + " kind=" + runtime.ActiveSourceKind);
                var offline = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                offline.EnsureInitialized();
                c.Check(IsPackTest(offline.Current, 1, 0, 0) && offline.ActiveSourceKind == GbtPackSyncResult.SourceCache,
                    "PACK-03 fresh runtime recovers v1.0.0 offline from the cache",
                    DescribePack(offline.Current) + " kind=" + offline.ActiveSourceKind + " err=" + (offline.LastError ?? ""));

                // PACK-04: 1.1.0 changes only layers.json (ACI 6 -> 3): Updated, 1 copied, 4 reused.
                WritePackTestFile(source, "layers.json", PackTestLayers(3));
                WritePackTestManifest(source, "1.1.0");
                GbtPackSyncResult r4 = runtime.SyncConfiguredAndApply(PackTestSyncTimeout, System.Threading.CancellationToken.None);
                GbtLayerSpec beam4 = FindLayerSpec(runtime.Current.GetLayers(PackTestDiscipline), PackTestBeamLayer);
                c.Check(r4.Status == GbtPackSyncStatus.Updated && r4.CopiedFiles == 1 && r4.ReusedFiles == 4 &&
                        IsPackTest(runtime.Current, 1, 1, 0) && beam4 != null && beam4.Aci == 3,
                    "PACK-04 update to 1.1.0: Updated, copied 1, reused 4, ACI 3",
                    DescribeSync(r4) + " beam=" + (beam4 == null ? "missing" : "ACI " + beam4.Aci));

                // PACK-05: new 1.2.0 release with tampered layers.json -> InvalidSource; runtime and cache keep 1.1.0 / ACI 3.
                WritePackTestFile(source, "layers.json", PackTestLayers(5));
                WritePackTestManifest(source, "1.2.0");
                File.AppendAllText(Path.Combine(source, "layers.json"), " ");
                GbtPackSyncResult r5 = runtime.SyncConfiguredAndApply(PackTestSyncTimeout, System.Threading.CancellationToken.None);
                GbtLayerSpec beam5 = FindLayerSpec(runtime.Current.GetLayers(PackTestDiscipline), PackTestBeamLayer);
                var reread = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                reread.EnsureInitialized();
                GbtLayerSpec beam5c = FindLayerSpec(reread.Current.GetLayers(PackTestDiscipline), PackTestBeamLayer);
                c.Check(r5.Status == GbtPackSyncStatus.InvalidSource && !r5.Succeeded && IsPackTest(runtime.Current, 1, 1, 0) &&
                        beam5 != null && beam5.Aci == 3 && IsPackTest(reread.Current, 1, 1, 0) && beam5c != null && beam5c.Aci == 3,
                    "PACK-05 tampered source -> InvalidSource, runtime and cache keep 1.1.0 / ACI 3",
                    DescribeSync(r5) + " cache=" + DescribePack(reread.Current));

                // PACK-06: source moved to a sibling path; the existing cache still serves 1.1.0, a fresh cache falls back to builtin.
                string moved = Path.Combine(temp, "source-moved");
                Directory.Move(source, moved);
                var afterMove = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                afterMove.EnsureInitialized();
                GbtPackSyncResult r6 = afterMove.SyncConfiguredAndApply(PackTestSyncTimeout, System.Threading.CancellationToken.None);
                c.Check(!r6.Succeeded && IsPackTest(afterMove.Current, 1, 1, 0) && afterMove.ActiveSourceKind == GbtPackSyncResult.SourceCache,
                    "PACK-06 moved source: existing cache still serves 1.1.0", DescribeSync(r6) + " kind=" + afterMove.ActiveSourceKind);
                var freshRuntime = new GbtPackRuntime(new GbtPackCache(Path.Combine(temp, "cache-fresh")));
                GbtPackSyncResult r6b = freshRuntime.BindAndSyncSource(source, PackTestSyncTimeout, System.Threading.CancellationToken.None);
                c.Check(!r6b.Succeeded && freshRuntime.Current.IsBuiltin && freshRuntime.ActiveSourceKind == GbtPackSyncResult.SourceBuiltin,
                    "PACK-06 moved source + fresh cache falls back to builtin-gb", DescribeSync(r6b) + " kind=" + freshRuntime.ActiveSourceKind);

                // PACK-07: CAD application inside an external scope on a side database.
                CheckExternalPackInCad(c, runtime.Current);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
                catch (IOException ex) { c.Lines.Add("INFO PACK temp cleanup failed: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { c.Lines.Add("INFO PACK temp cleanup failed: " + ex.Message); }
            }

            // PACK-08: after every scope, builtin-gb is back.
            CheckBuiltinPackBaseline(c, "PACK-08");
        }

        private static void CheckBuiltinPackBaseline(Ctx c, string label)
        {
            GbtStandardPack effective = GbtPackRuntime.EffectivePack;
            c.Check(effective.IsBuiltin && effective.Manifest.Id == GbtStandardPack.BuiltinId, label + " effective pack is builtin-gb",
                effective.Manifest.Id);
            DisciplineSpec[] disciplines = GbtCatalog.GetActiveDisciplines();
            c.Check(disciplines.Length == 30, label + " 30 disciplines", "count=" + disciplines.Length);

            var addOns = new List<string>(effective.GetDisciplinesWithAddOns());
            string plain = null;
            foreach (DisciplineSpec d in disciplines)
                if (!addOns.Contains(d.Name)) { plain = d.Name; break; }
            int common = GbtLayerCatalog.GetCommonLayers().Count;
            int mech = GbtLayerCatalog.GetLayers("机械").Count;
            int plainCount = plain == null ? -1 : GbtLayerCatalog.GetLayers(plain).Count;
            c.Check(common == 8 && mech == 10 && plainCount == 8, label + " layers: 8 common, 机械 10, no-add-on discipline 8",
                "common=" + common + " 机械=" + mech + " " + (plain ?? "?") + "=" + plainCount);

            int total = 0, mismatches = 0;
            string first = null;
            foreach (DisciplineSpec d in disciplines)
            {
                foreach (PaperSpec p in GbtCatalog.GetActivePapers())
                {
                    total++;
                    DimPreset a = GbtCatalog.GetDimPreset(d, p, 1);
                    DimPreset b = GbtCatalog.GetBuiltinDimPreset(d, p, 1);
                    bool same = Near(a.TextHeight, b.TextHeight) && Near(a.ArrowSize, b.ArrowSize) && Near(a.ExtendBeyond, b.ExtendBeyond) &&
                                Near(a.OffsetFromOrigin, b.OffsetFromOrigin) && Near(a.TextGap, b.TextGap) && Near(a.TickSize, b.TickSize) &&
                                a.Decimals == b.Decimals;
                    if (!same)
                    {
                        mismatches++;
                        if (first == null) first = d.Name + "/" + p.Name;
                    }
                }
            }
            c.Check(total == 150 && mismatches == 0, label + " dim presets equal the builtin formula",
                "checked=" + total + " mismatches=" + mismatches + (first == null ? "" : " first=" + first));
        }

        private static void CheckExternalPackInCad(Ctx c, GbtStandardPack external)
        {
            if (!c.Check(IsPackTest(external, 1, 1, 0), "PACK-07 precondition: synced 1.1.0 pack available", DescribePack(external))) return;
            using (GbtPackRuntime.UsePackScope(external))
            {
                WithSideDb(delegate(Database db)
                {
                    DisciplineSpec yb = external.GetDiscipline(PackTestDiscipline);
                    PaperSpec a0 = GbtCatalog.GetPaper("A0");
                    DimPreset expected = GbtCatalog.GetDimPreset(yb, a0, 1);
                    DimPreset baseline = GbtCatalog.GetBuiltinDimPreset(yb, a0, 1);
                    int papers = GbtCatalog.GetActivePapers().Length;
                    string styleName = "GBT-" + PackTestDiscipline + "-" + a0.Name;

                    GbtLayerInitResult layers = null;
                    int created = 0, skipped = 0;
                    Inspect(db, delegate(Transaction tr)
                    {
                        layers = GbtCadStyles.InitializeLayers(tr, db, PackTestDiscipline, "acadiso.lin");
                        created = GbtDrawing.BuildAllDimStyles(tr, db, out skipped, false);
                    });
                    c.Lines.Add("INFO PACK-07 layers " + LayerResultText(layers) + " dimstyles created=" + created + " skipped=" + skipped);

                    Inspect(db, delegate(Transaction tr)
                    {
                        ObjectId lid = Id(tr, db.LayerTableId, PackTestBeamLayer);
                        LayerTableRecord l = lid.IsNull ? null : (LayerTableRecord)tr.GetObject(lid, OpenMode.ForRead);
                        c.Check(l != null && l.Color.ColorIndex == 3, "PACK-07 layer YB-结构主梁 committed with ACI 3",
                            l == null ? "missing" : "ACI=" + l.Color.ColorIndex);

                        DimStyleTableRecord r = Style(tr, db, styleName);
                        c.Check(r != null && r.Dimtih && r.Dimtoh && Near(r.Dimtxt, expected.TextHeight) &&
                                !Near(expected.TextHeight, baseline.TextHeight) && !r.Dimtxsty.IsNull,
                            "PACK-07 " + styleName + " scaled text height, DIMTIH/DIMTOH 1",
                            r == null ? "missing" : "Dimtxt=" + F(r.Dimtxt) + " expected=" + F(expected.TextHeight) + " builtin=" +
                            F(baseline.TextHeight) + " Dimtih=" + r.Dimtih + " Dimtoh=" + r.Dimtoh);
                        c.Check(created == papers && skipped == 0 && Style(tr, db, "GBT-机械-A0") == null,
                            "PACK-07 GBTBUILD builds only the external pack's disciplines",
                            "created=" + created + " expected=" + papers + " skipped=" + skipped);
                    });
                });
            }
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private static bool IsPackTest(GbtStandardPack pack, int major, int minor, int build)
        {
            return pack != null && !pack.IsBuiltin && pack.Manifest.Id == PackTestId && pack.Manifest.Version == new Version(major, minor, build);
        }

        private static string DescribePack(GbtStandardPack pack)
        {
            return pack == null ? "null" : pack.Manifest.Id + " " + pack.Manifest.Version;
        }

        private static string DescribeSync(GbtPackSyncResult r)
        {
            return "status=" + r.Status + " copied=" + r.CopiedFiles + " reused=" + r.ReusedFiles + " pack=" + DescribePack(r.Pack) +
                   (string.IsNullOrEmpty(r.Error) ? "" : " error=" + r.Error);
        }

        private static GbtLayerSpec FindLayerSpec(List<GbtLayerSpec> layers, string name)
        {
            return layers == null ? null : layers.Find(delegate(GbtLayerSpec x) { return x.Name == name; });
        }

        private static string JsonQuote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string PackTestLayer(string name, int aci, int lineWeight)
        {
            return "{\"name\":" + JsonQuote(name) + ",\"aci\":" + aci.ToString(Inv) + ",\"linetype\":\"Continuous\",\"lineWeightHundredthsMm\":" +
                   lineWeight.ToString(Inv) + ",\"isPlottable\":true}";
        }

        private static string PackTestLayers(int beamAci)
        {
            return "{\"common\":[" + PackTestLayer("YB-粗实线", 7, 50) + "],\"groups\":[{\"discipline\":" + JsonQuote(PackTestDiscipline) +
                   ",\"layers\":[" + PackTestLayer(PackTestBeamLayer, beamAci, 50) + "]}]}";
        }

        private static void WritePackTestSource(string root, string version, int beamAci)
        {
            Directory.CreateDirectory(root);
            var fields = new List<string>();
            for (int i = 1; i <= GbtCatalog.FieldCount; i++) fields.Add(JsonQuote(PackTestDiscipline + "字段" + i.ToString(Inv)));
            WritePackTestFile(root, "disciplines.json", "{\"items\":[{\"name\":" + JsonQuote(PackTestDiscipline) + ",\"code\":\"YBJG\",\"fields\":[" +
                string.Join(",", fields.ToArray()) + "],\"decimals\":0,\"textFactor\":1,\"useSlashTicks\":true}]}");
            WritePackTestFile(root, "layers.json", PackTestLayers(beamAci));
            WritePackTestFile(root, "styles.json", "{\"text\":{\"fontMode\":\"TTF\",\"ttfFontFile\":\"simfang.ttf\",\"shxFontFile\":\"gbenor.shx\"," +
                "\"bigFontFile\":\"gbcbig.shx\"},\"dimension\":{\"textHeightScale\":" + PackTestTextHeightScale.ToString(Inv) + ",\"arrowScale\":1,\"tickScale\":0.5}}");
            WritePackTestFile(root, "titleblocks.json", "{\"items\":[]}");
            WritePackTestFile(root, "checks.json", "{\"items\":[{\"id\":\"layer-standard\",\"severity\":\"warning\",\"enabled\":true}]}");
            WritePackTestManifest(root, version);
        }

        private static void WritePackTestManifest(string root, string version)
        {
            WritePackTestManifest(root, version, null);
        }

        private static void WritePackTestManifest(string root, string version, IEnumerable<string> extraRelativeFiles)
        {
            var files = new List<string>();
            foreach (string f in PackTestCoreFiles)
                files.Add("{\"path\":" + JsonQuote(f) + ",\"sha256\":" + JsonQuote(GbtPackLoader.ComputeSha256(Path.Combine(root, f))) + "}");
            if (extraRelativeFiles != null)
                foreach (string rel in extraRelativeFiles)
                    files.Add("{\"path\":" + JsonQuote(rel) + ",\"sha256\":" + JsonQuote(GbtPackLoader.ComputeSha256(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)))) + "}");
            WritePackTestFile(root, "manifest.json", "{\"schemaVersion\":1,\"id\":" + JsonQuote(PackTestId) +
                ",\"name\":\"GBTSELFTEST 临时院标\",\"version\":" + JsonQuote(version) + ",\"minPluginVersion\":\"1.5.0\",\"defaultDiscipline\":" +
                JsonQuote(PackTestDiscipline) + ",\"disciplines\":[" + JsonQuote(PackTestDiscipline) + "],\"files\":[" + string.Join(",", files.ToArray()) + "]}");
        }

        private static void WritePackTestFile(string root, string name, string json)
        {
            File.WriteAllText(Path.Combine(root, name), json, new UTF8Encoding(false));
        }
    }
}
