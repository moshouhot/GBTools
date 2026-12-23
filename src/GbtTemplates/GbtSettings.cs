using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace GbtTemplates
{
    public sealed class GbtSettings
    {
        /// <summary>2 = per-discipline field model (S2). Files without it are legacy v1.x and get sanitized on load.</summary>
        public const int CurrentSettingsVersion = 2;

        public int SettingsVersion { get; set; } = CurrentSettingsVersion;
        public string Discipline { get; set; } = "机械";
        public string Paper { get; set; } = "A4";
        public bool Landscape { get; set; } = true;
        public double Scale { get; set; } = 1;

        public bool ShowOuterBorder { get; set; } = true;
        public bool ShowTitleBlock { get; set; } = true;
        public bool BindingMargin { get; set; } = true;
        public double MarginLeft { get; set; } = 25;
        public double MarginRight { get; set; } = 5;
        public double MarginTop { get; set; } = 5;
        public double MarginBottom { get; set; } = 5;

        public Dictionary<string, string> Fields { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Per-discipline snapshot of title block fields (discipline name → label → value).</summary>
        public Dictionary<string, Dictionary<string, string>> DisciplineFields { get; set; } =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        public bool ApplyDimStyle { get; set; } = true;
        public bool SetDimStyleCurrent { get; set; } = true;
        public double DimTextHeight { get; set; } = 2.5;
        public double DimArrowSize { get; set; } = 2.5;
        public double DimExtendBeyond { get; set; } = 1.5;
        public double DimOffsetFromOrigin { get; set; } = 1.3;
        public double DimTextGap { get; set; } = 0.9;
        public int DimDecimals { get; set; } = 2;
        /// <summary>GB-12: true = DIMZIN 8 (25.00 shows as 25); false = DIMZIN 0 (keeps 25.00). Omitted in old JSON = true.</summary>
        public bool DimSuppressTrailingZeros { get; set; } = true;
        public double DimTickSize { get; set; } = 0;

        /// <summary>
        /// V14-S4: true = DIMTIH/DIMTOH 0 (text aligned with the dimension line); false (default, also for
        /// old JSON without the field) keeps the historical horizontal text DIMTIH/DIMTOH 1.
        /// </summary>
        public bool AlignDimTextWithDimensionLine { get; set; }

        /// <summary>V14-S4: "TTF" (default) or "SHX". Font fields store file names only, never machine paths.</summary>
        public string FontMode { get; set; } = GbtValidation.FontModeTtf;
        public string TtfFontFile { get; set; } = GbtValidation.DefaultTtfFontFile;
        public string ShxFontFile { get; set; } = GbtValidation.DefaultShxFontFile;
        public string BigFontFile { get; set; } = GbtValidation.DefaultBigFontFile;

        public double TitleTextHeight { get; set; } = 2.5;
        public string TitleBlockLayout { get; set; } = "工程通用";

        public string LastSymbol { get; set; } = "index";
        public double SymbolScale { get; set; } = 1.0;

        /// <summary>
        /// Defaults of the active standard pack. builtin-gb: the historical defaults (机械, A4, 1:1, TTF simfang.ttf,
        /// DIMTIH/DIMTOH 1). External packs: the pack's default discipline, A4 (or its first paper), 1:1 (or its
        /// first scale), the pack's text style and dim preset; dim text stays horizontal.
        /// </summary>
        public static GbtSettings CreateDefault()
        {
            return CreateDefault(GbtPackRuntime.EffectivePack);
        }

        /// <summary>V15-S1c: defaults for <paramref name="pack"/> (evaluated with that pack as the effective pack).</summary>
        internal static GbtSettings CreateDefault(GbtStandardPack pack)
        {
            if (pack == null || pack.IsBuiltin)
            {
                using (ScopeFor(pack))
                {
                    var b = new GbtSettings();
                    b.Normalize();
                    return b;
                }
            }
            using (ScopeFor(pack))
            {
                var s = new GbtSettings();
                DisciplineSpec d = GbtCatalog.GetDiscipline(pack.Manifest.DefaultDiscipline);
                PaperSpec p = PickPaper(null);
                double scale = PickScale(null);
                s.Discipline = d.Name;
                s.Paper = p.Name;
                s.Scale = scale;
                s.SymbolScale = scale;
                GbtTitleBlockModel.ApplyPaperMargins(s, p);
                s.Fields = GbtTitleBlockModel.CreateDefaultFields(d, p, scale);
                pack.ApplyTextDefaults(s);
                GbtTitleBlockModel.ApplyDimPreset(s, GbtCatalog.GetDimPreset(d, p, scale));
                s.AlignDimTextWithDimensionLine = false;
                s.Normalize();
                return s;
            }
        }

        /// <summary>
        /// V15-S1c: the dialog's working copy of <paramref name="persisted"/> under <paramref name="pack"/>.
        /// <paramref name="persisted"/> is never mutated (and never saved here). When the pack lacks the persisted
        /// discipline, the copy switches to the pack's default discipline with fresh, empty title block fields
        /// (old fields are never mapped onto the new discipline) and the pack's dim preset; the user's other valid
        /// preferences (paper, orientation, scale, margins, layout, symbol, fonts, flags) are kept.
        /// </summary>
        internal static GbtSettings CreateWorkingSettings(GbtSettings persisted, GbtStandardPack pack, out string notice)
        {
            notice = null;
            if (pack == null) pack = GbtPackRuntime.EffectivePack;
            if (persisted == null) return CreateDefault(pack);
            using (ScopeFor(pack))
            {
                // A blank discipline is not "another pack's" discipline: historical normalization (pack default).
                if (string.IsNullOrWhiteSpace(persisted.Discipline) || pack.HasDiscipline(persisted.Discipline))
                {
                    GbtSettings same = persisted.Clone();
                    same.Normalize();
                    return same;
                }

                GbtSettings w = CreateDefault(pack);
                DisciplineSpec d = GbtCatalog.GetDiscipline(w.Discipline);
                PaperSpec p = PickPaper(persisted.Paper);
                double scale = PickScale(persisted.Scale);

                w.Paper = p.Name;
                w.Scale = scale;
                w.Landscape = persisted.Landscape;
                w.ShowOuterBorder = persisted.ShowOuterBorder;
                w.ShowTitleBlock = persisted.ShowTitleBlock;
                w.BindingMargin = persisted.BindingMargin;
                GbtTitleBlockModel.ApplyPaperMargins(w, p);
                PaperSpec persistedPaper;
                if (GbtCatalog.TryGetFramePaper(persisted.Paper, out persistedPaper) && ReferenceEquals(persistedPaper, p))
                {
                    w.MarginLeft = persisted.MarginLeft;
                    w.MarginRight = persisted.MarginRight;
                    w.MarginTop = persisted.MarginTop;
                    w.MarginBottom = persisted.MarginBottom;
                }
                w.TitleBlockLayout = GbtTitleBlockModel.NormalizeLayout(persisted.TitleBlockLayout);
                w.LastSymbol = persisted.LastSymbol;
                w.SymbolScale = persisted.SymbolScale;
                w.SetDimStyleCurrent = persisted.SetDimStyleCurrent;
                w.FontMode = persisted.FontMode;
                w.TtfFontFile = persisted.TtfFontFile;
                w.ShxFontFile = persisted.ShxFontFile;
                w.BigFontFile = persisted.BigFontFile;

                // Fresh fields for the pack discipline; the old discipline's entries are only parked in
                // DisciplineFields (keyed by their own discipline), never copied across.
                w.DisciplineFields = GbtTitleBlockModel.CloneDisciplineFields(persisted.DisciplineFields);
                if (persisted.Fields != null && !w.DisciplineFields.ContainsKey(persisted.Discipline))
                    w.DisciplineFields[persisted.Discipline] = new Dictionary<string, string>(persisted.Fields, StringComparer.Ordinal);
                w.Fields = GbtTitleBlockModel.CreateDefaultFields(d, p, scale);
                GbtTitleBlockModel.ApplyDimPreset(w, GbtCatalog.GetDimPreset(d, p, scale));
                w.AlignDimTextWithDimensionLine = false;
                w.Normalize();

                notice = "当前标准包“" + pack.Manifest.Name + "”不包含专业“" + persisted.Discipline + "”，本次已临时使用“" +
                        w.Discipline + "”（标题栏内容为新建空白，已保存的设置未作修改）。";
                return w;
            }
        }

        private static DisciplineSpec FindBuiltinDiscipline(string name)
        {
            foreach (DisciplineSpec b in GbtCatalog.Disciplines)
                if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        private static IDisposable ScopeFor(GbtStandardPack pack)
        {
            return pack == null || ReferenceEquals(pack, GbtPackRuntime.EffectivePack) ? null : GbtPackRuntime.UsePackScope(pack);
        }

        /// <summary>Active-pack paper: the preferred name if the pack supports it, else A4, else the pack's first paper.</summary>
        private static PaperSpec PickPaper(string preferred)
        {
            PaperSpec pref;
            if (GbtCatalog.TryGetFramePaper(preferred, out pref) && Array.IndexOf(GbtCatalog.GetActiveFramePapers(), pref) >= 0)
                return pref;
            PaperSpec[] papers = GbtCatalog.GetActivePapers();
            foreach (PaperSpec p in papers)
                if (string.Equals(p.Name, "A4", StringComparison.OrdinalIgnoreCase)) return p;
            return papers.Length > 0 ? papers[0] : GbtCatalog.Papers[0];
        }

        /// <summary>Active-pack scale: a valid preferred value is kept, else 1:1 if recommended, else the first recommended scale.</summary>
        private static double PickScale(double? preferred)
        {
            if (preferred.HasValue && preferred.Value > 0 && GbtValidation.IsFinite(preferred.Value))
                return GbtValidation.NormalizeScale(preferred.Value);
            double[] scales = GbtCatalog.GetActiveRecommendedScales();
            foreach (double v in scales) if (v == 1.0) return 1.0;
            return scales.Length > 0 ? GbtValidation.NormalizeScale(scales[0]) : 1.0;
        }

        public GbtSettings Clone()
        {
            return new GbtSettings
            {
                SettingsVersion = SettingsVersion,
                Discipline = Discipline,
                Paper = Paper,
                Landscape = Landscape,
                Scale = Scale,
                ShowOuterBorder = ShowOuterBorder,
                ShowTitleBlock = ShowTitleBlock,
                BindingMargin = BindingMargin,
                MarginLeft = MarginLeft,
                MarginRight = MarginRight,
                MarginTop = MarginTop,
                MarginBottom = MarginBottom,
                Fields = new Dictionary<string, string>(Fields ?? new Dictionary<string, string>(), StringComparer.Ordinal),
                DisciplineFields = GbtTitleBlockModel.CloneDisciplineFields(DisciplineFields),
                ApplyDimStyle = ApplyDimStyle,
                SetDimStyleCurrent = SetDimStyleCurrent,
                DimTextHeight = DimTextHeight,
                DimArrowSize = DimArrowSize,
                DimExtendBeyond = DimExtendBeyond,
                DimOffsetFromOrigin = DimOffsetFromOrigin,
                DimTextGap = DimTextGap,
                DimDecimals = DimDecimals,
                DimSuppressTrailingZeros = DimSuppressTrailingZeros,
                DimTickSize = DimTickSize,
                AlignDimTextWithDimensionLine = AlignDimTextWithDimensionLine,
                FontMode = FontMode,
                TtfFontFile = TtfFontFile,
                ShxFontFile = ShxFontFile,
                BigFontFile = BigFontFile,
                TitleTextHeight = TitleTextHeight,
                TitleBlockLayout = TitleBlockLayout,
                LastSymbol = LastSymbol,
                SymbolScale = SymbolScale,
            };
        }

        /// <summary>
        /// Pure data normalization. builtin-gb: historical behaviour (unknown discipline → 机械). External pack:
        /// a discipline the pack lacks is NOT rewritten to the pack default (profiles of other packs survive load/
        /// save round trips); builtin-gb names keep their builtin field set, unknown names only get sanitized. No
        /// pack defaults (fonts, dim preset, fields of another discipline) are ever injected here.
        /// </summary>
        public void Normalize()
        {
            NormalizeCore(false);
        }

        /// <summary>
        /// Normalization for persisted data (profiles.json, state slots). Unlike <see cref="Normalize"/>, a
        /// non-blank discipline that neither the active pack nor builtin-gb knows is kept verbatim with its
        /// Fields/DisciplineFields (containers tidied, numbers/fonts clamped) whichever pack is active, so a
        /// profile written under one pack survives a save under another. Blank → default; known names as usual.
        /// </summary>
        internal void NormalizeForPersistence()
        {
            NormalizeCore(true);
        }

        private void NormalizeCore(bool preserveForeignDiscipline)
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            DisciplineSpec d;
            DisciplineSpec fieldSpec;
            bool foreign = !string.IsNullOrWhiteSpace(Discipline) && !pack.HasDiscipline(Discipline);
            if (!foreign || (pack.IsBuiltin && !(preserveForeignDiscipline && FindBuiltinDiscipline(Discipline) == null)))
            {
                d = GbtCatalog.GetDiscipline(Discipline);
                Discipline = d.Name;
                fieldSpec = d;
            }
            else
            {
                fieldSpec = FindBuiltinDiscipline(Discipline);
                if (fieldSpec != null) Discipline = fieldSpec.Name;
                d = fieldSpec ?? GbtCatalog.GetDiscipline(null); // clamp fallback values only
            }
            PaperSpec p = GbtCatalog.GetPaper(Paper);
            Paper = p.Name;
            Scale = GbtValidation.NormalizeScale(Scale);
            if (!(SymbolScale > 0) || SymbolScale > 1000) SymbolScale = Scale;

            const double mMin = GbtValidation.MarginMin, mMax = GbtValidation.MarginMax;
            MarginLeft = GbtValidation.Clamp(MarginLeft, mMin, mMax, p.DefaultLeft);
            MarginRight = GbtValidation.Clamp(MarginRight, mMin, mMax, p.DefaultRight);
            MarginTop = GbtValidation.Clamp(MarginTop, mMin, mMax, p.DefaultTop);
            MarginBottom = GbtValidation.Clamp(MarginBottom, mMin, mMax, p.DefaultBottom);

            // Fills missing valid labels (incl. GB四区 extras) without overwriting; sanitizes DisciplineFields.
            GbtTitleBlockModel.EnsureFields(this, fieldSpec);

            DimPreset preset = GbtCatalog.GetDimPreset(d, p, Scale);
            const double sMin = GbtValidation.DimSizeMin, sMax = GbtValidation.DimSizeMax;
            const double gMin = GbtValidation.DimGapMin, gMax = GbtValidation.DimGapMax;
            DimTextHeight = GbtValidation.Clamp(DimTextHeight, sMin, sMax, preset.TextHeight);
            DimArrowSize = GbtValidation.Clamp(DimArrowSize, sMin, sMax, preset.ArrowSize);
            DimExtendBeyond = GbtValidation.Clamp(DimExtendBeyond, gMin, gMax, preset.ExtendBeyond);
            DimOffsetFromOrigin = GbtValidation.Clamp(DimOffsetFromOrigin, gMin, gMax, preset.OffsetFromOrigin);
            DimTextGap = GbtValidation.Clamp(DimTextGap, gMin, gMax, preset.TextGap);
            DimTickSize = GbtValidation.Clamp(DimTickSize, gMin, gMax, 0);
            DimDecimals = GbtValidation.Clamp(DimDecimals, GbtValidation.DimDecimalsMin, GbtValidation.DimDecimalsMax);
            TitleTextHeight = GbtValidation.Clamp(TitleTextHeight, GbtValidation.TitleTextHeightMin,
                GbtValidation.TitleTextHeightMax, preset.TextHeight);
            TitleBlockLayout = GbtTitleBlockModel.NormalizeLayout(TitleBlockLayout);

            // Pure data normalization: no file system / CAD lookups, a font missing on this machine never
            // rewrites the user's choice. AlignDimTextWithDimensionLine is kept as is.
            FontMode = GbtValidation.NormalizeFontMode(FontMode);
            TtfFontFile = GbtValidation.NormalizeFontFileName(TtfFontFile, GbtValidation.DefaultTtfFontFile, GbtValidation.TtfFontExtensions);
            ShxFontFile = GbtValidation.NormalizeFontFileName(ShxFontFile, GbtValidation.DefaultShxFontFile, GbtValidation.ShxFontExtensions);
            BigFontFile = GbtValidation.NormalizeFontFileName(BigFontFile, GbtValidation.DefaultBigFontFile, GbtValidation.ShxFontExtensions);
        }
    }

    internal static class GbtLog
    {
        private static readonly object Sync = new object();

        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GBTools");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message) { Write("ERROR", message); }

        public static void Error(Exception ex)
        {
            if (ex != null) Write("ERROR", ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    File.AppendAllText(Path.Combine(DataDir, "GBTools.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                        " [" + level + "] " + message + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
