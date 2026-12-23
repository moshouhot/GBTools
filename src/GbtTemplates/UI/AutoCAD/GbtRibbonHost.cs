#if AUTOCAD
using System;
using System.Collections;
using System.Windows.Threading;
using Autodesk.Windows;
using Exception = System.Exception;
using Orientation = System.Windows.Controls.Orientation;

namespace GbtTemplates
{
    /// <summary>
    /// The "国标工具" ribbon tab. AutoCAD may replace the ribbon or its tabs at any time, so the tab is always looked up
    /// by Id and no RibbonControl or RibbonTab is kept. Desktop only, UI thread only.
    /// </summary>
    internal static class GbtRibbonHost
    {
        internal const string TabId = "GBT_RIBBON_TAB";
        internal const string TabTitle = "国标工具";

        private static GbtColorTheme _theme;
        private static DispatcherOperation _pendingReattach;
        private static bool _waitingForRibbon;
        private static bool _attaching;
        private static bool _attached;
        private static bool _stopped;

        /// <summary>Adds the tab if it is missing. False while AutoCAD has no ribbon yet.</summary>
        internal static bool EnsureAttached(bool forceRefreshIcons = false)
        {
            _stopped = false;
            if (_attaching) return false;

            RibbonControl ribbon = ComponentManager.Ribbon;
            if (ribbon == null)
            {
                WaitForRibbon();
                return false;
            }
            StopWaitingForRibbon();

            _attaching = true;
            try
            {
                RibbonTab tab = FindTab(ribbon);
                if (tab == null) ribbon.Tabs.Add(BuildTab());
                else if (forceRefreshIcons) RefreshIcons(tab);
                _attached = true;
                return true;
            }
            finally { _attaching = false; }
        }

        internal static void UpdateTheme(GbtColorTheme theme)
        {
            _theme = theme;
            if (!_attached) return;
            RibbonControl ribbon = ComponentManager.Ribbon;
            RibbonTab tab = ribbon == null ? null : FindTab(ribbon);
            if (tab != null) RefreshIcons(tab);
        }

        /// <summary>One coalesced idle callback, after AutoCAD has rebuilt the workspace tabs.</summary>
        internal static void ScheduleReattachAfterWorkspaceChange()
        {
            if (_stopped || _pendingReattach != null) return;
            _pendingReattach = Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle, new Action(Reattach));
        }

        internal static void Stop()
        {
            _stopped = true;
            StopWaitingForRibbon();
            if (_pendingReattach != null)
            {
                _pendingReattach.Abort();
                _pendingReattach = null;
            }

            if (!_attached) return;
            _attached = false;
            RibbonControl ribbon = ComponentManager.Ribbon;
            RibbonTab tab = ribbon == null ? null : FindTab(ribbon);
            if (tab != null) ribbon.Tabs.Remove(tab);
        }

        private static void Reattach()
        {
            _pendingReattach = null;
            if (_stopped) return;
            try { EnsureAttached(); }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        private static void WaitForRibbon()
        {
            if (_waitingForRibbon) return;
            ComponentManager.ItemInitialized += OnItemInitialized;
            _waitingForRibbon = true;
        }

        private static void StopWaitingForRibbon()
        {
            if (!_waitingForRibbon) return;
            ComponentManager.ItemInitialized -= OnItemInitialized;
            _waitingForRibbon = false;
        }

        private static void OnItemInitialized(object sender, RibbonItemEventArgs e)
        {
            if (_stopped || _attaching) return;
            try
            {
                if (ComponentManager.Ribbon != null) EnsureAttached();
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        private static RibbonTab FindTab(RibbonControl ribbon)
        {
            foreach (RibbonTab tab in ribbon.Tabs)
                if (string.Equals(tab.Id, TabId, StringComparison.Ordinal)) return tab;
            return null;
        }

        private static RibbonTab BuildTab()
        {
            var tab = new RibbonTab { Title = TabTitle, Id = TabId };
            tab.Panels.Add(NewPanel("起图与图框",
                Large(GbtCommandId.Panel, "国标面板", "打开国标侧边面板"),
                Large(GbtCommandId.Frame, "插入图框", "选择图幅和比例后插入图框"),
                Column(
                    Small(GbtCommandId.FrameFit, "框选套框", "框选图形，按推荐图幅和比例套框"),
                    Small(GbtCommandId.Quick, "快速套用", "按上次的设置一键套用"))));
            tab.Panels.Add(NewPanel("标注与图层",
                Large(GbtCommandId.Dim, "标注样式", "设置国标标注样式"),
                Large(GbtCommandId.Layers, "初始化图层", "建立当前专业的图层"),
                Column(
                    Small(GbtCommandId.Restyle, "所选洗图", "只修改所选标注的样式"),
                    Small(GbtCommandId.RestyleAll, "全图洗图", "修改全图（模型和所有布局）标注的样式"),
                    Small(GbtCommandId.Build, "补建样式", "补建全部行业样式"))));
            tab.Panels.Add(NewPanel("符号与企业资源",
                Large(GbtCommandId.Symbol, "插入符号", "插入国标符号"),
                Large(GbtCommandId.Resource, "企业资源", "插入院标图框和符号"),
                Small(GbtCommandId.Map, "图框映射", "为旧图框建立属性映射")));
            tab.Panels.Add(NewPanel("标准包与工具",
                Large(GbtCommandId.Pack, "标准包", "管理院标标准包"),
                Large(GbtCommandId.PackSync, "同步院标", "从绑定的来源同步标准包"),
                Column(
                    Small(GbtCommandId.Classic, "经典窗口", "打开经典主窗口"),
                    Small(GbtCommandId.Profiles, "方案", "管理设置方案"),
                    Small(GbtCommandId.Help, "帮助", "列出全部国标命令"))));
            return tab;
        }

        private static RibbonPanel NewPanel(string title, params RibbonItem[] items)
        {
            var source = new RibbonPanelSource { Title = title };
            foreach (RibbonItem item in items) source.Items.Add(item);
            return new RibbonPanel { Source = source };
        }

        private static RibbonRowPanel Column(params RibbonButton[] buttons)
        {
            var column = new RibbonRowPanel();
            foreach (RibbonButton button in buttons)
            {
                if (column.Items.Count > 0) column.Items.Add(new RibbonRowBreak());
                column.Items.Add(button);
            }
            return column;
        }

        private static RibbonButton Large(GbtCommandId id, string text, string tip)
        {
            return NewButton(id, text, tip, RibbonItemSize.Large, Orientation.Vertical);
        }

        private static RibbonButton Small(GbtCommandId id, string text, string tip)
        {
            return NewButton(id, text, tip, RibbonItemSize.Standard, Orientation.Horizontal);
        }

        private static RibbonButton NewButton(GbtCommandId id, string text, string tip, RibbonItemSize size,
            Orientation orientation)
        {
            string command = GbtUiActions.GetCommandName(id);
            var button = new RibbonButton
            {
                Id = TabId + "_" + command,
                Text = text,
                ShowText = true,
                ShowImage = true,
                Size = size,
                Orientation = orientation,
                ToolTip = tip + "（" + command + "）",
                CommandParameter = id,
                CommandHandler = new GbtCadCommand(id),
            };
            ApplyImages(button, id);
            return button;
        }

        private static void ApplyImages(RibbonButton button, GbtCommandId id)
        {
            GbtThemePalette palette = GbtThemeModel.GetPalette(_theme);
            button.Image = GbtRibbonImages.Create(id, palette, 16);
            button.LargeImage = GbtRibbonImages.Create(id, palette, 32);
        }

        private static void RefreshIcons(RibbonTab tab)
        {
            foreach (RibbonPanel panel in tab.Panels) RefreshIcons(panel.Source.Items);
        }

        private static void RefreshIcons(IEnumerable items)
        {
            foreach (object item in items)
            {
                if (item is RibbonRowPanel row) RefreshIcons(row.Items);
                else if (item is RibbonButton button && button.CommandParameter is GbtCommandId id)
                    ApplyImages(button, id);
            }
        }
    }
}
#endif
