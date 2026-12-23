using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
#else
using Bricscad.ApplicationServices;
using Teigha.Runtime;
#endif
using Exception = System.Exception;

namespace GbtTemplates
{
    public static partial class GbtCommands
    {
        private const string HeadlessUiNotice = "当前为无界面宿主，请在桌面 AutoCAD 中使用此命令。";

        [CommandMethod("GBTPANEL")]
        public static void GbtPanel()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(doc, HeadlessUiNotice);
                return;
            }
#if AUTOCAD
            try { ShowPanelDesktop(doc); }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "打开国标面板失败：" + ex.Message);
            }
#else
            Message(doc, "GBTPANEL 目前仅支持 AutoCAD。");
#endif
        }

        [CommandMethod("GBTRIBBON")]
        public static void GbtRibbon()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(doc, HeadlessUiNotice);
                return;
            }
#if AUTOCAD
            try { EnsureRibbonDesktop(doc); }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "加载国标功能区失败：" + ex.Message);
            }
#else
            Message(doc, "GBTRIBBON 目前仅支持 AutoCAD。");
#endif
        }

        /// <summary>Executes the one panel click queued for this drawing; does nothing when there is none.</summary>
        [CommandMethod("GBTUIACTION", CommandFlags.UsePickSet)]
        public static void GbtUiAction()
        {
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(ActiveDocument, HeadlessUiNotice);
                return;
            }
            Document doc = ActiveDocument;
            if (doc == null) return;
#if AUTOCAD
            try { RunPanelActionDesktop(doc); }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "面板操作失败：" + ex.Message);
            }
            finally { RefreshPanelPackStatus(); }
#else
            Message(doc, "GBTUIACTION 目前仅支持 AutoCAD。");
#endif
        }

        /// <summary>Keeps an open panel in step with the active pack. Safe to call on any host.</summary>
        private static void RefreshPanelPackStatus()
        {
#if AUTOCAD
            if (GbtMappingWizardCore.IsHeadlessHost()) return;
            try { RefreshPanelDesktop(); }
            catch (Exception ex) { GbtLog.Error(ex); }
#endif
        }

#if AUTOCAD
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshPanelDesktop()
        {
            GbtUiHost.RefreshPackStatus();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ShowPanelDesktop(Document doc)
        {
            GbtUiHost.ShowPanel();
            Message(doc, "国标工具面板已打开。");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EnsureRibbonDesktop(Document doc)
        {
            Message(doc, GbtUiHost.EnsureRibbon());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunPanelActionDesktop(Document doc)
        {
            PreparePackRuntime(doc);
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            GbtPanelActionRequest request;
            string error;
            if (!TryConsumePendingAction(doc, pack, out request, out error))
            {
                Message(doc, error);
                return;
            }

            GbtSettings settings = request.Settings;
            if (settings != null) settings.Normalize();
            switch (request.Kind)
            {
                case GbtPanelActionKind.InsertFrame:
                    RunFrameAction(doc, GbtAction.InsertFrame, settings, false);
                    break;
                case GbtPanelActionKind.BoxFitFrame:
                    RunBoxFit(doc, settings);
                    break;
                case GbtPanelActionKind.InsertBuiltinSymbol:
                    RunPanelSymbolInsertion(doc, settings, request.SymbolKey);
                    break;
                case GbtPanelActionKind.InitializeLayers:
                    Message(doc, GbtActions.Execute(doc, GbtAction.InitializeLayers, settings, Point3d.Origin));
                    break;
                case GbtPanelActionKind.SetCurrentLayer:
                    string discipline = settings == null ? pack.Manifest.DefaultDiscipline : settings.Discipline;
                    SetPanelCurrentLayer(doc, pack, discipline, request.LayerName);
                    break;
                case GbtPanelActionKind.InsertEnterpriseFrame:
                case GbtPanelActionKind.InsertEnterpriseSymbol:
                    RunPanelResourceInsertion(doc, pack, request);
                    break;
                case GbtPanelActionKind.RestyleSelection:
                    // request.Settings is a fresh, un-normalized copy, so an unsupported discipline is still visible.
                    GbtRestylePlan plan;
                    if (GbtRestylePlan.TryBuild(pack, request.Settings, null, out plan, out error))
                        RunRestyleSelection(doc, plan, "GBTUIACTION");
                    else
                        Message(doc, error);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryConsumePendingAction(Document doc, GbtStandardPack pack,
            out GbtPanelActionRequest request, out string error)
        {
            return GbtCadCommandDispatcher.PendingActions.TryConsume(GbtCadCommandDispatcher.GetDocumentKey(doc),
                pack.Manifest.Id, pack.SnapshotRoot, out request, out error);
        }

        // Asks for the attribute values the dialog would have collected, then uses the dialog's insertion flow.
        private static void RunPanelSymbolInsertion(Document doc, GbtSettings settings, string symbolKey)
        {
            settings.LastSymbol = GbtCatalog.GetSymbol(symbolKey).Key;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (GbtSymbolAttribute attribute in GbtSymbolGeometry.GetDefinition(settings.LastSymbol).Attributes)
            {
                // The host appends " <default>" and the colon itself when a default is offered.
                bool hasDefault = attribute.DefaultValue.Length > 0;
                var options = new PromptStringOptions("\n请输入" + attribute.Prompt + (hasDefault ? "" : ": "));
                options.AllowSpaces = true;
                if (hasDefault)
                {
                    options.DefaultValue = attribute.DefaultValue;
                    options.UseDefaultValue = true;
                }
                PromptResult result = doc.Editor.GetString(options);
                if (result.Status != PromptStatus.OK) return;
                if (!string.IsNullOrEmpty(result.StringResult)) values[attribute.Tag] = result.StringResult;
            }
            RunSymbolInsertion(doc, settings, values, false, false);
        }

        private static void SetPanelCurrentLayer(Document doc, GbtStandardPack pack, string discipline, string layerName)
        {
            GbtLayerSpec spec = GbtUiActions.FindLayer(pack, discipline, layerName);
            if (spec == null)
            {
                Message(doc, "当前标准包的本专业图层中没有【" + layerName + "】，当前层未改变。");
                return;
            }

            Database db = doc.Database;
            bool created, frozen, off;
            string fallbackNotice;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId id = GbtCadStyles.EnsureSingleLayer(tr, db, spec, "acadiso.lin", out created, out fallbackNotice);
                var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                frozen = layer.IsFrozen;
                off = layer.IsOff;
                if (!frozen) db.Clayer = id;
                tr.Commit();
            }

            string message = frozen
                ? "图层【" + spec.Name + "】已冻结，当前层未改变，请解冻后重试。"
                : (created ? "已创建图层【" : "已将图层【") + spec.Name + (created ? "】并设为当前层。" : "】设为当前层。");
            if (!frozen && off) message += "注意：该图层处于关闭状态，新绘对象不可见。";
            if (fallbackNotice != null) message += " " + fallbackNotice;
            Message(doc, message);
        }
#endif
    }
}
