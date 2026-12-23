#if AUTOCAD
using System;
using Autodesk.AutoCAD.Windows;
using Exception = System.Exception;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S4d: owns the single dockable palette. Reached only through <see cref="GbtUiHost"/>; never from a
    /// headless host.
    /// </summary>
    internal static class GbtPaletteHost
    {
        private const string Title = "国标工具";
        // AutoCAD stores the dock position and size under this id; do not change it.
        private static readonly Guid PaletteGuid = new Guid("D47E9D7B-514A-4B2C-8F8D-1E7B6A9C3F10");

        private static PaletteSet _palette;
        private static GbtPaletteView _view;
        private static GbtColorTheme _theme;

        internal static void Show()
        {
            if (_palette == null)
            {
                Create();
                return;
            }
            _palette.Visible = true;
            RefreshPack();
        }

        internal static void UpdateTheme(GbtColorTheme theme)
        {
            _theme = theme;
            GbtPaletteView view = _view;
            if (view != null) OnViewThread(view, () => view.ApplyTheme(theme));
        }

        internal static void RefreshPack()
        {
            GbtPaletteView view = _view;
            if (view != null) OnViewThread(view, () => ApplyPack(view));
        }

        internal static void Stop()
        {
            PaletteSet palette = _palette;
            GbtPaletteView view = _view;
            _palette = null;
            _view = null;
            if (view != null)
            {
                view.CommandRequested -= OnCommand;
                view.PanelActionRequested -= OnPanelAction;
                GbtPackRuntime.Default.StateChanged -= RefreshPack;
            }
            if (palette == null) return;
            try
            {
                palette.Visible = false;
                palette.Dispose();
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        private static void Create()
        {
            GbtPackRuntime runtime = GbtPackRuntime.Default;
            runtime.EnsureInitialized();
            GbtStandardPack pack = runtime.Current;

            GbtSettings persisted = null;
            GbtLoadResult<GbtPersistedState> loaded = GbtStateStore.Default.LoadState();
            if (loaded.Success) persisted = loaded.Value.LastUiSettings.Clone();
            else GbtLog.Warn("面板读取上次设置失败：" + loaded.Error);

            var view = new GbtPaletteView(new GbtPaletteModel(persisted, pack), pack, _theme);
            ApplyPack(view);

            var palette = new PaletteSet(Title, PaletteGuid);
            try
            {
                palette.Style = PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowCloseButton |
                    PaletteSetStyles.ShowPropertiesMenu | PaletteSetStyles.Snappable;
                palette.MinimumSize = new System.Drawing.Size(300, 420);
                palette.Size = new System.Drawing.Size(340, 640);
                palette.DockEnabled = DockSides.Left | DockSides.Right | DockSides.None;
                palette.KeepFocus = false;
                palette.AddVisual(Title, view, true);
                palette.Visible = true;
                // AutoCAD ignores the dock side while the palette is hidden.
                palette.Dock = DockSides.Right;
            }
            catch
            {
                palette.Dispose();
                throw;
            }

            view.CommandRequested += OnCommand;
            view.PanelActionRequested += OnPanelAction;
            _view = view;
            _palette = palette;
            runtime.StateChanged += RefreshPack;
            // A sync may have finished between the first ApplyPack and the subscription.
            RefreshPack();
        }

        private static void ApplyPack(GbtPaletteView view)
        {
            GbtPackRuntime runtime = GbtPackRuntime.Default;
            runtime.EnsureInitialized();
            GbtStandardPack pack = runtime.Current;
            view.Model.RefreshPack(pack, runtime.ActiveSourceKind, runtime.IsSyncRunning, runtime.HasPendingResult,
                null, runtime.LastError);
            view.RefreshFromModel(pack);
        }

        private static void OnViewThread(GbtPaletteView view, Action action)
        {
            Action safe = () =>
            {
                try { action(); }
                catch (Exception ex) { GbtLog.Error(ex); }
            };
            if (view.Dispatcher.CheckAccess()) safe();
            else view.Dispatcher.BeginInvoke(safe);
        }

        private static void OnCommand(GbtCommandId id)
        {
            try { Dispatch(id); }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        // Never touches the drawing here: the click is queued and GBTUIACTION does the work.
        private static void OnPanelAction(GbtPanelActionKind kind, string key)
        {
            try
            {
                GbtPaletteView view = _view;
                if (view == null) return;

                string symbolKey = null, resourceId = null, layerName = null;
                switch (kind)
                {
                    case GbtPanelActionKind.InsertBuiltinSymbol: symbolKey = key; break;
                    case GbtPanelActionKind.SetCurrentLayer: layerName = key; break;
                    case GbtPanelActionKind.InsertEnterpriseFrame:
                    case GbtPanelActionKind.InsertEnterpriseSymbol: resourceId = key; break;
                }

                string error;
                if (GbtCadCommandDispatcher.TryDispatchPanelAction(kind, view.Model.CreateSettingsSnapshot(),
                    symbolKey, resourceId, layerName, out error)) return;
                ShowError(error);
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        private static void Dispatch(GbtCommandId id)
        {
            string error;
            if (!GbtCadCommandDispatcher.TryDispatch(id, out error)) ShowError(error);
        }

        private static void ShowError(string error)
        {
            GbtLog.Warn(error);
            if (_view != null) _view.ShowNotice(error);
        }
    }
}
#endif
