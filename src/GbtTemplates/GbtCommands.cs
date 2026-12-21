using System;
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
                using (var form = new GbtForm(initial, initialTab))
                {
                    if (form.ShowDialog() != DialogResult.OK) return;
                    result = form.ResultSettings;
                    action = form.ResultAction;
                }
                if (result == null) return;
                result.Normalize();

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

        /// <summary>Builds every built-in dimension style (all industries x A4..A0).</summary>
        [CommandMethod("GBTBUILD")]
        public static void GbtBuildAllStyles()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                int count;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    count = GbtDrawing.BuildAllDimStyles(tr, doc.Database);
                    tr.Commit();
                }
                GbtLog.Info("GBTBUILD completed: " + count + " styles.");
                Message(doc, "已创建/更新全部 " + count + " 套行业×图幅标注样式（当前样式未改变）。");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// Replaces the dimension style of selected (or pre-selected) dimensions
        /// with the last-applied GBT style.
        /// </summary>
        [CommandMethod("GBTRESTYLE")]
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

                PromptSelectionResult result = null;
                try { result = doc.Editor.SelectImplied(); } catch { }
                if (result == null || result.Status != PromptStatus.OK || result.Value == null)
                    result = doc.Editor.GetSelection();
                if (result.Status != PromptStatus.OK || result.Value == null)
                {
                    Message(doc, "未选择标注。");
                    return;
                }

                string styleName;
                int changed = 0;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    ObjectId styleId = GbtDrawing.ApplyDimStyle(tr, doc.Database, settings, out styleName);
                    foreach (ObjectId id in result.Value.GetObjectIds())
                    {
                        Dimension dimension = tr.GetObject(id, OpenMode.ForWrite) as Dimension;
                        if (dimension == null) continue;
                        dimension.DimensionStyle = styleId;
                        changed++;
                    }
                    tr.Commit();
                }
                GbtLog.Info("GBTRESTYLE: " + changed + " dimensions -> " + styleName);
                Message(doc, "已把 " + changed + " 个标注改为 " + styleName + " 样式。");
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
                int changed = 0;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    ObjectId styleId = GbtDrawing.ApplyDimStyle(tr, doc.Database, settings, out styleName);
                    BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null || !btr.IsLayout) continue;
                        foreach (ObjectId id in btr)
                        {
                            DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                            Dimension dimension = obj as Dimension;
                            if (dimension == null) continue;
                            dimension.UpgradeOpen();
                            dimension.DimensionStyle = styleId;
                            changed++;
                        }
                    }
                    tr.Commit();
                }
                GbtLog.Info("GBTRESTYLEALL: " + changed + " dimensions -> " + styleName);
                Message(doc, "已把当前图纸中 " + changed + " 个标注改为 " + styleName + " 样式。");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        [CommandMethod("GBTSELFTEST")]
        public static void GbtSelfTestCommand()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                string report = GbtSelfTest.Run(doc);
                Message(doc, "自检完成: " + GbtSelfTest.ReportPath);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "自检错误: " + ex.Message);
            }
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
