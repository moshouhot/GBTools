#if AUTOCAD
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

namespace GbtTemplates
{
    /// <summary>
    /// Single lifecycle owner of the AutoCAD desktop UI. Never call from a headless host.
    /// </summary>
    internal static class GbtUiHost
    {
        private static bool _started;

        internal static GbtColorTheme CurrentTheme { get; private set; }

        internal static void Start()
        {
            if (_started) return;
            AcadApp.SystemVariableChanged += OnSystemVariableChanged;
            _started = true;
            GbtExtensionApp.IsDesktopUiActive = true;
            // A UI failure here must never disable the commands.
            try
            {
                RefreshTheme();
                GbtCadCommandDispatcher.AttachDocumentEvents();
                GbtRibbonHost.EnsureAttached();
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        internal static void Stop()
        {
            if (!_started) return;
            AcadApp.SystemVariableChanged -= OnSystemVariableChanged;
            _started = false;
            GbtExtensionApp.IsDesktopUiActive = false;
            try { GbtCadCommandDispatcher.DetachDocumentEvents(); }
            catch (Exception ex) { GbtLog.Error(ex); }
            GbtPaletteHost.Stop();
            GbtRibbonHost.Stop();
        }

        internal static void ShowPanel()
        {
            Start();
            GbtPaletteHost.Show();
        }

        /// <summary>Updates the panel's pack status if the panel exists; never creates it.</summary>
        internal static void RefreshPackStatus()
        {
            try { GbtPaletteHost.RefreshPack(); }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        /// <summary>Adds the ribbon tab if it is missing and says what happened.</summary>
        internal static string EnsureRibbon()
        {
            Start();
            return GbtRibbonHost.EnsureAttached()
                ? "“国标工具”功能区选项卡已加载。"
                : "功能区尚未就绪，将在初始化后自动加载；如功能区已关闭，请先运行 RIBBON。";
        }

        private static void RefreshTheme()
        {
            try { CurrentTheme = GbtThemeModel.ParseColorTheme(AcadApp.GetSystemVariable("COLORTHEME")); }
            catch (Exception ex) { GbtLog.Warn("读取 COLORTHEME 失败：" + ex.Message); }
            GbtRibbonHost.UpdateTheme(CurrentTheme);
            GbtPaletteHost.UpdateTheme(CurrentTheme);
        }

        private static void OnSystemVariableChanged(object sender, SystemVariableChangedEventArgs e)
        {
            try
            {
                if (string.Equals(e.Name, "COLORTHEME", StringComparison.OrdinalIgnoreCase)) RefreshTheme();
                else if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase))
                    GbtRibbonHost.ScheduleReattachAfterWorkspaceChange();
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }
    }
}
#endif
