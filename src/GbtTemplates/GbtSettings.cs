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
        public double DimTickSize { get; set; } = 0;
        public double TitleTextHeight { get; set; } = 2.5;
        public string TitleBlockLayout { get; set; } = "工程通用";

        public string LastSymbol { get; set; } = "index";
        public double SymbolScale { get; set; } = 1.0;

        public static GbtSettings CreateDefault()
        {
            var s = new GbtSettings();
            s.Normalize();
            return s;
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
                DimTickSize = DimTickSize,
                TitleTextHeight = TitleTextHeight,
                TitleBlockLayout = TitleBlockLayout,
                LastSymbol = LastSymbol,
                SymbolScale = SymbolScale,
            };
        }

        public void Normalize()
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(Discipline);
            PaperSpec p = GbtCatalog.GetPaper(Paper);
            Discipline = d.Name;
            Paper = p.Name;
            Scale = GbtValidation.NormalizeScale(Scale);
            if (!(SymbolScale > 0) || SymbolScale > 1000) SymbolScale = Scale;

            const double mMin = GbtValidation.MarginMin, mMax = GbtValidation.MarginMax;
            MarginLeft = GbtValidation.Clamp(MarginLeft, mMin, mMax, p.DefaultLeft);
            MarginRight = GbtValidation.Clamp(MarginRight, mMin, mMax, p.DefaultRight);
            MarginTop = GbtValidation.Clamp(MarginTop, mMin, mMax, p.DefaultTop);
            MarginBottom = GbtValidation.Clamp(MarginBottom, mMin, mMax, p.DefaultBottom);

            // Fills missing valid labels (incl. GB四区 extras) without overwriting; sanitizes DisciplineFields.
            GbtTitleBlockModel.EnsureFields(this);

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

    public static class GbtStateStore
    {
        private static string LastPath { get { return Path.Combine(GbtLog.DataDir, "settings.json"); } }
        private static string ProfilesPath { get { return Path.Combine(GbtLog.DataDir, "profiles.json"); } }

        public static GbtSettings LoadLast()
        {
            try
            {
                if (File.Exists(LastPath))
                {
                    string json = File.ReadAllText(LastPath);
                    GbtSettings s = GbtJson.DeserializeSettings(json);
                    if (s != null) { s.Normalize(); return s; }
                }
            }
            catch (Exception ex) { GbtLog.Error(ex); }
            return GbtSettings.CreateDefault();
        }

        public static void SaveLast(GbtSettings settings)
        {
            try
            {
                settings.Normalize();
                File.WriteAllText(LastPath, GbtJson.SerializeSettings(settings));
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        public static Dictionary<string, GbtSettings> LoadProfiles()
        {
            try
            {
                if (File.Exists(ProfilesPath))
                {
                    // GbtJson drops null entries, so callers can Clone() any value safely.
                    Dictionary<string, GbtSettings> p = GbtJson.DeserializeProfiles(File.ReadAllText(ProfilesPath));
                    foreach (GbtSettings s in p.Values) s.Normalize();
                    return p;
                }
            }
            catch (Exception ex) { GbtLog.Error(ex); }
            return new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
        }

        public static void SaveProfiles(Dictionary<string, GbtSettings> profiles)
        {
            try
            {
                File.WriteAllText(ProfilesPath, GbtJson.SerializeProfiles(profiles));
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }
    }
}
