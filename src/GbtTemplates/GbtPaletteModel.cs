using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    internal sealed class GbtPackStatusSummary
    {
        internal GbtPackStatusSummary(GbtStandardPack pack, string sourceKind, bool isSyncRunning, bool hasPendingResult,
            string statusNote, string lastError)
        {
            PackId = pack.Manifest.Id;
            PackName = pack.Manifest.Name;
            VersionText = pack.Manifest.Version.ToString();
            SourceKind = string.IsNullOrWhiteSpace(sourceKind) ? (pack.IsBuiltin ? "builtin" : "cache") : sourceKind;
            IsBuiltin = pack.IsBuiltin;
            IsSyncRunning = isSyncRunning;
            HasPendingResult = hasPendingResult;
            ErrorText = lastError ?? "";

            string text = SourceKind == "builtin" ? "内置标准包"
                : SourceKind == "cache" ? "本地缓存"
                : SourceKind == "synced" ? "已同步"
                : SourceKind;
            if (isSyncRunning) text += "，正在同步";
            else if (hasPendingResult) text += "，新版本待应用";
            else if (!string.IsNullOrWhiteSpace(lastError)) text += "，同步出错";
            if (!string.IsNullOrWhiteSpace(statusNote)) text += "；" + statusNote;
            StatusText = text;
        }

        public string PackId { get; }
        public string PackName { get; }
        public string VersionText { get; }
        public string SourceKind { get; }
        public bool IsBuiltin { get; }
        public bool IsSyncRunning { get; }
        public bool HasPendingResult { get; }
        public string StatusText { get; }
        public string ErrorText { get; }
    }

    internal sealed class GbtPaletteSymbolItem
    {
        internal GbtPaletteSymbolItem(SymbolSpec symbol)
        {
            Key = symbol.Key;
            Name = symbol.Name;
            Group = symbol.Group;
        }

        public string Key { get; }
        public string Name { get; }
        public string Group { get; }
    }

    internal sealed class GbtPaletteResourceItem
    {
        internal GbtPaletteResourceItem(GbtPackResourceRef resource)
        {
            IsFrame = resource.Kind == GbtResourceKind.Frame;
            Id = resource.Id;
            DisplayName = resource.Name;
            Discipline = resource.Discipline;
            ResourcePath = resource.RelativePath;
            ThumbnailPath = resource.ThumbnailPath;
            HasMapping = resource.Rule != null && resource.Rule.HasMapping;
        }

        public bool IsFrame { get; }
        public string Id { get; }
        public string DisplayName { get; }
        /// <summary>null = any discipline.</summary>
        public string Discipline { get; }
        public string ResourcePath { get; }
        public string ThumbnailPath { get; }
        public bool HasMapping { get; }
    }

    internal sealed class GbtPaletteLayerItem
    {
        internal GbtPaletteLayerItem(GbtLayerSpec layer, bool isCommon)
        {
            Name = layer.Name;
            Aci = layer.Aci;
            Linetype = layer.Linetype;
            LineWeightHundredthsMm = layer.LineWeightHundredthsMm;
            IsPlottable = layer.IsPlottable;
            IsCommon = isCommon;
        }

        public string Name { get; }
        public short Aci { get; }
        public string Linetype { get; }
        public int LineWeightHundredthsMm { get; }
        public bool IsPlottable { get; }
        public bool IsCommon { get; }
    }

    /// <summary>
    /// V15-S4b: CAD- and UI-free state of the modern panel. It edits a private working copy of the settings and
    /// never touches <see cref="GbtStateStore"/>.
    /// </summary>
    internal sealed class GbtPaletteModel
    {
        private GbtStandardPack _pack;
        private GbtSettings _settings;

        public GbtPaletteModel(GbtSettings persisted, GbtStandardPack pack)
        {
            if (pack == null) throw new ArgumentNullException("pack");
            var symbols = new List<GbtPaletteSymbolItem>();
            foreach (SymbolSpec s in GbtCatalog.Symbols) symbols.Add(new GbtPaletteSymbolItem(s));
            SymbolItems = symbols.AsReadOnly();

            string notice;
            _settings = GbtSettings.CreateWorkingSettings(persisted, pack, out notice);
            Rebuild(pack, null, false, false, notice, null);
        }

        public GbtPackStatusSummary PackStatus { get; private set; }
        public IReadOnlyList<string> DisciplineChoices { get; private set; }
        public IReadOnlyList<string> PaperChoices { get; private set; }
        /// <summary>Recommended scales as "1:N"; other valid scales are accepted too.</summary>
        public IReadOnlyList<string> ScaleChoices { get; private set; }
        public IReadOnlyList<GbtPaletteSymbolItem> SymbolItems { get; }
        public IReadOnlyList<GbtPaletteResourceItem> ResourceItems { get; private set; }
        public IReadOnlyList<GbtPaletteLayerItem> LayerItems { get; private set; }

        public string Discipline { get { return _settings.Discipline; } }
        public string Paper { get { return _settings.Paper; } }
        public double Scale { get { return _settings.Scale; } }

        public bool AlignDimText
        {
            get { return _settings.AlignDimTextWithDimensionLine; }
            set { _settings.AlignDimTextWithDimensionLine = value; }
        }

        public string SelectedResourceId { get; private set; }
        /// <summary>Frame and symbol ids may collide; meaningful only while <see cref="SelectedResourceId"/> is set.</summary>
        public bool SelectedResourceIsFrame { get; private set; }
        public string SelectedLayerName { get; private set; }

        public GbtSettings CreateSettingsSnapshot()
        {
            return _settings.Clone();
        }

        public void RefreshPack(GbtStandardPack pack, string sourceKind, bool isSyncRunning, bool hasPendingResult,
            string statusNote, string lastError)
        {
            if (pack == null) throw new ArgumentNullException("pack");
            if (pack.Manifest.Id != _pack.Manifest.Id || pack.Manifest.Version != _pack.Manifest.Version ||
                pack.SnapshotRoot != _pack.SnapshotRoot)
            {
                SelectedResourceId = null;
                SelectedLayerName = null;
            }

            bool align = AlignDimText;
            string notice;
            _settings = GbtSettings.CreateWorkingSettings(_settings, pack, out notice);
            AlignDimText = align;
            string note = string.IsNullOrWhiteSpace(statusNote) ? notice
                : notice == null ? statusNote : statusNote + "；" + notice;
            Rebuild(pack, sourceKind, isSyncRunning, hasPendingResult, note, lastError);
        }

        public bool TrySetDiscipline(string name)
        {
            string match = FindChoice(DisciplineChoices, name);
            if (match == null || match == _settings.Discipline) return false;
            using (GbtPackRuntime.UsePackScope(_pack))
            {
                bool align = AlignDimText;
                GbtTitleBlockModel.ApplyDisciplineSwitch(_settings, match);
                AlignDimText = align;
            }
            RebuildLayers();
            return true;
        }

        public bool TrySetPaper(string name)
        {
            string match = FindChoice(PaperChoices, name);
            if (match == null || match == _settings.Paper) return false;
            using (GbtPackRuntime.UsePackScope(_pack)) ChangePaper(match);
            return true;
        }

        public bool TrySetScale(string text, out string error)
        {
            double scale;
            if (!GbtCatalog.TryParseScale(text, out scale, out error)) return false;
            if (scale == _settings.Scale) return true;
            using (GbtPackRuntime.UsePackScope(_pack)) GbtTitleBlockModel.ApplyScaleChange(_settings, scale);
            _settings.SymbolScale = _settings.Scale;
            return true;
        }

        public bool SelectResource(string id, bool isFrame)
        {
            if (!HasResource(id, isFrame)) return false;
            SelectedResourceId = id;
            SelectedResourceIsFrame = isFrame;
            return true;
        }

        public bool SelectLayer(string name)
        {
            if (!HasLayer(name)) return false;
            SelectedLayerName = name;
            return true;
        }

        public IReadOnlyList<GbtPaletteSymbolItem> FilterSymbols(string query)
        {
            return Filter(SymbolItems, query, s => new[] { s.Name, s.Key, s.Group });
        }

        public IReadOnlyList<GbtPaletteResourceItem> FilterResources(string query, bool? framesOnly = null)
        {
            IReadOnlyList<GbtPaletteResourceItem> items = ResourceItems;
            if (framesOnly.HasValue)
            {
                var kind = new List<GbtPaletteResourceItem>();
                foreach (GbtPaletteResourceItem r in items)
                    if (r.IsFrame == framesOnly.Value) kind.Add(r);
                items = kind.AsReadOnly();
            }
            return Filter(items, query, r => new[] { r.Id, r.DisplayName, r.Discipline });
        }

        public IReadOnlyList<GbtPaletteLayerItem> FilterLayers(string query)
        {
            return Filter(LayerItems, query, l => new[] { l.Name, l.Linetype });
        }

        private void Rebuild(GbtStandardPack pack, string sourceKind, bool isSyncRunning, bool hasPendingResult,
            string statusNote, string lastError)
        {
            _pack = pack;
            PackStatus = new GbtPackStatusSummary(pack, sourceKind, isSyncRunning, hasPendingResult, statusNote, lastError);

            var disciplines = new List<string>();
            foreach (DisciplineSpec d in pack.GetDisciplines()) disciplines.Add(d.Name);
            DisciplineChoices = disciplines.AsReadOnly();

            using (GbtPackRuntime.UsePackScope(pack))
            {
                var papers = new List<string>();
                foreach (PaperSpec p in GbtCatalog.GetActiveFramePapers()) papers.Add(p.Name);
                PaperChoices = papers.AsReadOnly();

                var scales = new List<string>();
                foreach (double s in GbtCatalog.GetActiveRecommendedScales()) scales.Add(GbtCatalog.FormatScale(s));
                ScaleChoices = scales.AsReadOnly();

                // Normalize() keeps any known paper, even one this pack does not offer.
                if (!papers.Contains(_settings.Paper)) ChangePaper(papers.Contains("A4") ? "A4" : papers[0]);
            }

            var resources = new List<GbtPaletteResourceItem>();
            foreach (GbtPackResourceRef r in pack.Frames) resources.Add(new GbtPaletteResourceItem(r));
            foreach (GbtPackResourceRef r in pack.Symbols) resources.Add(new GbtPaletteResourceItem(r));
            ResourceItems = resources.AsReadOnly();
            if (!HasResource(SelectedResourceId, SelectedResourceIsFrame)) SelectedResourceId = null;

            RebuildLayers();
        }

        /// <summary>Caller holds the pack scope. The dim preset is reloaded; the text alignment choice survives.</summary>
        private void ChangePaper(string paper)
        {
            bool align = AlignDimText;
            GbtTitleBlockModel.ApplyPaperChange(_settings, paper);
            AlignDimText = align;
        }

        private void RebuildLayers()
        {
            int common = _pack.GetCommonLayers().Count;
            var layers = new List<GbtPaletteLayerItem>();
            foreach (GbtLayerSpec l in _pack.GetLayers(_settings.Discipline))
                layers.Add(new GbtPaletteLayerItem(l, layers.Count < common));
            LayerItems = layers.AsReadOnly();
            if (!HasLayer(SelectedLayerName)) SelectedLayerName = null;
        }

        private bool HasResource(string id, bool isFrame)
        {
            foreach (GbtPaletteResourceItem r in ResourceItems)
                if (r.IsFrame == isFrame && r.Id == id) return true;
            return false;
        }

        private bool HasLayer(string name)
        {
            foreach (GbtPaletteLayerItem l in LayerItems)
                if (l.Name == name) return true;
            return false;
        }

        private static string FindChoice(IReadOnlyList<string> choices, string value)
        {
            foreach (string choice in choices)
                if (string.Equals(choice, value, StringComparison.OrdinalIgnoreCase)) return choice;
            return null;
        }

        private static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> items, string query, Func<T, string[]> searchable)
        {
            string q = query == null ? "" : query.Trim();
            if (q.Length == 0) return items;
            var result = new List<T>();
            foreach (T item in items)
            {
                foreach (string value in searchable(item))
                {
                    if (value == null || value.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    result.Add(item);
                    break;
                }
            }
            return result.AsReadOnly();
        }
    }
}
