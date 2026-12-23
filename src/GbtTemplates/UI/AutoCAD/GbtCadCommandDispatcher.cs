#if AUTOCAD
using System;
using System.Globalization;
using System.Windows.Input;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

namespace GbtTemplates
{
    /// <summary>A button action that can only send one whitelisted command.</summary>
    internal sealed class GbtCadCommand : ICommand
    {
        private readonly GbtCommandId _id;

        public GbtCadCommand(GbtCommandId id)
        {
            _id = id;
        }

        public event EventHandler CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object parameter) { return true; }

        public void Execute(object parameter)
        {
            try
            {
                string error;
                if (GbtCadCommandDispatcher.TryDispatch(_id, out error)) return;
                GbtLog.Warn(error);
                // There may be no drawing whose command line could show the message.
                System.Windows.MessageBox.Show(error, GbtRibbonHost.TabTitle);
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }
    }

    /// <summary>Shared by the Ribbon and the panel. Desktop only.</summary>
    internal static class GbtCadCommandDispatcher
    {
        private const string NoDocumentMessage = "当前没有打开的图形文档，无法执行此命令。";

        private static bool _documentEventsAttached;
        private static string _activeDocumentKey;

        internal static readonly GbtPanelActionQueue PendingActions = new GbtPanelActionQueue();

        internal static bool TryDispatch(GbtCommandId commandId, out string error)
        {
            try
            {
                DocumentCollection documents = AcadApp.DocumentManager;
                Document doc = documents == null ? null : documents.MdiActiveDocument;
                if (doc == null)
                {
                    error = NoDocumentMessage;
                    return false;
                }
                doc.SendStringToExecute(GbtUiActions.FormatExecuteString(commandId), true, false, false);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                error = "执行命令失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Captures the drawing, pack snapshot and panel selection of one click and sends GBTUIACTION. Nothing stays
        /// queued when this returns false.
        /// </summary>
        internal static bool TryDispatchPanelAction(GbtPanelActionKind kind, GbtSettings workingSettings,
            string symbolKey, string resourceId, string layerName, out string error)
        {
            try
            {
                DocumentCollection documents = AcadApp.DocumentManager;
                Document doc = documents == null ? null : documents.MdiActiveDocument;
                if (doc == null)
                {
                    error = NoDocumentMessage;
                    return false;
                }
                // A running command would swallow the command string as its own input.
                if (Convert.ToInt32(AcadApp.GetSystemVariable("CMDACTIVE"), CultureInfo.InvariantCulture) != 0)
                {
                    error = "请先结束当前命令，再使用面板操作。";
                    return false;
                }

                GbtStandardPack pack = GbtPackRuntime.EffectivePack;
                var request = new GbtPanelActionRequest(kind, GetDocumentKey(doc), pack.Manifest.Id,
                    Convert.ToString(pack.Manifest.Version, CultureInfo.InvariantCulture), pack.SnapshotRoot,
                    workingSettings, symbolKey, resourceId, layerName);
                return PendingActions.TryEnqueueAndDispatch(request,
                    (out string dispatchError) => TryDispatch(GbtCommandId.UiAction, out dispatchError), out error);
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                error = "执行面板操作失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>Identity of an open drawing for the lifetime of that drawing.</summary>
        internal static string GetDocumentKey(Document doc)
        {
            return doc == null ? null : doc.UnmanagedObject.ToInt64().ToString(CultureInfo.InvariantCulture);
        }

        internal static void AttachDocumentEvents()
        {
            if (_documentEventsAttached) return;
            DocumentCollection documents = AcadApp.DocumentManager;
            if (documents == null) return;
            _activeDocumentKey = GetDocumentKey(documents.MdiActiveDocument);
            documents.DocumentActivated += OnDocumentActivated;
            documents.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            _documentEventsAttached = true;
        }

        internal static void DetachDocumentEvents()
        {
            PendingActions.Clear();
            if (!_documentEventsAttached) return;
            _documentEventsAttached = false;
            DocumentCollection documents = AcadApp.DocumentManager;
            if (documents == null) return;
            documents.DocumentActivated -= OnDocumentActivated;
            documents.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
        }

        // Switching drawings cancels what was still waiting for the previous one.
        private static void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            try
            {
                string key = GetDocumentKey(e.Document);
                if (!string.Equals(key, _activeDocumentKey, StringComparison.Ordinal))
                    PendingActions.ClearForDocument(_activeDocumentKey);
                _activeDocumentKey = key;
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            try { PendingActions.ClearForDocument(GetDocumentKey(e.Document)); }
            catch (Exception ex) { GbtLog.Error(ex); }
        }
    }
}
#endif
