using System;
using System.Collections.Generic;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using Bricscad.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public static partial class GbtSelfTest
    {
        private const string S12Discipline = "院标结构";
        private const string S12PackId = "s12-ext";
        private const string S12Style = "GBT-院标结构-A3";
        private const string S12MarkStyle = "S12-MARK";
        private const string S12LockedLayer = "S12-LOCKED";

        // 12) Headless UI isolation and pack-driven restyle through the shared command entry points. Packs are built
        // in memory; the user's pack cache, settings file and registry are never touched.
        private static void CheckModernUiAndRestyle(Ctx c, Document doc)
        {
            bool headless = GbtMappingWizardCore.IsHeadlessHost();
            CheckHeadlessDetection(c, headless);
            CheckHeadlessCommands(c, doc, headless);
            CheckColorTheme(c);
            CheckPackRestyle(c, doc);
        }

        private static void CheckHeadlessDetection(Ctx c, bool headless)
        {
            string process = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            bool console = string.Equals(process, "accoreconsole", StringComparison.OrdinalIgnoreCase);
            c.Check(!console || headless, "12A accoreconsole is detected as headless", "process=" + process + " headless=" + headless);
            if (headless) c.Check(!GbtExtensionApp.IsDesktopUiActive, "12A desktop UI not started in a headless host", null);
            else c.Lines.Add("INFO 12A desktop mode, process=" + process);
        }

        private static void CheckHeadlessCommands(Ctx c, Document doc, bool headless)
        {
            if (!headless)
            {
                c.Lines.Add("INFO 12B desktop mode: UI command calls skipped");
                return;
            }

            Database db = doc.Database;
            var commands = new Action[]
            {
                GbtCommands.GbtPanel, GbtCommands.GbtRibbon, GbtCommands.GbtUiAction, GbtCommands.GbtOpen,
                GbtCommands.MapLegacyFrame, GbtCommands.InsertPackResource, GbtCommands.GbtRestyle,
            };
            foreach (Action command in commands)
            {
                string before = DrawingCounts(db), error = null;
                try
                {
                    doc.Editor.SetImpliedSelection(new ObjectId[0]);
                    command();
                }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                string after = DrawingCounts(db);
                c.Check(error == null && before == after && !GbtExtensionApp.IsDesktopUiActive,
                    "12B " + command.Method.Name + " headless call changes nothing", error ?? after);
            }

            GbtRestylePlan plan = S12Plan(GbtPackRuntime.EffectivePack, MakeSettings("通用", "A3", 1, false), null);
            doc.Editor.SetImpliedSelection(new ObjectId[0]);
            GbtRestyleResult result;
            bool ran = GbtCommands.RunRestyleSelection(doc, plan, true, out result);
            c.Check(!ran && result == null, "12B prompting restyle without pickfirst returns false when headless", "ran=" + ran);
        }

        private static void CheckColorTheme(Ctx c)
        {
#if AUTOCAD
            try
            {
                object raw = AcadApp.GetSystemVariable("COLORTHEME");
                GbtColorTheme expected = Convert.ToInt32(raw, Inv) == 1 ? GbtColorTheme.Light : GbtColorTheme.Dark;
                c.Check(GbtThemeModel.ParseColorTheme(raw) == expected, "12C live COLORTHEME parses",
                    "raw=" + raw + " theme=" + expected);
            }
            catch (Exception ex) { c.Check(false, "12C live COLORTHEME read", ex.GetType().Name + ": " + ex.Message); }
#endif
            c.Check(GbtThemeModel.ParseColorTheme((short)0) == GbtColorTheme.Dark &&
                    GbtThemeModel.ParseColorTheme((short)1) == GbtColorTheme.Light,
                "12C COLORTHEME 0 is Dark and 1 is Light", null);
            c.Check(GbtThemeModel.ParseColorTheme(null) == GbtColorTheme.Dark &&
                    GbtThemeModel.ParseColorTheme("invalid") == GbtColorTheme.Dark &&
                    GbtThemeModel.ParseColorTheme(99) == GbtColorTheme.Dark,
                "12C unrecognised COLORTHEME values are Dark", null);
        }

        private static void CheckPackRestyle(Ctx c, Document doc)
        {
            Database db = doc.Database;
            string target = GbtRestylePlan.DimLayerName;
            GbtSettings seed = MakeSettings("结构", "A3", 1, false);
            GbtStandardPack external = S12Pack(S12PackId, S12Discipline, "simsun.ttc", target);

            ObjectId previousLayer = db.Clayer;
            bool wasLocked = false, wasFrozen = false, wasOff = false;
            Inspect(db, delegate(Transaction tr)
            {
                ObjectId id = Id(tr, db.LayerTableId, target);
                if (id.IsNull) return;
                var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                wasLocked = layer.IsLocked;
                wasFrozen = layer.IsFrozen;
                wasOff = layer.IsOff;
            });

            try
            {
                db.Clayer = db.LayerZero; // a current layer cannot be frozen
                SetLayerState(db, target, false, false, false);
                using (GbtPackRuntime.UsePackScope(external))
                {
                    ObjectId mark, locked;
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        var styles = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForWrite);
                        var style = new DimStyleTableRecord { Name = S12MarkStyle, Dimtxt = 1.1 };
                        mark = styles.Add(style);
                        tr.AddNewlyCreatedDBObject(style, true);

                        var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                        var layer = new LayerTableRecord { Name = S12LockedLayer };
                        layers.Add(layer);
                        tr.AddNewlyCreatedDBObject(layer, true);
                        locked = AddMarkedDim(tr, ModelSpaceId(tr, db), mark, 0, S12LockedLayer);
                        layer.IsLocked = true;
                        tr.Commit();
                    }

                    GbtRestylePlan plan = CheckPackPlanAndStyle(c, doc, external, seed, mark);
                    CheckLayerProtection(c, doc, plan, seed, mark, locked);
                    CheckStyleBackoffAndScope(c, doc, plan, mark);
                    CheckIdempotenceAndRollback(c, doc, plan, seed, mark, locked);
                }
            }
            finally
            {
                doc.Editor.SetImpliedSelection(new ObjectId[0]);
                SetLayerState(db, target, wasLocked, wasFrozen, wasOff);
                db.Clayer = previousLayer;
            }
        }

        // 12D: the pack's rules win over the raw settings; an unsupported discipline is rejected.
        private static GbtRestylePlan CheckPackPlanAndStyle(Ctx c, Document doc, GbtStandardPack external,
            GbtSettings seed, ObjectId mark)
        {
            Database db = doc.Database;
            string before = DrawingCounts(db);
            GbtRestylePlan rejected;
            string error;
            bool accepted = GbtRestylePlan.TryBuild(external, S12Raw(seed, "不存在专业"), null, out rejected, out error);
            c.Check(!accepted && rejected == null && !string.IsNullOrEmpty(error) && DrawingCounts(db) == before,
                "12D unsupported discipline is rejected without writes", error);

            GbtRestylePlan plan = S12Plan(external, S12Raw(seed, S12Discipline), null);
            c.Check(Near(plan.Settings.DimTextHeight, 5.2) && plan.Settings.DimDecimals == 3,
                "12D pack preset overrides raw text height 2.5 / 1 decimal",
                "Dimtxt=" + F(plan.Settings.DimTextHeight) + " Dimdec=" + plan.Settings.DimDecimals);

            ObjectId dim = AddModelDim(db, mark, 60, "0");
            GbtRestyleResult result = RestylePicked(doc, plan, dim);
            c.Check(result != null && result.ChangedCount == 1 && DimIs(db, dim, S12Style, GbtRestylePlan.DimLayerName),
                "12D restyle applies " + S12Style, Describe(result));
            CheckS12Style(c, db, plan, S12Style, "12D committed pack dimstyle and text style");
            return plan;
        }

        // 12E: unlocked dimensions migrate; locked sources and unavailable targets are left alone; no layer is guessed.
        private static void CheckLayerProtection(Ctx c, Document doc, GbtRestylePlan plan, GbtSettings seed,
            ObjectId mark, ObjectId locked)
        {
            Database db = doc.Database;
            string target = GbtRestylePlan.DimLayerName;
            ObjectId open = AddModelDim(db, mark, 120, "0");
            GbtRestyleResult result = RestylePicked(doc, plan, open, locked);
            c.Check(result != null && result.ChangedCount == 1 && result.LayerMigratedCount == 1 &&
                    DimIs(db, open, S12Style, target), "12E layer 0 dimension migrates to " + target, Describe(result));
            c.Check(result != null && result.SkippedLockedCount == 1 && DimIs(db, locked, S12MarkStyle, S12LockedLayer),
                "12E locked source dimension keeps style and layer", Describe(result));

            foreach (bool freeze in new[] { false, true })
            {
                ObjectId dim = AddModelDim(db, mark, freeze ? 240 : 180, "0");
                SetLayerState(db, target, !freeze, freeze, false);
                result = RestylePicked(doc, plan, dim);
                bool kept = Read(db, delegate(Transaction tr)
                {
                    var layer = (LayerTableRecord)tr.GetObject(Id(tr, db.LayerTableId, target), OpenMode.ForRead);
                    return layer.IsLocked == !freeze && layer.IsFrozen == freeze;
                });
                c.Check(result != null && result.SkippedTargetLayerUnavailable && result.ChangedCount == 1 &&
                        DimIs(db, dim, S12Style, "0") && kept,
                    "12E " + (freeze ? "frozen" : "locked") + " target layer is not used or changed", Describe(result));
                SetLayerState(db, target, false, false, false);
            }

            const string enterprise = "企业-尺寸";
            GbtStandardPack pack = S12Pack("s12-nolayer", S12Discipline, "simsun.ttc", enterprise);
            bool hadEnterprise = HasLayer(db, enterprise);
            using (GbtPackRuntime.UsePackScope(pack))
            {
                GbtRestylePlan noLayer = S12Plan(pack, S12Raw(seed, S12Discipline), null);
                ObjectId dim = AddModelDim(db, mark, 300, "0");
                result = RestylePicked(doc, noLayer, dim);
                c.Check(noLayer.TargetLayer == null && result != null && result.ChangedCount == 1 &&
                        DimIs(db, dim, S12Style, "0") && !hadEnterprise && !HasLayer(db, enterprise),
                    "12E pack without " + target + " keeps layers and creates none", Describe(result));
            }
        }

        // 12F: a customized same-named style is preserved. 12G: selection and all-layout scope.
        private static void CheckStyleBackoffAndScope(Ctx c, Document doc, GbtRestylePlan plan, ObjectId mark)
        {
            Database db = doc.Database;
            string backoff = GbtRestylePlan.BuildBackoffStyleName(S12Style, S12PackId, 1);
            ObjectId current = db.Dimstyle;
            Inspect(db, delegate(Transaction tr)
            {
                DimStyleTableRecord custom = Style(tr, db, S12Style, OpenMode.ForWrite);
                custom.Dimtxt = 9.9;
                custom.Dimdec = 0;
            });
            ObjectId dim = AddModelDim(db, mark, 360, "0");
            GbtRestyleResult result = RestylePicked(doc, plan, dim);
            bool preserved = Read(db, delegate(Transaction tr)
            {
                DimStyleTableRecord custom = Style(tr, db, S12Style);
                return Near(custom.Dimtxt, 9.9) && custom.Dimdec == 0;
            });
            c.Check(preserved && db.Dimstyle == current, "12F customized style and current dimstyle are preserved", null);
            c.Check(result != null && result.StyleConflictBackedOff && result.StyleName == backoff &&
                    DimIs(db, dim, backoff, GbtRestylePlan.DimLayerName), "12F restyle backs off to " + backoff, Describe(result));
            CheckS12Style(c, db, plan, backoff, "12F backoff dimstyle carries the pack rules");

            // P0-01 regression: same-named style matching all other fields except DIMLFAC=1000 must back off (never reuse).
            const string lfacDisc = "院标比例因子";
            string lfacBase = "GBT-" + lfacDisc + "-A3";
            string lfacBackoff = GbtRestylePlan.BuildBackoffStyleName(lfacBase, "s12-lfac", 1);
            GbtStandardPack lfacPack = S12Pack("s12-lfac", lfacDisc, "simhei.ttf", GbtRestylePlan.DimLayerName);
            using (GbtPackRuntime.UsePackScope(lfacPack))
            {
                GbtRestylePlan lfacPlan = S12Plan(lfacPack, S12Raw(plan.Settings, lfacDisc), null);
                Inspect(db, delegate(Transaction tr)
                {
                    string createdName;
                    ObjectId id = GbtDrawing.ApplyDimStyle(tr, db, lfacPlan.Settings.Clone(), out createdName);
                    var rec = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                    rec.Dimlfac = 1000.0;
                });
                ObjectId lfacDim = AddModelDim(db, mark, 390, "0");
                GbtRestyleResult lfacRes = RestylePicked(doc, lfacPlan, lfacDim);
                bool lfacOk = Read(db, delegate(Transaction tr)
                {
                    DimStyleTableRecord orig = Style(tr, db, lfacBase);
                    DimStyleTableRecord back = Style(tr, db, lfacBackoff);
                    return orig != null && Near(orig.Dimlfac, 1000.0) &&
                        back != null && Near(back.Dimlfac, 1.0);
                });
                c.Check(lfacRes != null && lfacRes.StyleConflictBackedOff && lfacRes.StyleName == lfacBackoff &&
                        DimIs(db, lfacDim, lfacBackoff, GbtRestylePlan.DimLayerName) && lfacOk && db.Dimstyle == current,
                    "12F DIMLFAC=1000 mismatch backs off and preserves user style", Describe(lfacRes));
            }

            ObjectId d1, d2, paperDim, blockDim, lineId, textId;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                PaperLayoutInfo paper = FirstPaperLayout(tr, db);
                if (paper == null) throw new InvalidOperationException("No paper layout for 12G.");
                ObjectId model = ModelSpaceId(tr, db);
                d1 = AddMarkedDim(tr, model, mark, 420, "0");
                d2 = AddMarkedDim(tr, model, mark, 480, "0");
                paperDim = AddMarkedDim(tr, paper.BlockId, mark, 0, "0");
                blockDim = AddMarkedDim(tr, CreateBlock(tr, db, "S12_USER_BLK"), mark, 0, "0");
                var line = new Line(new Point3d(0, -440, 0), new Point3d(40, -440, 0)) { Layer = "0" };
                var text = new DBText { Position = new Point3d(0, -460, 0), Height = 3.5, TextString = "S12 text", Layer = "0" };
                Append(tr, model, line);
                Append(tr, model, text);
                lineId = line.ObjectId;
                textId = text.ObjectId;
                tr.Commit();
            }

            result = RestylePicked(doc, plan, d1);
            c.Check(result != null && result.ChangedCount == 1 && DimIs(db, d1, backoff, GbtRestylePlan.DimLayerName) &&
                    DimIs(db, d2, S12MarkStyle, "0") && DimIs(db, paperDim, S12MarkStyle, "0"),
                "12G pickfirst restyle changes only the picked dimension", Describe(result));

            doc.Editor.SetImpliedSelection(new ObjectId[0]);
            bool ran = GbtCommands.RunRestyleSelection(doc, plan, false, out result);
            c.Check(!ran && result == null, "12G cleared pickfirst selects nothing", "ran=" + ran);

            GbtCommands.RunRestyleAll(doc, plan, out result);
            c.Check(DimIs(db, d1, backoff, GbtRestylePlan.DimLayerName) && DimIs(db, d2, backoff, GbtRestylePlan.DimLayerName) &&
                    DimIs(db, paperDim, backoff, GbtRestylePlan.DimLayerName),
                "12G restyle-all reaches model and paper space", Describe(result));
            bool others = Read(db, delegate(Transaction tr)
            {
                var line = (Line)tr.GetObject(lineId, OpenMode.ForRead);
                var text = (DBText)tr.GetObject(textId, OpenMode.ForRead);
                return line.Layer == "0" && text.Layer == "0" && text.TextString == "S12 text";
            });
            c.Check(others && DimIs(db, blockDim, S12MarkStyle, "0"),
                "12G restyle-all leaves line, text and block-definition dimension alone", null);
        }

        // 12H: rerun adds nothing; a zero-target run writes nothing; a failing run is rolled back completely.
        private static void CheckIdempotenceAndRollback(Ctx c, Document doc, GbtRestylePlan plan, GbtSettings seed,
            ObjectId mark, ObjectId locked)
        {
            Database db = doc.Database;
            string before = DrawingCounts(db);
            GbtRestyleResult result;
            GbtCommands.RunRestyleAll(doc, plan, out result);
            c.Check(result.ChangedCount > 0 && DrawingCounts(db) == before, "12H rerun adds no styles or layers",
                Describe(result) + " " + before + " -> " + DrawingCounts(db));

            const string zeroName = "院标零目标";
            GbtStandardPack zero = S12Pack("s12-zero", zeroName, "simhei.ttf", "S12-ZERO-DIM");
            using (GbtPackRuntime.UsePackScope(zero))
            {
                GbtRestylePlan zeroPlan = S12Plan(zero, S12Raw(seed, zeroName), "S12-ZERO-DIM");
                before = DrawingCounts(db);
                result = RestylePicked(doc, zeroPlan, locked);
                c.Check(result != null && result.ChangedCount == 0 && result.SkippedLockedCount == 1 &&
                        DrawingCounts(db) == before && !HasLayer(db, "S12-ZERO-DIM") &&
                        DimIs(db, locked, S12MarkStyle, S12LockedLayer),
                    "12H locked-only selection writes nothing", Describe(result) + " " + DrawingCounts(db));
            }

            // Font resolution falls back instead of throwing, so an invalid layer name forces the mid-transaction failure.
            const string rollbackName = "院标回滚", badLayer = "S12<BAD";
            GbtStandardPack rollback = S12Pack("s12-rollback", rollbackName, "simhei.ttf", badLayer);
            using (GbtPackRuntime.UsePackScope(rollback))
            {
                GbtRestylePlan badPlan = S12Plan(rollback, S12Raw(seed, rollbackName), badLayer);
                ObjectId dim = AddModelDim(db, mark, 540, "0");
                before = DrawingCounts(db);
                string thrown = null;
                try { RestylePicked(doc, badPlan, dim); }
                catch (Exception ex) { thrown = ex.GetType().Name + ": " + ex.Message; }
                bool absent = Read(db, delegate(Transaction tr)
                {
                    return Id(tr, db.DimStyleTableId, "GBT-" + rollbackName + "-A3").IsNull;
                });
                c.Check(thrown != null && absent && DrawingCounts(db) == before && DimIs(db, dim, S12MarkStyle, "0"),
                    "12H failed restyle is rolled back", (thrown ?? "no exception") + " " + DrawingCounts(db));
            }
        }

        // Text 5.2, arrow 4.0, 3 decimals on A3; one discipline and one layer.
        private static GbtStandardPack S12Pack(string id, string discipline, string ttf, string layer)
        {
            var manifest = new GbtPackManifest(1, id, "自检洗图包 " + id, new Version(1, 0, 0),
                GbtStandardPack.CurrentPluginVersion, discipline, new[] { discipline }, null);
            var text = new GbtPackTextStyleSpec(GbtValidation.FontModeTtf, ttf, GbtValidation.DefaultShxFontFile,
                GbtValidation.DefaultBigFontFile);
            var dim = new GbtPackDimStyleSpec(5.2 / 2.8, 4.0 / 5.2, null, null, null, null, 3);
            var spec = new DisciplineSpec
            {
                Name = discipline, Code = "S12", Fields = GbtCatalog.GetBuiltinDisciplines()[0].Fields,
                Decimals = 1, TextFactor = 1,
            };
            var spot = new GbtLayerSpec
            {
                Name = layer, Aci = 4, Linetype = GbtLayerCatalog.Continuous, LineWeightHundredthsMm = 25, IsPlottable = true,
            };
            return new GbtStandardPack(manifest, false, text, dim, new[] { spec }, new[] { spot }, null,
                GbtCatalog.Papers, GbtCatalog.FramePapers, GbtCatalog.RecommendedScales, null, null);
        }

        private static GbtSettings S12Raw(GbtSettings seed, string discipline)
        {
            GbtSettings raw = seed.Clone();
            raw.Discipline = discipline;
            raw.DimTextHeight = 2.5;
            raw.DimDecimals = 1;
            return raw;
        }

        private static GbtRestylePlan S12Plan(GbtStandardPack pack, GbtSettings raw, string layer)
        {
            GbtRestylePlan plan;
            string error;
            if (!GbtRestylePlan.TryBuild(pack, raw, layer, out plan, out error)) throw new InvalidOperationException(error);
            return plan;
        }

        private static GbtRestyleResult RestylePicked(Document doc, GbtRestylePlan plan, params ObjectId[] ids)
        {
            doc.Editor.SetImpliedSelection(ids);
            GbtRestyleResult result;
            return GbtCommands.RunRestyleSelection(doc, plan, false, out result) ? result : null;
        }

        private static string Describe(GbtRestyleResult r)
        {
            return r == null ? "nothing selected" : "style=" + r.StyleName + " changed=" + r.ChangedCount +
                " migrated=" + r.LayerMigratedCount + " skippedLocked=" + r.SkippedLockedCount +
                " targetUnavailable=" + r.SkippedTargetLayerUnavailable;
        }

        private static ObjectId AddMarkedDim(Transaction tr, ObjectId spaceId, ObjectId styleId, double x, string layer)
        {
            var dim = new RotatedDimension(0, new Point3d(x, -400, 0), new Point3d(x + 40, -400, 0),
                new Point3d(x + 20, -390, 0), "", styleId) { Layer = layer };
            Append(tr, spaceId, dim);
            return dim.ObjectId;
        }

        private static ObjectId AddModelDim(Database db, ObjectId styleId, double x, string layer)
        {
            return Read(db, delegate(Transaction tr) { return AddMarkedDim(tr, ModelSpaceId(tr, db), styleId, x, layer); });
        }

        private static bool DimIs(Database db, ObjectId dimId, string styleName, string layer)
        {
            return Read(db, delegate(Transaction tr)
            {
                var dim = (Dimension)tr.GetObject(dimId, OpenMode.ForRead);
                return dim.DimensionStyle == Id(tr, db.DimStyleTableId, styleName) && dim.Layer == layer;
            });
        }

        private static void CheckS12Style(Ctx c, Database db, GbtRestylePlan plan, string styleName, string label)
        {
            GbtResolvedFont font = GbtFontSelection.Resolve(plan.Settings,
                delegate(string f) { return GbtCadStyles.IsTtfAvailable(db, f); },
                delegate(string f) { return GbtCadStyles.IsShxAvailable(db, f); });
            Inspect(db, delegate(Transaction tr)
            {
                DimStyleTableRecord r = Style(tr, db, styleName);
                TextStyleTableRecord text = r == null || r.Dimtxsty.IsNull ? null
                    : tr.GetObject(r.Dimtxsty, OpenMode.ForRead) as TextStyleTableRecord;
                c.Check(r != null && Near(r.Dimtxt, 5.2) && Near(r.Dimasz, 4.0) && r.Dimdec == 3 && r.Dimtih && r.Dimtoh &&
                        text != null && GbtCadStyles.TextStyleMatches(text, font), label,
                    r == null ? "missing" : "Dimtxt=" + F(r.Dimtxt) + " Dimasz=" + F(r.Dimasz) + " Dimdec=" + r.Dimdec +
                    " Dimtih=" + r.Dimtih + " Dimtoh=" + r.Dimtoh + " font=" + (text == null ? "none" : text.FileName));
            });
        }

        private static bool HasLayer(Database db, string name)
        {
            return Read(db, delegate(Transaction tr)
            {
                // Enumerated by name: SymbolTable.Has rejects names containing invalid characters.
                foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
                    if (string.Equals(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name, name,
                        StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            });
        }

        private static void SetLayerState(Database db, string name, bool locked, bool frozen, bool off)
        {
            Inspect(db, delegate(Transaction tr)
            {
                ObjectId id = Id(tr, db.LayerTableId, name);
                if (id.IsNull) return;
                var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                layer.IsLocked = locked;
                if (db.Clayer != id) layer.IsFrozen = frozen;
                layer.IsOff = off;
            });
        }

        private static string DrawingCounts(Database db)
        {
            return Read(db, delegate(Transaction tr)
            {
                return "model=" + CountIds(tr, ModelSpaceId(tr, db)) + " dimstyles=" + CountDimStyles(tr, db) +
                    " textstyles=" + CountRecords(tr, db.TextStyleTableId) + " layers=" + CountRecords(tr, db.LayerTableId);
            });
        }

        private static int CountRecords(Transaction tr, ObjectId tableId)
        {
            int n = 0;
            foreach (ObjectId id in (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead)) n++;
            return n;
        }
    }
}
