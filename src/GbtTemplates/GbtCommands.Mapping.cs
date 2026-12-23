using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Exception = System.Exception;

#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using Teigha.Runtime;
#endif

namespace GbtTemplates
{
    public static partial class GbtCommands
    {
        /// <summary>
        /// V15-S2c: interactive wizard to pick an existing legacy titleblock BlockReference, inspect/edit semantic
        /// bindings and export a canonical V2 titleblocks.json rule file without modifying the drawing or active pack.
        /// </summary>
        [CommandMethod("GBTMAP")]
        public static void MapLegacyFrame()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(doc, "GBTMAP 需要交互式 AutoCAD 界面以点选老图框并打开映射向导，当前无界面宿主已安全跳过。");
                return;
            }

            PreparePackRuntime(doc);
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            try
            {
                var peo = new PromptEntityOptions("\n请选择老图框或标题栏块参照: ");
                peo.SetRejectMessage("\n请选择一个块参照（BlockReference）。");
                peo.AddAllowedClass(typeof(BlockReference), true);
                PromptEntityResult per = doc.Editor.GetEntity(peo);
                if (per.Status != PromptStatus.OK || per.ObjectId.IsNull) return;

                // Strictly read-only transaction closed BEFORE any UI opens.
                GbtBlockSnapshot snapshot;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var br = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                    if (br == null) { tr.Commit(); return; }
                    snapshot = GbtBlockReader.Read(tr, br);
                    tr.Commit();
                }

                if (snapshot.Attributes.Count == 0)
                {
                    Message(doc, "所选块“" + snapshot.EffectiveName + "”不包含属性定义或属性参照，无法建立属性映射。");
                    return;
                }

                string discipline = ResolveCurrentDiscipline(pack);
                GbtMappingResult recommended = GbtAttributeMapping.Recommend(snapshot, pack, discipline);
                string ruleId, filePath;
                if (!TryShowMappingDialog(snapshot, recommended, pack, discipline, out ruleId, out filePath)) return;
                Message(doc, "已导出属性映射规则（ID：" + ruleId + "）：" + filePath +
                    "（未修改图纸，也未自动切换当前标准包）。");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "老图框映射向导失败：" + ex.Message);
            }
        }

        /// <summary>
        /// V15-S2c: browse and insert verified enterprise DWG frames or symbols from the active standard pack's local
        /// cache snapshot (with lock-free PNG preview and non-destructive conflict backoff).
        /// </summary>
        [CommandMethod("GBTRESOURCE")]
        public static void InsertPackResource()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(doc, "GBTRESOURCE 需要交互式 AutoCAD 界面以浏览并插入企业图框/符号，当前无界面宿主已安全跳过。");
                return;
            }

            PreparePackRuntime(doc);
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            if (pack.IsBuiltin || (pack.Frames.Count == 0 && pack.Symbols.Count == 0))
            {
                Message(doc, "当前标准包（" + GbtPackCommands.DescribePack(pack) + "）没有可用的企业图框或符号资源；请先使用 GBTPACK 绑定并同步包含资源的院标包。");
                return;
            }

            try
            {
                RunResourceInsertion(doc, pack, LoadWorkingSettingsForResource(pack), null);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "插入企业资源失败：" + ex.Message);
            }
        }

        // Shared by GBTRESOURCE and GBTUIACTION; preselected is null for the command.
        private static void RunResourceInsertion(Document doc, GbtStandardPack pack, GbtSettings working,
            GbtPackResourceRef preselected)
        {
            GbtPackResourceRef selected;
            double scale, rotationDeg;
            string discipline;
            Dictionary<string, string> semanticValues;

            if (!TryShowResourceDialog(pack, working, preselected, out selected, out scale, out rotationDeg,
                out discipline, out semanticValues)) return;

            string spaceLabel = doc.Database.TileMode ? "模型空间" : "当前布局";
            var ppo = new PromptPointOptions("\n请单击【" + selected.Name + "】插入点（" + spaceLabel + "）: ");
            PromptPointResult ppr = doc.Editor.GetPoint(ppo);
            if (ppr.Status != PromptStatus.OK) return;

            ObjectId spaceId = doc.Database.CurrentSpaceId;
            GbtExternalInsertResult inserted;
            using (doc.LockDocument())
            {
                inserted = GbtExternalBlock.Insert(
                    doc.Database, spaceId, pack, selected, ppr.Value, scale,
                    rotationDeg * Math.PI / 180.0, semanticValues, discipline);
            }

            string note = "已插入企业" + (selected.Kind == GbtResourceKind.Frame ? "图框" : "符号") + "【" + selected.Name + "】→ 块名 " +
                inserted.BlockName + "（非恒定属性 " + inserted.AttributeCount.ToString(CultureInfo.InvariantCulture) + " 个";
            if (inserted.WrittenTags != null && inserted.WrittenTags.Count > 0)
                note += "，已写入映射字段 " + inserted.WrittenTags.Count.ToString(CultureInfo.InvariantCulture) + " 项";
            if (inserted.BackedOff)
                note += "，检测到同名旧块已自动退避命名";
            note += "）。";
            Message(doc, note);
        }

        // Re-validates the panel's selection against the current snapshot before any dialog opens.
        private static void RunPanelResourceInsertion(Document doc, GbtStandardPack pack, GbtPanelActionRequest request)
        {
            GbtResourceKind kind = request.Kind == GbtPanelActionKind.InsertEnterpriseFrame
                ? GbtResourceKind.Frame
                : GbtResourceKind.Symbol;
            GbtPackResourceRef item = GbtUiActions.FindResource(pack, kind, request.ResourceId);
            string path, error = "所选资源在当前标准包中不存在，请重新选择。";
            if (item == null || !GbtPackResources.TryResolveResource(pack, item, kind, out path, out error))
            {
                Message(doc, "插入企业资源失败：" + error);
                return;
            }

            string ignoredNotice;
            GbtSettings working = GbtSettings.CreateWorkingSettings(request.Settings, pack, out ignoredNotice);
            RunResourceInsertion(doc, pack, working, item);
        }

        // Dialog construction stays behind NoInlining so the headless path of the commands never JIT-loads it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryShowMappingDialog(GbtBlockSnapshot snapshot, GbtMappingResult recommended,
            GbtStandardPack pack, string discipline, out string ruleId, out string filePath)
        {
            ruleId = null;
            filePath = null;
            using (var form = new GbtMappingForm(snapshot, recommended, pack, discipline, GbtPackRuntime.Default.Cache.CacheRoot))
            {
                if (form.ShowDialog() != DialogResult.OK) return false;
                ruleId = form.ExportedRuleId;
                filePath = form.ExportedFilePath;
                return true;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryShowResourceDialog(GbtStandardPack pack, GbtSettings working,
            GbtPackResourceRef preselected, out GbtPackResourceRef selected, out double scale,
            out double rotationDeg, out string discipline, out Dictionary<string, string> semanticValues)
        {
            selected = null;
            scale = 0;
            rotationDeg = 0;
            discipline = null;
            semanticValues = null;
            using (var form = new GbtPackResourceForm(pack, working, preselected))
            {
                if (form.ShowDialog() != DialogResult.OK || form.SelectedResource == null) return false;
                selected = form.SelectedResource;
                scale = form.SelectedScale;
                rotationDeg = form.SelectedRotation;
                discipline = form.SelectedDiscipline;
                semanticValues = form.SelectedSemanticValues;
                return true;
            }
        }

        private static string ResolveCurrentDiscipline(GbtStandardPack pack)
        {
            GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
            if (loaded.Success && loaded.Value != null && loaded.Value.LastUiSettings != null &&
                pack.HasDiscipline(loaded.Value.LastUiSettings.Discipline))
                return loaded.Value.LastUiSettings.Discipline;
            return pack.Manifest.DefaultDiscipline;
        }

        private static GbtSettings LoadWorkingSettingsForResource(GbtStandardPack pack)
        {
            GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
            GbtSettings raw = loaded.Success && loaded.Value != null && loaded.Value.LastUiSettings != null
                ? loaded.Value.LastUiSettings.Clone()
                : GbtSettings.CreateDefault();
            string ignoredNotice;
            return GbtSettings.CreateWorkingSettings(raw, pack, out ignoredNotice);
        }
    }
}
