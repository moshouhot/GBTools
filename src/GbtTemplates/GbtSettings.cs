using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GbtTemplates
{
    public sealed class GbtSettings
    {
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
            if (!(Scale > 0) || double.IsNaN(Scale) || double.IsInfinity(Scale)) Scale = 1;
            if (!(SymbolScale > 0) || SymbolScale > 1000) SymbolScale = Scale;

            if (MarginLeft < 0) MarginLeft = p.DefaultLeft;
            if (MarginRight < 0 || MarginRight > 250) MarginRight = p.DefaultRight;
            if (MarginTop < 0 || MarginTop > 250) MarginTop = p.DefaultTop;
            if (MarginBottom < 0 || MarginBottom > 250) MarginBottom = p.DefaultBottom;

            Fields = Fields ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> defaults = GbtCatalog.CreateDefaultFields(d, p, Scale);
            foreach (string label in d.Fields)
            {
                string existing;
                if (!Fields.TryGetValue(label, out existing) || existing == null)
                    Fields[label] = defaults[label];
            }

            DimPreset preset = GbtCatalog.GetDimPreset(d, p, Scale);
            if (!(DimTextHeight > 0)) DimTextHeight = preset.TextHeight;
            if (!(DimArrowSize > 0)) DimArrowSize = preset.ArrowSize;
            if (DimExtendBeyond < 0) DimExtendBeyond = preset.ExtendBeyond;
            if (DimOffsetFromOrigin < 0) DimOffsetFromOrigin = preset.OffsetFromOrigin;
            if (DimTextGap < 0) DimTextGap = preset.TextGap;
            if (DimDecimals < 0 || DimDecimals > 8) DimDecimals = preset.Decimals;
            if (DimTickSize < 0 || DimTickSize > 100) DimTickSize = 0;
            if (!(TitleTextHeight > 0) || TitleTextHeight > 8) TitleTextHeight = preset.TextHeight;
            if (TitleBlockLayout != "GB四区" && TitleBlockLayout != "工程通用")
                TitleBlockLayout = "工程通用";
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
        private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

        private static JsonSerializerOptions CreateOptions()
        {
            return new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                PropertyNameCaseInsensitive = true,
            };
        }

        private static string LastPath { get { return Path.Combine(GbtLog.DataDir, "settings.json"); } }
        private static string ProfilesPath { get { return Path.Combine(GbtLog.DataDir, "profiles.json"); } }

        public static GbtSettings LoadLast()
        {
            try
            {
                if (File.Exists(LastPath))
                {
                    string json = File.ReadAllText(LastPath);
                    GbtSettings s = JsonSerializer.Deserialize<GbtSettings>(json, JsonOptions);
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
                File.WriteAllText(LastPath, JsonSerializer.Serialize(settings, JsonOptions));
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }

        public static Dictionary<string, GbtSettings> LoadProfiles()
        {
            try
            {
                if (File.Exists(ProfilesPath))
                {
                    Dictionary<string, GbtSettings> p = JsonSerializer.Deserialize<Dictionary<string, GbtSettings>>(File.ReadAllText(ProfilesPath), JsonOptions);
                    if (p != null)
                    {
                        foreach (GbtSettings s in p.Values) if (s != null) s.Normalize();
                        return p;
                    }
                }
            }
            catch (Exception ex) { GbtLog.Error(ex); }
            return new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
        }

        public static void SaveProfiles(Dictionary<string, GbtSettings> profiles)
        {
            try
            {
                File.WriteAllText(ProfilesPath, JsonSerializer.Serialize(profiles, JsonOptions));
            }
            catch (Exception ex) { GbtLog.Error(ex); }
        }
    }
}
