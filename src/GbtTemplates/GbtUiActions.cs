using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    internal enum GbtCommandId
    {
        Panel,
        Ribbon,
        Frame,
        FrameFit,
        Quick,
        Dim,
        Layers,
        Restyle,
        RestyleAll,
        Build,
        Symbol,
        Resource,
        Map,
        Pack,
        PackSync,
        Classic,
        Profiles,
        Help,
        UiAction,
    }

    /// <summary>V15-S4b: the only command strings the Ribbon/panel may send to AutoCAD.</summary>
    internal static class GbtUiActions
    {
        public static string GetCommandName(GbtCommandId id)
        {
            switch (id)
            {
                case GbtCommandId.Panel: return "GBTPANEL";
                case GbtCommandId.Ribbon: return "GBTRIBBON";
                case GbtCommandId.Frame: return "GBTFRAME";
                case GbtCommandId.FrameFit: return "GBTFRAMEFIT";
                case GbtCommandId.Quick: return "GBTQ";
                case GbtCommandId.Dim: return "GBTDIM";
                case GbtCommandId.Layers: return "GBTLAYERS";
                case GbtCommandId.Restyle: return "GBTRESTYLE";
                case GbtCommandId.RestyleAll: return "GBTRESTYLEALL";
                case GbtCommandId.Build: return "GBTBUILD";
                case GbtCommandId.Symbol: return "GBTSYM";
                case GbtCommandId.Resource: return "GBTRESOURCE";
                case GbtCommandId.Map: return "GBTMAP";
                case GbtCommandId.Pack: return "GBTPACK";
                case GbtCommandId.PackSync: return "GBTPACKSYNC";
                case GbtCommandId.Classic: return "GBT";
                case GbtCommandId.Profiles: return "GBTPRO";
                case GbtCommandId.Help: return "GBTHELP";
                case GbtCommandId.UiAction: return "GBTUIACTION";
                default: throw new ArgumentOutOfRangeException("id", id, "未知的命令标识。");
            }
        }

        /// <summary>Command name plus the trailing space that executes it.</summary>
        public static string FormatExecuteString(GbtCommandId id)
        {
            return GetCommandName(id) + " ";
        }

        /// <summary>Layer of the common or discipline group by name; null when the pack does not declare it.</summary>
        public static GbtLayerSpec FindLayer(GbtStandardPack pack, string discipline, string name)
        {
            if (pack == null || string.IsNullOrWhiteSpace(name)) return null;
            foreach (GbtLayerSpec layer in pack.GetLayers(discipline))
                if (string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase)) return layer;
            return null;
        }

        public static GbtPackResourceRef FindResource(GbtStandardPack pack, GbtResourceKind kind, string id)
        {
            if (pack == null || string.IsNullOrEmpty(id)) return null;
            IReadOnlyList<GbtPackResourceRef> items = kind == GbtResourceKind.Frame ? pack.Frames : pack.Symbols;
            foreach (GbtPackResourceRef item in items)
                if (item.Kind == kind && string.Equals(item.Id, id, StringComparison.Ordinal)) return item;
            return null;
        }
    }

    internal delegate bool GbtDispatch(out string error);

    internal enum GbtPanelActionKind
    {
        InsertFrame,
        BoxFitFrame,
        InsertBuiltinSymbol,
        InitializeLayers,
        SetCurrentLayer,
        InsertEnterpriseFrame,
        InsertEnterpriseSymbol,
        RestyleSelection,
    }

    /// <summary>V15-S4b: immutable description of one panel click, executed later by a command.</summary>
    internal sealed class GbtPanelActionRequest
    {
        private readonly GbtSettings _settings;

        public GbtPanelActionRequest(GbtPanelActionKind kind, string documentKey, string packId = null,
            string packVersion = null, string snapshotRoot = null, GbtSettings settings = null, string symbolKey = null,
            string resourceId = null, string layerName = null, DateTime? createdUtc = null)
        {
            Kind = kind;
            DocumentKey = documentKey;
            PackId = packId;
            PackVersion = packVersion;
            SnapshotRoot = snapshotRoot;
            _settings = settings == null ? null : settings.Clone();
            SymbolKey = symbolKey;
            ResourceId = resourceId;
            LayerName = layerName;
            CreatedUtc = createdUtc ?? DateTime.UtcNow;
        }

        public GbtPanelActionKind Kind { get; }
        public string DocumentKey { get; }
        public string PackId { get; }
        public string PackVersion { get; }
        public string SnapshotRoot { get; }
        /// <summary>A fresh copy on every read.</summary>
        public GbtSettings Settings { get { return _settings == null ? null : _settings.Clone(); } }
        public string SymbolKey { get; }
        public string ResourceId { get; }
        public string LayerName { get; }
        public DateTime CreatedUtc { get; }

        /// <summary>Uses a resource file of one specific pack snapshot.</summary>
        public bool IsEnterpriseResource
        {
            get { return Kind == GbtPanelActionKind.InsertEnterpriseFrame || Kind == GbtPanelActionKind.InsertEnterpriseSymbol; }
        }

        public bool Validate(out string error)
        {
            if (!Enum.IsDefined(typeof(GbtPanelActionKind), Kind)) error = "未知的面板操作。";
            else if (string.IsNullOrWhiteSpace(DocumentKey)) error = "缺少目标图纸标识。";
            else if (Kind == GbtPanelActionKind.SetCurrentLayer)
                error = string.IsNullOrWhiteSpace(LayerName) ? "请先选择图层。" : null;
            else if (_settings == null) error = "缺少绘图设置。";
            else if (Kind == GbtPanelActionKind.InsertBuiltinSymbol && !IsBuiltinSymbol(SymbolKey)) error = "请先选择有效的符号。";
            else if (IsEnterpriseResource && string.IsNullOrWhiteSpace(ResourceId)) error = "请先选择企业资源。";
            else if (IsEnterpriseResource && (string.IsNullOrWhiteSpace(PackId) || string.IsNullOrWhiteSpace(SnapshotRoot)))
                error = "当前标准包没有可用的本地快照，请先同步。";
            else error = null;
            return error == null;
        }

        // GbtCatalog.GetSymbol falls back to the first symbol, so it cannot validate a key.
        private static bool IsBuiltinSymbol(string key)
        {
            foreach (SymbolSpec s in GbtCatalog.Symbols)
                if (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>V15-S4b: thread-safe single slot; a request is handed out at most once.</summary>
    internal sealed class GbtPanelActionQueue
    {
        /// <summary>A click that has not reached its command within this time is never executed.</summary>
        internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

        private readonly object _lock = new object();
        private GbtPanelActionRequest _pending;

        private static bool IsExpired(GbtPanelActionRequest request)
        {
            return DateTime.UtcNow - request.CreatedUtc > Lifetime;
        }

        public bool HasPending { get { lock (_lock) return _pending != null; } }

        public bool TryEnqueue(GbtPanelActionRequest request, out string error)
        {
            if (request == null) { error = "缺少面板操作。"; return false; }
            if (!request.Validate(out error)) return false;
            lock (_lock)
            {
                if (_pending != null && !IsExpired(_pending)) { error = "上一个面板操作尚未执行，请稍候。"; return false; }
                _pending = request;
                return true;
            }
        }

        /// <summary>Queues and sends the command; the slot is emptied again when sending fails or throws.</summary>
        public bool TryEnqueueAndDispatch(GbtPanelActionRequest request, GbtDispatch dispatch, out string error)
        {
            if (!TryEnqueue(request, out error)) return false;
            bool sent = false;
            try { sent = dispatch(out error); }
            finally { if (!sent) Clear(); }
            return sent;
        }

        /// <summary>Empties the slot; succeeds only if the request still targets this document (and pack snapshot).</summary>
        public bool TryConsume(string currentDocumentKey, string currentPackId, string currentSnapshotRoot,
            out GbtPanelActionRequest request, out string error)
        {
            GbtPanelActionRequest taken;
            lock (_lock)
            {
                taken = _pending;
                _pending = null;
            }

            request = null;
            if (taken == null) error = "没有待执行的面板操作。";
            else if (!string.Equals(taken.DocumentKey, currentDocumentKey, StringComparison.Ordinal))
                error = "当前图纸已切换，面板操作已取消，请在目标图纸中重新点击。";
            else if (IsExpired(taken)) error = "面板操作已过期，请重新点击。";
            else if ((taken.IsEnterpriseResource || taken.PackId != null) &&
                (!string.Equals(taken.PackId, currentPackId, StringComparison.Ordinal) ||
                 !string.Equals(taken.SnapshotRoot, currentSnapshotRoot, StringComparison.Ordinal)))
                error = taken.IsEnterpriseResource
                    ? "标准包已切换或更新，所选企业资源已失效，请重新选择。"
                    : "标准包已切换或更新，面板操作已取消，请重新点击。";
            else
            {
                request = taken;
                error = null;
            }
            return request != null;
        }

        public void Clear()
        {
            lock (_lock) _pending = null;
        }

        public void ClearForDocument(string documentKey)
        {
            lock (_lock)
                if (_pending != null && string.Equals(_pending.DocumentKey, documentKey, StringComparison.Ordinal))
                    _pending = null;
        }
    }
}
