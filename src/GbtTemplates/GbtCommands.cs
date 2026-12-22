using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Exception = System.Exception;

#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using Teigha.Runtime;
using AcadApp = Bricscad.ApplicationServices.Application;
#endif

[assembly: CommandClass(typeof(GbtTemplates.GbtCommands))]
[assembly: ExtensionApplication(typeof(GbtTemplates.GbtPlugin))]

namespace GbtTemplates
{
    public sealed class GbtPlugin : IExtensionApplication
    {
        public void Initialize()
        {
            string location = "";
            string stamp = "";
            try
            {
                location = typeof(GbtPlugin).Assembly.Location;
                stamp = System.IO.File.GetLastWriteTime(location).ToString("yyyy-MM-dd HH:mm:ss.fff");
            }
            catch { }
            GbtLog.Info("GBTools initialized. " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                " file=" + location + " modified=" + stamp);
        }

        public void Terminate()
        {
            GbtLog.Info("GBTools terminated.");
        }
    }

    public static class GbtCommands
    {
        private static Document ActiveDocument
        {
            get { return AcadApp.DocumentManager.MdiActiveDocument; }
        }

        private static void Message(Document doc, string text)
        {
            try { if (doc != null) doc.Editor.WriteMessage("\n[GBTools] " + text); } catch { }
        }

        private static void ShowForm(string initialTab)
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                // Dialog edits are drafts: nothing is persisted until the drawing action has succeeded.
                GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
                GbtSettings initial;
                if (loaded.Success) initial = loaded.Value.LastUiSettings.Clone();
                else
                {
                    GbtLog.Warn(loaded.Error);
                    Message(doc, "警告：读取上次设置失败（原文件已保留）：" + loaded.Error);
                    initial = GbtSettings.CreateDefault();
                }
                GbtSettings result;
                GbtAction action;
                Dictionary<string, string> symbolValues;
                bool continuous, autoIncrement;
                using (var form = new GbtForm(initial, initialTab))
                {
                    if (form.ShowDialog() != DialogResult.OK) return;
                    result = form.ResultSettings;
                    action = form.ResultAction;
                    symbolValues = form.ResultSymbolValues;
                    continuous = form.ResultContinuous;
                    autoIncrement = form.ResultAutoIncrement;
                }
                if (result == null) return;
                result.Normalize();
                if (action == GbtAction.InsertSymbol)
                {
                    RunSymbolInsertion(doc, result, symbolValues, continuous, autoIncrement);
                    return;
                }

                Point3d point = Point3d.Origin;
                if (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll || action == GbtAction.InsertSymbol)
                {
                    string prompt = action == GbtAction.InsertSymbol
                        ? "请在图纸上单击符号插入点"
                        : "请单击图框左下角";
                    if (!GbtActions.TryPromptPoint(doc, prompt, Point3d.Origin, out point)) return;
                }

                string message = GbtActions.Execute(doc, action, result, point);
                Message(doc, message);
                CommitState(doc, action, result);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// One transaction per click. Values advance only after a committed insertion; Enter/Esc ends the loop and
        /// keeps every committed instance. State is persisted once, after the first successful insertion.
        /// </summary>
        private static void RunSymbolInsertion(Document doc, GbtSettings settings, IReadOnlyDictionary<string, string> symbolValues,
            bool continuous, bool autoIncrement)
        {
            SymbolSpec sym = GbtCatalog.GetSymbol(settings.LastSymbol);
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(sym.Key);
            Dictionary<string, string> current = GbtSequence.CreateValues(def, symbolValues);
            string preview;
            if (continuous && autoIncrement && HasIncrementableSlot(def) && !GbtSequence.CanIncrementAny(def, current, out preview))
                Message(doc, "提示：当前编号格式不支持自动递增，连续插入将保持原值。");

            int committed = 0;
            while (true)
            {
                string prompt = "请单击符号【" + sym.Name + "】插入点";
                string summary = FormatValueSummary(def, current);
                if (summary.Length > 0) prompt += " [" + summary + "]";
                Point3d point;
                if (!GbtActions.TryPromptSymbolPoint(doc, prompt, continuous, out point)) break;
                try
                {
                    string message = GbtActions.Execute(doc, GbtAction.InsertSymbol, settings, point, current);
                    committed++;
                    Message(doc, message + (summary.Length > 0 ? "（" + summary + "）" : ""));
                }
                catch (Exception ex)
                {
                    GbtLog.Error(ex);
                    Message(doc, "错误: " + ex.Message + (committed > 0 ? "（已成功插入 " + committed + " 个，未递增失败项）" : ""));
                    break;
                }
                if (committed == 1) CommitState(doc, GbtAction.InsertSymbol, settings);
                if (!continuous) break;
                if (autoIncrement) current = GbtSequence.NextValues(def, current);
            }
            if (continuous && committed > 0) Message(doc, "连续插入结束，共插入 " + committed + " 个符号。");
        }

        private static bool HasIncrementableSlot(GbtSymbolDefinition def)
        {
            foreach (GbtSymbolAttribute a in def.Attributes) if (a.Incrementable) return true;
            return false;
        }

        private static string FormatValueSummary(GbtSymbolDefinition def, IReadOnlyDictionary<string, string> values)
        {
            var parts = new List<string>();
            foreach (GbtSymbolAttribute a in def.Attributes)
            {
                string v;
                if (!values.TryGetValue(a.Tag, out v)) v = a.DefaultValue;
                parts.Add(a.Prompt + "=" + v);
            }
            return string.Join("，", parts.ToArray());
        }

        /// <summary>Persists a successfully executed action; a failure is reported but never undoes the drawing.</summary>
        private static void CommitState(Document doc, GbtAction action, GbtSettings settings)
        {
            GbtStoreResult saved = GbtStateStore.Default.CommitAction(action, settings);
            if (saved.Success) return;
            GbtLog.Error("CommitAction " + action + " failed: " + saved.Error);
            Message(doc, "警告：图纸操作已完成，但保存设置失败：" + saved.Error);
        }

        [CommandMethod("GBT")]
        public static void GbtOpen() { ShowForm(null); }

        [CommandMethod("GBTFRAME")]
        public static void GbtFrame() { ShowForm("frame"); }

        [CommandMethod("GBTDIM")]
        public static void GbtDim() { ShowForm("dim"); }

        [CommandMethod("GBTSYM")]
        public static void GbtSym() { ShowForm("symbol"); }

        [CommandMethod("GBTPRO")]
        public static void GbtProfile() { ShowForm("profiles"); }

        /// <summary>No dialog: re-apply last settings (dim style + frame).</summary>
        [CommandMethod("GBTQ")]
        public static void GbtQuick()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
                if (!loaded.Success)
                {
                    Message(doc, "读取上次设置失败（原文件已保留）：" + loaded.Error);
                    return;
                }
                if (loaded.Value.LastAppliedFrame == null)
                {
                    Message(doc, "尚未应用过图框设置，请先运行 GBT 或 GBTFRAME 应用一次后再使用 GBTQ。");
                    return;
                }
                GbtSettings s = loaded.Value.LastAppliedFrame.Clone();
                GbtFrameLayout layout;
                string error;
                if (!GbtValidation.TryValidateFrameLayout(s, out layout, out error))
                {
                    Message(doc, "上次设置无法生成图框：" + error + " 请运行 GBT 修改设置。");
                    return;
                }
                Point3d point;
                if (!GbtActions.TryPromptPoint(doc, "请单击图框左下角（使用上次设置）", Point3d.Origin, out point)) return;
                string msg = GbtActions.Execute(doc, GbtAction.ApplyAll, s, point);
                Message(doc, msg);
                CommitState(doc, GbtAction.ApplyAll, s);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>Creates every missing built-in dimension style (all industries x A4..A0); existing ones are kept.</summary>
        [CommandMethod("GBTBUILD")]
        public static void GbtBuildAllStyles()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                int created, skippedExisting;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    created = GbtDrawing.BuildAllDimStyles(tr, doc.Database, out skippedExisting, false);
                    tr.Commit();
                }
                GbtLog.Info("GBTBUILD completed: created=" + created + " skippedExisting=" + skippedExisting);
                Message(doc, GbtValidation.FormatBuildAllMessage(created, skippedExisting));
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// Read-only pass: adds <paramref name="id"/> when it is a dimension on an unlocked layer.
        /// Non-dimensions are ignored (never opened for write); locked-layer dimensions are counted.
        /// </summary>
        private static void CollectModifiableDimension(Transaction tr, ObjectId id, List<ObjectId> modifiable, ref int skippedLocked)
        {
            Dimension dimension = tr.GetObject(id, OpenMode.ForRead) as Dimension;
            if (dimension == null) return;
            LayerTableRecord layer = tr.GetObject(dimension.LayerId, OpenMode.ForRead) as LayerTableRecord;
            if (layer != null && layer.IsLocked)
            {
                skippedLocked++;
                return;
            }
            modifiable.Add(id);
        }

        /// <summary>
        /// GB-09: writes only when there is at least one modifiable dimension. The target style is
        /// reused if it exists (definition untouched) or created if missing; db.Dimstyle never changes.
        /// Returns the number of restyled dimensions (0 = nothing written, transaction not committed).
        /// </summary>
        private static int RestyleDimensions(Document doc, Transaction tr, GbtSettings settings, List<ObjectId> modifiable, out string styleName)
        {
            styleName = null;
            if (modifiable.Count == 0) return 0;
            ObjectId styleId = GbtDrawing.ResolveDimStyleForRestyle(tr, doc.Database, settings, out styleName);
            int changed = 0;
            foreach (ObjectId id in modifiable)
            {
                Dimension dimension = (Dimension)tr.GetObject(id, OpenMode.ForRead);
                dimension.UpgradeOpen();
                dimension.DimensionStyle = styleId;
                changed++;
            }
            tr.Commit();
            return changed;
        }

        /// <summary>
        /// Replaces the dimension style of selected (or pre-selected) dimensions
        /// with the last-applied GBT style.
        /// </summary>
        [CommandMethod("GBTRESTYLE", CommandFlags.UsePickSet)]
        public static void GbtRestyle()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                // Resolve the target style before any selection or database write.
                GbtSettings settings;
                string loadError;
                if (!GbtStateStore.Default.TryLoadLastAppliedDimStyle(out settings, out loadError))
                {
                    Message(doc, loadError);
                    return;
                }

                string styleName;
                int changed, skippedLocked;
                if (!RunRestyleSelection(doc, settings, true, out changed, out skippedLocked, out styleName))
                {
                    Message(doc, "未选择标注。");
                    return;
                }
                if (changed > 0)
                    GbtLog.Info("GBTRESTYLE: " + changed + " dimensions -> " + styleName + " skippedLocked=" + skippedLocked);
                Message(doc, GbtValidation.FormatRestyleMessage(false, changed, skippedLocked, styleName));
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// Restyles every dimension in every layout (model + paper spaces) of
        /// the active drawing with the last-applied GBT style.
        /// </summary>
        [CommandMethod("GBTRESTYLEALL")]
        public static void GbtRestyleAll()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                GbtSettings settings;
                string loadError;
                if (!GbtStateStore.Default.TryLoadLastAppliedDimStyle(out settings, out loadError))
                {
                    Message(doc, loadError);
                    return;
                }
                string styleName;
                int skippedLocked;
                int changed = RunRestyleAll(doc, settings, out skippedLocked, out styleName);
                if (changed > 0)
                    GbtLog.Info("GBTRESTYLEALL: " + changed + " dimensions -> " + styleName + " skippedLocked=" + skippedLocked);
                Message(doc, GbtValidation.FormatRestyleMessage(true, changed, skippedLocked, styleName));
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// Shared by GBTRESTYLE and GBTSELFTEST: pickfirst set first, interactive prompt only when allowed.
        /// Returns false when nothing was selected (no database access at all).
        /// </summary>
        internal static bool RunRestyleSelection(Document doc, GbtSettings settings, bool allowInteractivePrompt,
            out int changed, out int skippedLocked, out string styleName)
        {
            changed = 0;
            skippedLocked = 0;
            styleName = null;
            PromptSelectionResult result = null;
            try { result = doc.Editor.SelectImplied(); } catch { }
            bool ok = result != null && result.Status == PromptStatus.OK && result.Value != null;
            if (!ok && allowInteractivePrompt)
            {
                result = doc.Editor.GetSelection();
                ok = result != null && result.Status == PromptStatus.OK && result.Value != null;
            }
            if (!ok) return false;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var modifiable = new List<ObjectId>();
                foreach (ObjectId id in result.Value.GetObjectIds())
                    CollectModifiableDimension(tr, id, modifiable, ref skippedLocked);
                changed = RestyleDimensions(doc, tr, settings, modifiable, out styleName);
            }
            return true;
        }

        /// <summary>Shared by GBTRESTYLEALL and GBTSELFTEST: every dimension in every layout.</summary>
        internal static int RunRestyleAll(Document doc, GbtSettings settings, out int skippedLocked, out string styleName)
        {
            skippedLocked = 0;
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var modifiable = new List<ObjectId>();
                BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null || !btr.IsLayout) continue;
                    foreach (ObjectId id in btr)
                        CollectModifiableDimension(tr, id, modifiable, ref skippedLocked);
                }
                return RestyleDimensions(doc, tr, settings, modifiable, out styleName);
            }
        }

        /// <summary>
        /// GB-15: never reports success unless the report was written and every check passed.
        /// UsePickSet keeps the self-test's own SetImpliedSelection visible to SelectImplied.
        /// </summary>
        [CommandMethod("GBTSELFTEST", CommandFlags.UsePickSet)]
        public static void GbtSelfTestCommand()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            string report;
            try
            {
                report = GbtSelfTest.Run(doc);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "自检失败: " + ex.Message);
                return;
            }
            if (report != null && report.Contains("RESULT=PASS"))
                Message(doc, "自检通过: " + GbtSelfTest.ReportPath);
            else
                Message(doc, "自检发现失败项，详见: " + GbtSelfTest.ReportPath);
        }

        [CommandMethod("GBTHELP")]
        public static void GbtHelp()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            Message(doc, "GBT 主窗口 | GBTFRAME 图框 | GBTDIM 标注 | GBTSYM 符号 | GBTPRO 方案 | GBTQ 一键套用 | GBTBUILD 建全部行业样式 | GBTRESTYLE 改所选标注 | GBTRESTYLEALL 改全图标注 | GBTSELFTEST 自检");
        }
    }
}
