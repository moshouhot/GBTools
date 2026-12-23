using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace GbtTemplates
{
    /// <summary>V15-S1a: one file declared by a pack manifest (relative '/' path + lowercase SHA-256 hex).</summary>
    internal sealed class GbtPackFile
    {
        internal GbtPackFile(string path, string sha256)
        {
            Path = path;
            Sha256 = sha256;
        }

        public string Path { get; private set; }
        public string Sha256 { get; private set; }
    }

    /// <summary>V15-S1a: validated, immutable manifest.json.</summary>
    internal sealed class GbtPackManifest
    {
        internal GbtPackManifest(int schemaVersion, string id, string name, Version version, Version minPluginVersion,
            string defaultDiscipline, IEnumerable<string> disciplines, IEnumerable<GbtPackFile> files)
        {
            SchemaVersion = schemaVersion;
            Id = id;
            Name = name;
            Version = version;
            MinPluginVersion = minPluginVersion;
            DefaultDiscipline = defaultDiscipline;
            Disciplines = new ReadOnlyCollection<string>(new List<string>(disciplines ?? new string[0]));
            Files = new ReadOnlyCollection<GbtPackFile>(new List<GbtPackFile>(files ?? new GbtPackFile[0]));
        }

        public int SchemaVersion { get; private set; }
        public string Id { get; private set; }
        public string Name { get; private set; }
        public Version Version { get; private set; }
        public Version MinPluginVersion { get; private set; }
        public string DefaultDiscipline { get; private set; }
        public IList<string> Disciplines { get; private set; }
        public IList<GbtPackFile> Files { get; private set; }
    }

    /// <summary>V15-S1a: pack text style (raw validated values, never normalised).</summary>
    internal sealed class GbtPackTextStyleSpec
    {
        internal GbtPackTextStyleSpec(string fontMode, string ttfFontFile, string shxFontFile, string bigFontFile)
        {
            FontMode = fontMode;
            TtfFontFile = ttfFontFile;
            ShxFontFile = shxFontFile;
            BigFontFile = bigFontFile;
        }

        public string FontMode { get; private set; }
        public string TtfFontFile { get; private set; }
        public string ShxFontFile { get; private set; }
        public string BigFontFile { get; private set; }
    }

    /// <summary>
    /// V15-S1a: optional overrides of the built-in dim formula (null = built-in ratio). A pack can never
    /// switch on dim-text alignment: DIMTIH=1/DIMTOH=1 stays the default.
    /// </summary>
    internal sealed class GbtPackDimStyleSpec
    {
        internal static readonly GbtPackDimStyleSpec None = new GbtPackDimStyleSpec(null, null, null, null, null, null, null);

        internal GbtPackDimStyleSpec(double? textHeightScale, double? arrowScale, double? dimexeScale, double? dimexoScale,
            double? dimgapScale, double? tickScale, int? decimals)
        {
            TextHeightScale = textHeightScale;
            ArrowScale = arrowScale;
            DimexeScale = dimexeScale;
            DimexoScale = dimexoScale;
            DimgapScale = dimgapScale;
            TickScale = tickScale;
            Decimals = decimals;
        }

        public double? TextHeightScale { get; private set; }
        public double? ArrowScale { get; private set; }
        public double? DimexeScale { get; private set; }
        public double? DimexoScale { get; private set; }
        public double? DimgapScale { get; private set; }
        public double? TickScale { get; private set; }
        public int? Decimals { get; private set; }

        /// <summary>Always false: packs cannot enable aligned dim text.</summary>
        public bool AlignDimTextWithDimensionLine { get { return false; } }
    }

    /// <summary>V15-S1a: reference to a pack title block (paths are validated, declared manifest files).</summary>
    internal sealed class GbtPackTitleBlockRef
    {
        internal GbtPackTitleBlockRef(string id, string discipline, string framePath, string thumbnailPath, bool hasMapping)
        {
            Id = id;
            Discipline = discipline;
            FramePath = framePath;
            ThumbnailPath = thumbnailPath;
            HasMapping = hasMapping;
        }

        public string Id { get; private set; }
        public string Discipline { get; private set; }
        public string FramePath { get; private set; }
        public string ThumbnailPath { get; private set; }
        public bool HasMapping { get; private set; }
    }

    /// <summary>V15-S1a: reference to a drawing check rule.</summary>
    internal sealed class GbtPackCheckRuleRef
    {
        internal GbtPackCheckRuleRef(string id, string severity, bool enabled)
        {
            Id = id;
            Severity = severity;
            Enabled = enabled;
        }

        public string Id { get; private set; }
        public string Severity { get; private set; }
        public bool Enabled { get; private set; }
    }

    /// <summary>
    /// V15-S1a: a loaded standard pack (builtin-gb or a validated external pack). Pure data, no CAD types.
    /// Every accessor that hands out mutable catalog types returns fresh clones.
    /// </summary>
    internal sealed class GbtStandardPack
    {
        public const string BuiltinId = "builtin-gb";
        public static readonly Version CurrentPluginVersion = new Version(1, 5, 0);

        private readonly DisciplineSpec[] _disciplines;
        private readonly GbtLayerSpec[] _commonLayers;
        private readonly Dictionary<string, GbtLayerSpec[]> _groups; // discipline name (ordinal) -> add-on layers
        private readonly PaperSpec[] _papers;
        private readonly PaperSpec[] _framePapers;
        private readonly double[] _scales;

        internal GbtStandardPack(GbtPackManifest manifest, bool isBuiltin, GbtPackTextStyleSpec textStyle, GbtPackDimStyleSpec dimStyle,
            IEnumerable<DisciplineSpec> disciplines, IEnumerable<GbtLayerSpec> commonLayers,
            IDictionary<string, List<GbtLayerSpec>> groups, IEnumerable<PaperSpec> papers, IEnumerable<PaperSpec> framePapers,
            IEnumerable<double> recommendedScales, IEnumerable<GbtPackTitleBlockRef> titleBlocks, IEnumerable<GbtPackCheckRuleRef> checkRules)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            if (textStyle == null) throw new ArgumentNullException("textStyle");
            Manifest = manifest;
            IsBuiltin = isBuiltin;
            TextStyle = textStyle;
            DimStyle = dimStyle ?? GbtPackDimStyleSpec.None;

            var ds = new List<DisciplineSpec>();
            foreach (DisciplineSpec d in disciplines) ds.Add(GbtCatalog.CloneDiscipline(d));
            if (ds.Count == 0) throw new ArgumentException("A pack needs at least one discipline.", "disciplines");
            _disciplines = ds.ToArray();

            _commonLayers = CloneLayers(commonLayers).ToArray();
            _groups = new Dictionary<string, GbtLayerSpec[]>(StringComparer.Ordinal);
            if (groups != null)
                foreach (KeyValuePair<string, List<GbtLayerSpec>> kv in groups)
                    if (kv.Key != null && kv.Value != null && kv.Value.Count > 0) _groups[kv.Key] = CloneLayers(kv.Value).ToArray();

            _papers = ClonePapers(papers);
            _framePapers = ClonePapers(framePapers);
            _scales = new List<double>(recommendedScales ?? new double[0]).ToArray();
            TitleBlocks = new ReadOnlyCollection<GbtPackTitleBlockRef>(new List<GbtPackTitleBlockRef>(titleBlocks ?? new GbtPackTitleBlockRef[0]));
            CheckRules = new ReadOnlyCollection<GbtPackCheckRuleRef>(new List<GbtPackCheckRuleRef>(checkRules ?? new GbtPackCheckRuleRef[0]));
        }

        public GbtPackManifest Manifest { get; private set; }
        public bool IsBuiltin { get; private set; }
        public GbtPackTextStyleSpec TextStyle { get; private set; }
        public GbtPackDimStyleSpec DimStyle { get; private set; }
        public IList<GbtPackTitleBlockRef> TitleBlocks { get; private set; }
        public IList<GbtPackCheckRuleRef> CheckRules { get; private set; }

        public PaperSpec[] SupportedPapers { get { return ClonePapers(_papers); } }
        public PaperSpec[] SupportedFramePapers { get { return ClonePapers(_framePapers); } }
        public double[] RecommendedScales { get { return (double[])_scales.Clone(); } }

        public DisciplineSpec[] GetDisciplines()
        {
            var copy = new DisciplineSpec[_disciplines.Length];
            for (int i = 0; i < _disciplines.Length; i++) copy[i] = GbtCatalog.CloneDiscipline(_disciplines[i]);
            return copy;
        }

        /// <summary>Case-insensitive lookup; unknown names fall back to the default discipline (builtin: 机械 = first, as GbtCatalog).</summary>
        public DisciplineSpec GetDiscipline(string name)
        {
            return GbtCatalog.CloneDiscipline(Resolve(name));
        }

        public bool HasDiscipline(string name)
        {
            return Find(name) != null;
        }

        public List<GbtLayerSpec> GetCommonLayers()
        {
            return CloneLayers(_commonLayers);
        }

        /// <summary>Common layers followed by the (resolved) discipline's add-on layers.</summary>
        public List<GbtLayerSpec> GetLayers(string discipline)
        {
            List<GbtLayerSpec> list = CloneLayers(_commonLayers);
            GbtLayerSpec[] extra;
            if (_groups.TryGetValue(Resolve(discipline).Name, out extra)) list.AddRange(CloneLayers(extra));
            return list;
        }

        public string[] GetDisciplinesWithAddOns()
        {
            var names = new List<string>();
            foreach (DisciplineSpec d in _disciplines)
                if (_groups.ContainsKey(d.Name)) names.Add(d.Name);
            return names.ToArray();
        }

        /// <summary>builtin-gb: the historical formula unchanged; external packs: the same formula with the pack's overrides.</summary>
        public DimPreset GetDimPreset(DisciplineSpec discipline, PaperSpec paper, double scale)
        {
            if (discipline == null) discipline = Resolve(null);
            if (paper == null) throw new ArgumentNullException("paper");
            if (IsBuiltin) return GbtCatalog.GetBuiltinDimPreset(discipline, paper, scale);
            GbtPackDimStyleSpec s = DimStyle;
            return GbtCatalog.ComputeDimPreset(discipline, paper, scale, s.TextHeightScale, s.ArrowScale,
                s.DimexeScale ?? GbtCatalog.DefaultDimexeRatio,
                s.DimexoScale ?? GbtCatalog.DefaultDimexoRatio,
                s.DimgapScale ?? GbtCatalog.DefaultDimgapRatio,
                s.TickScale ?? GbtCatalog.DefaultTickRatio,
                s.Decimals);
        }

        /// <summary>Copies the pack font defaults into <paramref name="settings"/> (never touches dim-text alignment).</summary>
        public void ApplyTextDefaults(GbtSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            settings.FontMode = TextStyle.FontMode;
            settings.TtfFontFile = TextStyle.TtfFontFile;
            settings.ShxFontFile = TextStyle.ShxFontFile;
            settings.BigFontFile = TextStyle.BigFontFile;
        }

        /// <summary>builtin-gb: snapshot of GbtCatalog/GbtLayerCatalog (read after their static initialisation).</summary>
        public static GbtStandardPack CreateBuiltin()
        {
            DisciplineSpec[] disciplines = GbtCatalog.GetBuiltinDisciplines();
            var names = new List<string>();
            foreach (DisciplineSpec d in disciplines) names.Add(d.Name);

            List<GbtLayerSpec> common = GbtLayerCatalog.GetBuiltinCommonLayers();
            var groups = new Dictionary<string, List<GbtLayerSpec>>(StringComparer.Ordinal);
            foreach (string name in GbtLayerCatalog.GetBuiltinDisciplinesWithAddOns())
            {
                List<GbtLayerSpec> all = GbtLayerCatalog.GetBuiltinLayers(name);
                groups[name] = all.GetRange(common.Count, all.Count - common.Count);
            }

            var manifest = new GbtPackManifest(1, BuiltinId, "国标内置标准包", CurrentPluginVersion, CurrentPluginVersion,
                disciplines[0].Name, names, null);
            var text = new GbtPackTextStyleSpec(GbtValidation.FontModeTtf, GbtValidation.DefaultTtfFontFile,
                GbtValidation.DefaultShxFontFile, GbtValidation.DefaultBigFontFile);
            return new GbtStandardPack(manifest, true, text, GbtPackDimStyleSpec.None, disciplines, common, groups,
                GbtCatalog.Papers, GbtCatalog.FramePapers, GbtCatalog.RecommendedScales, null, null);
        }

        private DisciplineSpec Find(string name)
        {
            if (name == null) return null;
            foreach (DisciplineSpec d in _disciplines)
                if (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        private DisciplineSpec Resolve(string name)
        {
            return Find(name) ?? Find(Manifest.DefaultDiscipline) ?? _disciplines[0];
        }

        private static List<GbtLayerSpec> CloneLayers(IEnumerable<GbtLayerSpec> layers)
        {
            var list = new List<GbtLayerSpec>();
            if (layers != null)
                foreach (GbtLayerSpec l in layers) list.Add(l.Clone());
            return list;
        }

        private static PaperSpec[] ClonePapers(IEnumerable<PaperSpec> papers)
        {
            var list = new List<PaperSpec>();
            if (papers != null)
                foreach (PaperSpec p in papers) list.Add(GbtCatalog.ClonePaper(p));
            return list.ToArray();
        }
    }
}
