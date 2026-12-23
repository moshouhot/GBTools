using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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

namespace GbtTemplates
{
    /// <summary>
    /// In-memory record of the latest committed model-space box-fit, stamped with its Database (weakly held so a
    /// closed drawing is not kept alive). S3c reuses ModelCenter / bounds for an optional paper-space viewport.
    /// </summary>
    internal sealed class GbtBoxFitContext
    {
        private readonly WeakReference _database;

        internal GbtBoxFitContext(Database database, Point3d modelCenter, double boundsWidth, double boundsHeight,
            GbtSettings recommendedSettings)
        {
            _database = new WeakReference(database);
            ModelCenter = modelCenter;
            BoundsWidth = boundsWidth;
            BoundsHeight = boundsHeight;
            RecommendedSettings = recommendedSettings;
            CreatedAt = DateTime.Now;
        }

        /// <summary>WCS centre of the selection bounds (Z = 0).</summary>
        internal Point3d ModelCenter { get; private set; }
        internal double BoundsWidth { get; private set; }
        internal double BoundsHeight { get; private set; }
        /// <summary>Normalized copy of the settings the frame was inserted with; callers should Clone before mutating.</summary>
        internal GbtSettings RecommendedSettings { get; private set; }
        internal DateTime CreatedAt { get; private set; }

        /// <summary>True only for the same, still-alive Database instance the box-fit ran in.</summary>
        internal bool IsFor(Database db)
        {
            if (db == null) return false;
            object target = _database.Target;
            return target != null && ReferenceEquals(target, db);
        }
    }

    public static partial class GbtCommands
    {
        private static Document ActiveDocument
        {
            get { return AcadApp.DocumentManager.MdiActiveDocument; }
        }

        private static void Message(Document doc, string text)
        {
            try { if (doc != null) doc.Editor.WriteMessage("\n[GBTools] " + text); } catch { }
        }

        /// <summary>
        /// V15-S1c: command-boundary pack refresh on the command thread: load selection/cache once, apply a
        /// parked background update (with an info line), then kick off a non-blocking background sync of the
        /// bound source. Background work never touches the Editor or Current. Never throws.
        /// </summary>
        private static void PreparePackRuntime(Document doc)
        {
            try
            {
                GbtPackRuntime runtime = GbtPackRuntime.Default;
                runtime.EnsureInitialized();
                GbtPackSyncResult applied;
                if (runtime.TryApplyPendingResult(out applied))
                {
                    Message(doc, GbtPackCommands.FormatPendingApplied(applied));
                    RefreshPanelPackStatus();
                }
                System.Threading.Tasks.Task ignored;
                runtime.StartBackgroundSyncIfConfigured(GbtPackCommands.BackgroundSyncTimeout, out ignored);
            }
            catch (Exception ex)
            {
                GbtLog.Warn("标准包运行时准备失败：" + ex.Message);
            }
        }

        private static void ShowForm(string initialTab)
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            if (GbtMappingWizardCore.IsHeadlessHost())
            {
                Message(doc, HeadlessUiNotice);
                return;
            }
            ShowFormDesktop(doc, initialTab);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ShowFormDesktop(Document doc, string initialTab)
        {
            PreparePackRuntime(doc);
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
                bool continuous, autoIncrement, boxFit, createViewport;
                using (var form = new GbtForm(initial, initialTab))
                {
                    if (!string.IsNullOrEmpty(form.PackNotice)) Message(doc, form.PackNotice);
                    if (form.ShowDialog() != DialogResult.OK) return;
                    result = form.ResultSettings;
                    action = form.ResultAction;
                    symbolValues = form.ResultSymbolValues;
                    continuous = form.ResultContinuous;
                    autoIncrement = form.ResultAutoIncrement;
                    boxFit = form.ResultBoxFit;
                    createViewport = form.ResultCreateViewport;
                }
                if (result == null) return;
                result.Normalize();
                if (boxFit)
                {
                    RunBoxFit(doc, result);
                    return;
                }
                if (action == GbtAction.InsertSymbol)
                {
                    RunSymbolInsertion(doc, result, symbolValues, continuous, autoIncrement);
                    return;
                }

                if (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll)
                {
                    RunFrameAction(doc, action, result, createViewport);
                    return;
                }

                if (action == GbtAction.InitializeLayers)
                {
                    // V14-S4: layer init takes no point and never persists the dialog draft.
                    Message(doc, GbtActions.Execute(doc, GbtAction.InitializeLayers, result, Point3d.Origin));
                    return;
                }

                // Non-frame actions (dim style etc.) take no point.
                string message = GbtActions.Execute(doc, action, result, Point3d.Origin);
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
        /// Frame insertion from the dialog. The placement is resolved BEFORE any prompt; FloatingModel / inch layouts /
        /// invalid viewport input abort with nothing written and no state saved. TILEMODE/MSPACE/PSPACE are never switched.
        /// </summary>
        private static void RunFrameAction(Document doc, GbtAction action, GbtSettings settings, bool createViewport)
        {
            GbtFramePlacement placement;
            string error;
            if (!GbtFrameSpace.TryResolveActivePlacement(doc, settings, false, Point3d.Origin, null, out placement, out error))
            {
                Message(doc, error);
                return;
            }

            if (placement.Mode == GbtFrameSpaceMode.Paper && createViewport)
            {
                GbtFrameLayout layout;
                if (!GbtValidation.TryValidateFrameLayout(settings, out layout, out error))
                {
                    Message(doc, "图框设置无效：" + error);
                    return;
                }
                Point3d center;
                bool hasBounds;
                double boundsW, boundsH;
                if (!TryPromptViewportCenter(doc, out center, out hasBounds, out boundsW, out boundsH)) return;
                GbtPaperRect rect;
                if (!GbtFrameSpace.TrySelectViewportRect(settings, layout, boundsW, boundsH, hasBounds, out rect, out error))
                {
                    Message(doc, error);
                    return;
                }
                if (!GbtFrameSpace.TryResolveActivePlacement(doc, settings, true, center, rect, out placement, out error))
                {
                    Message(doc, error);
                    return;
                }
            }
            else if (createViewport)
            {
                Message(doc, "提示：“同时创建比例视口”仅在布局纸空间生效，当前为模型空间，已忽略。");
            }

            string prompt = placement.Mode == GbtFrameSpaceMode.Paper ? "请单击图框左下角（布局纸空间 1:1）" : "请单击图框左下角";
            Point3d point;
            if (!GbtActions.TryPromptFramePoint(doc, prompt, out point)) return;
            if (!IsPlacementStillActive(doc, placement)) return;

            string message = GbtActions.Execute(doc, action, settings, point, null, placement);
            Message(doc, message);
            CommitState(doc, action, settings);
        }

        /// <summary>Guards against the space changing while a prompt was open; nothing is written when it did.</summary>
        private static bool IsPlacementStillActive(Document doc, GbtFramePlacement placement)
        {
            Database db = doc.Database;
            if (GbtFrameSpace.GetActiveMode(db) == placement.Mode && db.CurrentSpaceId == placement.SpaceId) return true;
            Message(doc, "当前空间已改变，已取消套框，图纸未修改。");
            return false;
        }

        private static string FormatXY(Point3d p)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            return p.X.ToString("0.######", ci) + "," + p.Y.ToString("0.######", ci);
        }

        /// <summary>
        /// Asks for the WCS model point the new viewport looks at. A same-drawing box-fit supplies the default
        /// (bounds known → hasBounds); a custom point has no bounds. Cancel / empty / invalid input aborts — never (0,0).
        /// </summary>
        private static bool TryPromptViewportCenter(Document doc, out Point3d center, out bool hasBounds,
            out double boundsW, out double boundsH)
        {
            center = Point3d.Origin;
            hasBounds = false;
            boundsW = 0;
            boundsH = 0;
            GbtBoxFitContext ctx = LastBoxFitContext;
            bool cached = ctx != null && ctx.IsFor(doc.Database);
            string cachedText = cached ? FormatXY(ctx.ModelCenter) : null;

            PromptStringOptions opts;
            if (cached)
            {
                // The host appends " <default>" itself.
                opts = new PromptStringOptions("\n请输入视口对准的模型中心 WCS 坐标 (X,Y)");
                opts.DefaultValue = cachedText;
                opts.UseDefaultValue = true;
            }
            else
            {
                opts = new PromptStringOptions("\n请输入视口对准的模型中心 WCS 坐标 (X,Y): ");
            }
            opts.AllowSpaces = false;
            PromptResult r = doc.Editor.GetString(opts);
            if (r.Status != PromptStatus.OK) return false;

            string text = r.StringResult == null ? "" : r.StringResult.Trim();
            if (text.Length == 0 && cached) text = cachedText;
            if (text.Length == 0)
            {
                Message(doc, "未输入视口中心坐标，未插入图框。");
                return false;
            }
            if (cached && string.Equals(text, cachedText, StringComparison.Ordinal))
            {
                center = new Point3d(ctx.ModelCenter.X, ctx.ModelCenter.Y, 0);
                hasBounds = true;
                boundsW = ctx.BoundsWidth;
                boundsH = ctx.BoundsHeight;
                return true;
            }

            string[] parts = text.Split(',');
            double x, y;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            const System.Globalization.NumberStyles st = System.Globalization.NumberStyles.Float;
            if (parts.Length != 2 || !double.TryParse(parts[0].Trim(), st, ci, out x) || !double.TryParse(parts[1].Trim(), st, ci, out y) ||
                !GbtValidation.IsFinite(x) || !GbtValidation.IsFinite(y))
            {
                Message(doc, "视口中心坐标格式无效（应为 X,Y），未插入图框。");
                return false;
            }
            center = new Point3d(x, y, 0);
            return true;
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
            PreparePackRuntime(doc);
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
                // Re-resolved every run: Model → ×N, Paper → 1:1 without viewport, FloatingModel → refused.
                GbtFramePlacement placement;
                if (!GbtFrameSpace.TryResolveActivePlacement(doc, s, false, Point3d.Origin, null, out placement, out error))
                {
                    Message(doc, error);
                    return;
                }
                Point3d point;
                string prompt = placement.Mode == GbtFrameSpaceMode.Paper
                    ? "请单击图框左下角（使用上次设置，布局纸空间 1:1）"
                    : "请单击图框左下角（使用上次设置）";
                if (!GbtActions.TryPromptFramePoint(doc, prompt, out point)) return;
                if (!IsPlacementStillActive(doc, placement)) return;
                string msg = GbtActions.Execute(doc, GbtAction.ApplyAll, s, point, null, placement);
                Message(doc, msg);
                CommitState(doc, GbtAction.ApplyAll, s);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>Smart box-fit from the command line; uses the last dialog settings as the template.</summary>
        [CommandMethod("GBTBOXFIT", CommandFlags.UsePickSet)]
        public static void GbtBoxFit()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            PreparePackRuntime(doc);
            try
            {
                GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
                GbtSettings template;
                if (loaded.Success && loaded.Value.LastUiSettings != null) template = loaded.Value.LastUiSettings.Clone();
                else
                {
                    if (!loaded.Success)
                    {
                        GbtLog.Warn(loaded.Error);
                        Message(doc, "警告：读取上次设置失败（原文件已保留），使用默认设置：" + loaded.Error);
                    }
                    template = GbtSettings.CreateDefault();
                }
                template.Normalize();
                RunBoxFit(doc, template);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        [CommandMethod("GBTFRAMEFIT", CommandFlags.UsePickSet)]
        public static void GbtFrameFit() { GbtBoxFit(); }

        /// <summary>Latest committed model-space box-fit (S3c reuses its centre/bounds for an optional viewport).</summary>
        internal static GbtBoxFitContext LastBoxFitContext { get; private set; }

        private static bool MarginsEqualPaperDefaults(GbtSettings s)
        {
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            const double eps = 1e-6;
            if (s.BindingMargin)
                return Math.Abs(s.MarginLeft - p.DefaultLeft) <= eps && Math.Abs(s.MarginRight - p.DefaultRight) <= eps &&
                       Math.Abs(s.MarginTop - p.DefaultTop) <= eps && Math.Abs(s.MarginBottom - p.DefaultBottom) <= eps;
            double m = p.NoBindingMargin;
            return Math.Abs(s.MarginLeft - m) <= eps && Math.Abs(s.MarginRight - m) <= eps &&
                   Math.Abs(s.MarginTop - m) <= eps && Math.Abs(s.MarginBottom - m) <= eps;
        }

        private static string DescribeRegion(GbtFrameRegion region)
        {
            switch (region)
            {
                case GbtFrameRegion.AboveTitle: return "标题栏上方";
                case GbtFrameRegion.LeftOfTitle: return "标题栏左侧";
                default: return "完整内框";
            }
        }

        private static string Num(double v)
        {
            return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Shared by GBTBOXFIT and the dialog's "框选智能套框…" button. All user input happens before the single
        /// write transaction; selected entities are only read. Cancel / N / no-fit leave the drawing and state untouched.
        /// </summary>
        internal static void RunBoxFit(Document doc, GbtSettings template)
        {
            if (doc == null || template == null) return;
            Database db = doc.Database;
            if (!db.TileMode)
            {
                Message(doc, "GBTBOXFIT 目前仅支持模型空间，请切换到“模型”选项卡后再运行（布局纸空间套框将在后续版本提供）。");
                return;
            }

            PromptSelectionResult sel = null;
            try { sel = doc.Editor.SelectImplied(); } catch { }
            bool ok = sel != null && sel.Status == PromptStatus.OK && sel.Value != null && sel.Value.Count > 0;
            if (!ok)
            {
                sel = doc.Editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n请选择要套框的图形对象: " });
                ok = sel != null && sel.Status == PromptStatus.OK && sel.Value != null && sel.Value.Count > 0;
            }
            if (!ok) return;
            ObjectId[] ids = sel.Value.GetObjectIds();

            // Read-only pass; the transaction is closed before any further prompt.
            GbtSelectionBounds bounds;
            string boundsError;
            bool boundsOk;
            ObjectId spaceId = db.CurrentSpaceId;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                boundsOk = GbtSelectionExtents.TryGetSelectionBounds(tr, db, spaceId, ids, out bounds, out boundsError);
                tr.Commit(); // nothing was opened for write
            }
            if (!boundsOk)
            {
                Message(doc, boundsError);
                return;
            }

            GbtSettings tpl = template.Clone();
            tpl.Normalize();
            var request = new GbtFrameFitRequest
            {
                Width = bounds.Width,
                Height = bounds.Height,
                Template = tpl,
                Orientation = GbtFrameOrientation.Auto,
                // Customized margins are kept on every candidate paper; untouched defaults follow each paper.
                UsePaperDefaultMargins = MarginsEqualPaperDefaults(tpl),
            };
            GbtFrameFitResult fit;
            string recError;
            if (!GbtFrameRecommendation.TryRecommend(request, out fit, out recError))
            {
                Message(doc, recError);
                return;
            }

            double ox, oy;
            GbtFrameFitResult.ComputeFrameOrigin(bounds.CenterX, bounds.CenterY, fit.ContentRect, fit.Settings.Scale, out ox, out oy);
            var origin = new Point3d(ox, oy, 0);

            Message(doc, "已选择 " + bounds.EntityCount + " 个图元，范围 " + Num(bounds.Width) + " × " + Num(bounds.Height) + " mm");
            if (bounds.ExcludedInfiniteCount > 0)
                Message(doc, "已排除 " + bounds.ExcludedInfiniteCount + " 个构造线/射线（无限长，不参与范围计算）");
            if (bounds.Has3dExtent)
                Message(doc, "注意：所选图形含三维范围，按 WCS XY 平面投影套框");
            Message(doc, "推荐：" + fit.Settings.Paper + " " + (fit.Settings.Landscape ? "横向" : "纵向") + "，" +
                GbtCatalog.FormatScale(fit.Settings.Scale) +
                (request.UsePaperDefaultMargins ? "" : "（保留自定义边距）"));
            Message(doc, "绘图区：" + DescribeRegion(fit.Region));
            Message(doc, "图框左下角：(" + Num(ox) + ", " + Num(oy) + ")");

            var kw = new PromptKeywordOptions("\n是否居中套框？[是(Y)/否(N)] <是>: ");
            kw.AppendKeywordsToMessage = false; // the localized keyword list is already in the message
            kw.Keywords.Add("Y");
            kw.Keywords.Add("N");
            kw.Keywords.Default = "Y";
            kw.AllowNone = true;
            PromptResult answer = doc.Editor.GetKeywords(kw);
            if (answer.Status == PromptStatus.None) { /* Enter = default Y */ }
            else if (answer.Status != PromptStatus.OK || !string.Equals(answer.StringResult, "Y", StringComparison.OrdinalIgnoreCase))
                return;

            if (!db.TileMode || db.CurrentSpaceId != spaceId)
            {
                Message(doc, "当前空间已改变，已取消套框，图纸未修改。");
                return;
            }

            // Only a new frame is inserted: never ApplyAll, never touches the selected entities.
            GbtSettings settings = fit.Settings.Clone();
            string message = GbtActions.Execute(doc, GbtAction.InsertFrame, settings, origin);
            Message(doc, message);
            LastBoxFitContext = new GbtBoxFitContext(db, new Point3d(bounds.CenterX, bounds.CenterY, 0),
                bounds.Width, bounds.Height, settings.Clone());
            GbtLog.Info("GBTBOXFIT: entities=" + bounds.EntityCount + " excludedInfinite=" + bounds.ExcludedInfiniteCount +
                " bounds=" + bounds.Width + "x" + bounds.Height + " paper=" + settings.Paper + " landscape=" + settings.Landscape +
                " scale=" + settings.Scale + " region=" + fit.Region + " origin=" + origin);
            CommitState(doc, GbtAction.InsertFrame, settings);
        }

        /// <summary>Creates every missing built-in dimension style (all industries x A4..A0); existing ones are kept.</summary>
        [CommandMethod("GBTBUILD")]
        public static void GbtBuildAllStyles()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            PreparePackRuntime(doc);
            try
            {
                int created, skippedExisting;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    created = GbtDrawing.BuildAllDimStyles(tr, doc.Database, out skippedExisting, false);
                    tr.Commit();
                }
                GbtLog.Info("GBTBUILD completed: created=" + created + " skippedExisting=" + skippedExisting);
                string buildMessage = GbtValidation.FormatBuildAllMessage(created, skippedExisting);
                // V14-S4: one summarized font fallback note for the whole library (probe only, nothing written).
                string fontNotice = created > 0 ? GbtDrawing.GetBuildAllFontNotice(doc.Database) : "";
                if (!string.IsNullOrWhiteSpace(fontNotice))
                {
                    buildMessage += " " + fontNotice;
                    GbtLog.Warn(fontNotice);
                }
                Message(doc, buildMessage);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>
        /// V14-S4: adds the missing base layers of the last-used discipline. Existing layers (colour, linetype,
        /// lineweight, state) and the current layer are kept; the saved UI state is only read, never written.
        /// </summary>
        [CommandMethod("GBTLAYERS")]
        public static void GbtLayers()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            PreparePackRuntime(doc);
            try
            {
                GbtSettings s;
                GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
                if (loaded.Success && loaded.Value != null && loaded.Value.LastUiSettings != null)
                {
                    s = loaded.Value.LastUiSettings.Clone();
                }
                else
                {
                    string error = loaded.Success ? "上次设置为空" : loaded.Error;
                    GbtLog.Warn(error);
                    Message(doc, "警告：读取上次设置失败（原文件已保留），按默认行业初始化：" + error);
                    s = GbtSettings.CreateDefault();
                }
                s.Normalize();
                Message(doc, GbtActions.Execute(doc, GbtAction.InitializeLayers, s, Point3d.Origin));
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
        /// GB-09: writes only when there is at least one modifiable dimension. Existing style and layer
        /// definitions are never overwritten; db.Dimstyle never changes. With ChangedCount 0 nothing was
        /// written and the transaction is not committed.
        /// </summary>
        private static GbtRestyleResult RestyleDimensions(Document doc, Transaction tr, GbtRestylePlan plan, List<ObjectId> modifiable)
        {
            var result = new GbtRestyleResult(plan);
            if (modifiable.Count == 0) return result;
            string styleName, notice;
            bool backedOff;
            ObjectId styleId = GbtDrawing.ResolveDimStyleForRestyle(tr, doc.Database, plan, out styleName, out backedOff, out notice);
            result.StyleName = styleName;
            result.StyleConflictBackedOff = backedOff;
            result.AddNotice(notice);
            ObjectId layerId = ResolveRestyleLayer(tr, doc.Database, plan, result);
            int migrated = 0;
            foreach (ObjectId id in modifiable)
            {
                Dimension dimension = (Dimension)tr.GetObject(id, OpenMode.ForRead);
                dimension.UpgradeOpen();
                dimension.DimensionStyle = styleId;
                if (!layerId.IsNull && dimension.LayerId != layerId)
                {
                    dimension.LayerId = layerId;
                    migrated++;
                }
            }
            tr.Commit();
            result.ChangedCount = modifiable.Count;
            result.LayerMigratedCount = migrated;
            return result;
        }

        /// <summary>Target dimension layer, or Null to keep each dimension's layer. Never changes an existing layer.</summary>
        private static ObjectId ResolveRestyleLayer(Transaction tr, Database db, GbtRestylePlan plan, GbtRestyleResult result)
        {
            if (plan.TargetLayer == null) return ObjectId.Null;
            bool created;
            string fallbackNotice;
            ObjectId id = GbtCadStyles.EnsureSingleLayer(tr, db, plan.TargetLayer, "acadiso.lin", out created, out fallbackNotice);
            result.AddNotice(fallbackNotice);
            LayerTableRecord layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
            // Off is included: moving dimensions there would hide them.
            if (layer.IsLocked || layer.IsFrozen || layer.IsOff)
            {
                result.MarkTargetLayerUnavailable();
                return ObjectId.Null;
            }
            return id;
        }

        /// <summary>
        /// Replaces the dimension style of selected (or pre-selected) dimensions
        /// according to the active standard pack and the last-applied settings.
        /// </summary>
        [CommandMethod("GBTRESTYLE", CommandFlags.UsePickSet)]
        public static void GbtRestyle()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            // Headless hosts cannot be asked for a selection, so stop before the pack cache and saved settings are read.
            if (GbtMappingWizardCore.IsHeadlessHost() && ImpliedSelection(doc) == null)
            {
                Message(doc, "未选择标注。");
                return;
            }
            PreparePackRuntime(doc);
            try
            {
                // Resolve the rules before any selection or database write.
                GbtRestylePlan plan;
                if (!TryBuildLastAppliedPlan(doc, out plan)) return;
                RunRestyleSelection(doc, plan, "GBTRESTYLE");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        // Messages and returns false when there is no last-applied style or the active pack cannot honour it.
        private static bool TryBuildLastAppliedPlan(Document doc, out GbtRestylePlan plan)
        {
            plan = null;
            GbtSettings raw;
            string error;
            if (GbtStateStore.Default.TryLoadLastAppliedDimStyleRaw(out raw, out error) &&
                GbtRestylePlan.TryBuild(GbtPackRuntime.EffectivePack, raw, null, out plan, out error))
                return true;
            Message(doc, error);
            return false;
        }

        // Shared by GBTRESTYLE and the panel's restyle action.
        private static void RunRestyleSelection(Document doc, GbtRestylePlan plan, string logName)
        {
            GbtRestyleResult result;
            if (!RunRestyleSelection(doc, plan, true, out result))
            {
                Message(doc, "未选择标注。");
                return;
            }
            ReportRestyle(doc, false, result, logName);
        }

        private static void ReportRestyle(Document doc, bool wholeDrawing, GbtRestyleResult result, string logName)
        {
            if (result.ChangedCount > 0)
                GbtLog.Info(logName + ": " + result.ChangedCount + " dimensions -> " + result.StyleName +
                    " pack=" + result.PackId + " layerMigrated=" + result.LayerMigratedCount +
                    " skippedLocked=" + result.SkippedLockedCount);
            Message(doc, GbtValidation.FormatRestyleMessage(wholeDrawing, result));
        }

        /// <summary>
        /// Restyles every dimension in every layout (model + paper spaces) of the active drawing
        /// according to the active standard pack and the last-applied settings.
        /// </summary>
        [CommandMethod("GBTRESTYLEALL")]
        public static void GbtRestyleAll()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            PreparePackRuntime(doc);
            try
            {
                GbtRestylePlan plan;
                if (!TryBuildLastAppliedPlan(doc, out plan)) return;
                GbtRestyleResult result;
                RunRestyleAll(doc, plan, out result);
                ReportRestyle(doc, true, result, "GBTRESTYLEALL");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "错误: " + ex.Message);
            }
        }

        /// <summary>GBTSELFTEST entry point: restyle the selection with explicit settings.</summary>
        internal static bool RunRestyleSelection(Document doc, GbtSettings settings, bool allowInteractivePrompt,
            out int changed, out int skippedLocked, out string styleName)
        {
            GbtRestyleResult result;
            bool ran = RunRestyleSelection(doc, BuildRestylePlan(settings), allowInteractivePrompt, out result);
            changed = ran ? result.ChangedCount : 0;
            skippedLocked = ran ? result.SkippedLockedCount : 0;
            styleName = ran ? result.StyleName : null;
            return ran;
        }

        /// <summary>GBTSELFTEST entry point: restyle every layout with explicit settings.</summary>
        internal static int RunRestyleAll(Document doc, GbtSettings settings, out int skippedLocked, out string styleName)
        {
            GbtRestyleResult result;
            RunRestyleAll(doc, BuildRestylePlan(settings), out result);
            skippedLocked = result.SkippedLockedCount;
            styleName = result.StyleName;
            return result.ChangedCount;
        }

        private static GbtRestylePlan BuildRestylePlan(GbtSettings settings)
        {
            GbtRestylePlan plan;
            string error;
            if (!GbtRestylePlan.TryBuild(GbtPackRuntime.EffectivePack, settings, null, out plan, out error))
                throw new InvalidOperationException(error);
            return plan;
        }

        /// <summary>
        /// Pickfirst set first, interactive prompt only when allowed. Returns false (result null) when nothing
        /// was selected, without any database access.
        /// </summary>
        internal static bool RunRestyleSelection(Document doc, GbtRestylePlan plan, bool allowInteractivePrompt,
            out GbtRestyleResult result)
        {
            result = null;
            PromptSelectionResult selection = ImpliedSelection(doc);
            if (selection == null && allowInteractivePrompt && !GbtMappingWizardCore.IsHeadlessHost())
            {
                PromptSelectionResult picked = doc.Editor.GetSelection();
                if (picked != null && picked.Status == PromptStatus.OK && picked.Value != null) selection = picked;
            }
            if (selection == null) return false;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var modifiable = new List<ObjectId>();
                int skippedLocked = 0;
                foreach (ObjectId id in selection.Value.GetObjectIds())
                    CollectModifiableDimension(tr, id, modifiable, ref skippedLocked);
                result = RestyleDimensions(doc, tr, plan, modifiable);
                result.SkippedLockedCount = skippedLocked;
            }
            return true;
        }

        // The usable pickfirst set, or null.
        private static PromptSelectionResult ImpliedSelection(Document doc)
        {
            try
            {
                PromptSelectionResult selection = doc.Editor.SelectImplied();
                return selection != null && selection.Status == PromptStatus.OK && selection.Value != null ? selection : null;
            }
            catch { return null; }
        }

        /// <summary>Every dimension in every layout; ordinary block definitions are never entered.</summary>
        internal static void RunRestyleAll(Document doc, GbtRestylePlan plan, out GbtRestyleResult result)
        {
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var modifiable = new List<ObjectId>();
                int skippedLocked = 0;
                BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null || !btr.IsLayout) continue;
                    foreach (ObjectId id in btr)
                        CollectModifiableDimension(tr, id, modifiable, ref skippedLocked);
                }
                result = RestyleDimensions(doc, tr, plan, modifiable);
                result.SkippedLockedCount = skippedLocked;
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
            // Process-scoped override so a verification driver can collect one report per host.
            string envReport = System.Environment.GetEnvironmentVariable("GBT_SELFTEST_REPORT_PATH");
            string reportOverride = string.IsNullOrWhiteSpace(envReport) ? null : envReport.Trim();
            string report;
            try
            {
                report = GbtSelfTest.Run(doc, reportOverride);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "自检失败: " + ex.Message);
                return;
            }
            string reportPath = reportOverride ?? GbtSelfTest.ReportPath;
            if (report != null && report.Contains("RESULT=PASS"))
                Message(doc, "自检通过: " + reportPath);
            else
                Message(doc, "自检发现失败项，详见: " + reportPath);
        }

        /// <summary>
        /// V15-S1c: standard pack management. All work runs on the command thread; the only waits are the
        /// bounded (15 s) source bind/sync. Cancel/Esc at any prompt changes nothing.
        /// </summary>
        [CommandMethod("GBTPACK")]
        public static void GbtPack()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                GbtPackRuntime runtime = GbtPackRuntime.Default;
                runtime.EnsureInitialized();
                GbtPackSyncResult applied;
                if (runtime.TryApplyPendingResult(out applied)) Message(doc, GbtPackCommands.FormatPendingApplied(applied));

                var kw = new PromptKeywordOptions(GbtPackCommands.KeywordPrompt);
                kw.AppendKeywordsToMessage = false; // the localized keyword list is already in the message
                kw.Keywords.Add("S");
                kw.Keywords.Add("L");
                kw.Keywords.Add("B");
                kw.Keywords.Add("C");
                kw.Keywords.Add("P");
                kw.Keywords.Default = "S";
                kw.AllowNone = true;
                PromptResult answer = doc.Editor.GetKeywords(kw);
                string keyword;
                if (answer.Status == PromptStatus.None) keyword = "S"; // Enter = default 状态
                else if (answer.Status == PromptStatus.OK) keyword = answer.StringResult;
                else return; // cancelled: nothing changes

                GbtPackAction action;
                if (!GbtPackCommands.TryParseAction(keyword, out action)) { Message(doc, "未知选项，未做任何更改。"); return; }
                switch (action)
                {
                    case GbtPackAction.List:
                        Message(doc, GbtPackCommands.FormatCachedList(runtime));
                        break;
                    case GbtPackAction.Builtin:
                        Message(doc, GbtPackCommands.ActivateBuiltin(runtime));
                        break;
                    case GbtPackAction.Cache:
                    {
                        Message(doc, GbtPackCommands.FormatCachedList(runtime));
                        var idOpts = new PromptStringOptions("\n请输入要使用的缓存标准包 id: ");
                        idOpts.AllowSpaces = false;
                        PromptResult id = doc.Editor.GetString(idOpts);
                        if (id.Status != PromptStatus.OK) return;
                        Message(doc, GbtPackCommands.ActivateCached(runtime, id.StringResult));
                        break;
                    }
                    case GbtPackAction.Path:
                    {
                        var pathOpts = new PromptStringOptions("\n请输入标准包源目录（本地或 UNC 路径）: ");
                        pathOpts.AllowSpaces = true;
                        PromptResult path = doc.Editor.GetString(pathOpts);
                        if (path.Status != PromptStatus.OK) return;
                        Message(doc, "正在同步标准包源目录（最多等待 " +
                            GbtPackCommands.InteractiveSyncTimeout.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " 秒）…");
                        Message(doc, GbtPackCommands.BindSource(runtime, path.StringResult,
                            GbtPackCommands.InteractiveSyncTimeout, System.Threading.CancellationToken.None));
                        break;
                    }
                    default:
                        Message(doc, GbtPackCommands.FormatStatus(runtime));
                        break;
                }
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "标准包操作失败：" + ex.Message);
            }
            finally { RefreshPanelPackStatus(); }
        }

        /// <summary>
        /// V15-S1c: bounded (15 s) foreground sync of the configured source. The sync runs on a worker but the
        /// result is applied and printed on this command thread only.
        /// </summary>
        [CommandMethod("GBTPACKSYNC")]
        public static void GbtPackSync()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            try
            {
                GbtPackRuntime runtime = GbtPackRuntime.Default;
                runtime.EnsureInitialized();
                if (!string.IsNullOrEmpty(runtime.ConfiguredSourceRoot))
                    Message(doc, "正在同步标准包源目录（最多等待 " +
                        GbtPackCommands.InteractiveSyncTimeout.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " 秒）…");
                Message(doc, GbtPackCommands.SyncConfigured(runtime, GbtPackCommands.InteractiveSyncTimeout, System.Threading.CancellationToken.None));
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "标准包同步失败：" + ex.Message);
            }
            finally { RefreshPanelPackStatus(); }
        }

        [CommandMethod("GBTHELP")]
        public static void GbtHelp()
        {
            Document doc = ActiveDocument;
            if (doc == null) return;
            Message(doc, "GBT 主窗口 | GBTFRAME 图框 | GBTDIM 标注 | GBTSYM 符号 | GBTPRO 方案 | GBTQ 一键套用 | GBTBOXFIT/GBTFRAMEFIT 框选智能套框 | GBTPANEL 国标面板 | GBTRIBBON 国标功能区 | GBTBUILD 建全部行业样式 | GBTRESTYLE 按标准包改所选标注 | GBTRESTYLEALL 按标准包改全图标注 | GBTSELFTEST 自检");
            Message(doc, "GBTLAYERS 初始化当前行业基础图层（仅补建缺失图层，保留已有图层设置）");
            Message(doc, "GBTPACK 标准包：状态(S)/列表(L)/内置(B)/缓存(C)/源目录(P) | GBTPACKSYNC 立即同步已绑定的标准包源目录（最多等待 15 秒，失败时继续使用当前包）");
            Message(doc, "GBTMAP 点选历史图框，建立并导出属性映射规则（不修改图纸） | GBTRESOURCE 浏览并插入当前标准包的企业图框、符号");
            Message(doc, "GBTEXPORTPACK 只读抽取当前图纸的图层、文字样式、标注样式和含属性图块到新目录（不修改图纸），供标准包制作工具导入");
            Message(doc, "图框：模型空间按 1:N 放大绘制；布局纸空间按 1:1 绘制，可勾选“布局纸空间同时创建比例视口”生成 1:N 视口。GBTBOXFIT 框选图形自动推荐图幅/方向/比例（仅模型空间）。");
        }
    }
}
