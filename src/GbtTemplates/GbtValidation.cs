using System;
using System.Globalization;

namespace GbtTemplates
{
    /// <summary>Frame geometry in 1:1 paper millimetres plus the resulting model-space size.</summary>
    public sealed class GbtFrameLayout
    {
        public double PaperWidthMm { get; set; }
        public double PaperHeightMm { get; set; }
        public double InnerWidthMm { get; set; }
        public double InnerHeightMm { get; set; }
        public double ModelWidth { get; set; }
        public double ModelHeight { get; set; }
        public double Scale { get; set; }
    }

    /// <summary>Single source of truth for value ranges and frame-fit validation (GB-05/06/07).</summary>
    public static partial class GbtValidation
    {
        public const double MarginMin = 0, MarginMax = 250;
        public const double TitleTextHeightMin = 1.5, TitleTextHeightMax = 7.5;
        public const double DimSizeMin = 0.5, DimSizeMax = 50;   // DimTextHeight, DimArrowSize
        public const double DimGapMin = 0, DimGapMax = 50;       // DimExtendBeyond, DimOffsetFromOrigin, DimTextGap, DimTickSize
        public const int DimDecimalsMin = 0, DimDecimalsMax = 8;
        public const double ScaleMin = 0.001, ScaleMax = 100000;
        public const decimal ScaleMinDecimal = 0.001m, ScaleMaxDecimal = 100000m;
        public const int ScaleDecimals = 3;
        public const double MinInnerSizeMm = 20;
        private const double Eps = 1e-6;

        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>NaN/Infinity become <paramref name="fallback"/>; the result is always within [min, max].</summary>
        public static double Clamp(double value, double min, double max, double fallback)
        {
            if (!IsFinite(value)) value = IsFinite(fallback) ? fallback : min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        /// <summary>
        /// Rounds in decimal so text midpoints (e.g. 1.0005) round away from zero; binary doubles
        /// would round them down. Caller guarantees the value is finite and within the scale range.
        /// </summary>
        public static double RoundScale(double value)
        {
            return RoundScale((decimal)value);
        }

        public static double RoundScale(decimal value)
        {
            return (double)Math.Round(value, ScaleDecimals, MidpointRounding.AwayFromZero);
        }

        /// <summary>Non-finite or non-positive scale becomes 1; otherwise clamped and rounded to 3 decimals.</summary>
        public static double NormalizeScale(double value)
        {
            if (!IsFinite(value) || value <= 0) return 1;
            return RoundScale(Clamp(value, ScaleMin, ScaleMax, 1));
        }

        /// <summary>
        /// Validates the frame in 1:1 paper mm (independent of scale). Without a title block the inner
        /// frame must be at least 20×20 mm; with a title block at least 180×56 mm.
        /// </summary>
        public static bool TryValidateFrameLayout(GbtSettings settings, out GbtFrameLayout layout, out string error)
        {
            layout = null;
            error = null;
            if (settings == null)
            {
                error = "图框设置为空。";
                return false;
            }

            double scale = settings.Scale;
            if (!(scale >= ScaleMin && scale <= ScaleMax))
            {
                error = "比例无效：分母必须在 1:0.001 到 1:100000 之间。";
                return false;
            }

            double left = settings.MarginLeft, right = settings.MarginRight;
            double top = settings.MarginTop, bottom = settings.MarginBottom;
            if (!InRange(left) || !InRange(right) || !InRange(top) || !InRange(bottom))
            {
                error = "图框边距无效：每个边距必须在 0 到 250 mm 之间。";
                return false;
            }

            PaperSpec p = GbtCatalog.GetPaper(settings.Paper);
            double paperW = settings.Landscape ? p.Width : p.Height;
            double paperH = settings.Landscape ? p.Height : p.Width;
            double innerW = paperW - left - right;
            double innerH = paperH - top - bottom;

            layout = new GbtFrameLayout
            {
                PaperWidthMm = paperW,
                PaperHeightMm = paperH,
                InnerWidthMm = innerW,
                InnerHeightMm = innerH,
                ModelWidth = paperW * scale,
                ModelHeight = paperH * scale,
                Scale = scale,
            };

            if (settings.ShowTitleBlock)
            {
                if (innerW < GbtCatalog.TitleBlockWidth - Eps || innerH < GbtCatalog.TitleBlockHeight - Eps)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "当前内框 {0:0.###}×{1:0.###} mm（打印尺寸）小于标题栏 180×56 mm，无法放置标题栏。请减小边距、改用更大图幅，或关闭标题栏。",
                        innerW, innerH);
                    return false;
                }
            }
            else if (innerW < MinInnerSizeMm - Eps || innerH < MinInnerSizeMm - Eps)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "图框边距过大：内框 {0:0.###}×{1:0.###} mm（打印尺寸）小于 20×20 mm。请减小边距。",
                    innerW, innerH);
                return false;
            }
            return true;
        }

        /// <summary>DIMZIN bit 8 suppresses trailing zeros in decimal dimensions (GB-12).</summary>
        public const int DimZinSuppressTrailingZeros = 8;
        public const int DimZinKeepTrailingZeros = 0;

        public static int ResolveDimZin(bool suppressTrailingZeros)
        {
            return suppressTrailingZeros ? DimZinSuppressTrailingZeros : DimZinKeepTrailingZeros;
        }

        /// <summary>
        /// V14-S4: DIMTIH and DIMTOH share one value. Default false → true (1/1, historical horizontal text);
        /// explicit true → false (0/0, text aligned with the dimension line).
        /// </summary>
        public static bool ResolveDimTextHorizontal(bool alignDimTextWithDimensionLine)
        {
            return !alignDimTextWithDimensionLine;
        }

        // ---------------- V14-S4: font settings (pure data, no file system / CAD access) ----------------

        public const string FontModeTtf = "TTF";
        public const string FontModeShx = "SHX";
        public const string DefaultTtfFontFile = "simfang.ttf";
        public const string DefaultShxFontFile = "simplex.shx";
        public const string DefaultBigFontFile = "gbcbig.shx";

        internal static readonly string[] TtfFontExtensions = { ".ttf", ".ttc" };
        internal static readonly string[] ShxFontExtensions = { ".shx" };

        /// <summary>Trimmed, case-insensitive; only "SHX" selects SHX, anything else (null/empty/unknown) is TTF.</summary>
        public static string NormalizeFontMode(string mode)
        {
            string m = (mode ?? "").Trim().ToUpperInvariant();
            return m == FontModeShx ? FontModeShx : FontModeTtf;
        }

        /// <summary>
        /// Returns the trimmed bare file name, or <paramref name="defaultValue"/> when it is empty, contains a
        /// directory component ('/', '\\', ':' or ".."), invalid file-name characters, has no stem, or its
        /// extension is not one of <paramref name="allowedExtensions"/> (case-insensitive).
        /// </summary>
        public static string NormalizeFontFileName(string fileName, string defaultValue, params string[] allowedExtensions)
        {
            string name = (fileName ?? "").Trim();
            if (name.Length == 0) return defaultValue;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || name.Contains("..")) return defaultValue;
            foreach (char c in name)
                if (c < 0x20) return defaultValue;
            if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return defaultValue;

            int dot = name.LastIndexOf('.');
            if (dot <= 0) return defaultValue;
            string ext = name.Substring(dot);
            if (allowedExtensions != null && allowedExtensions.Length > 0)
            {
                bool allowed = false;
                foreach (string a in allowedExtensions)
                    if (string.Equals(a, ext, StringComparison.OrdinalIgnoreCase)) { allowed = true; break; }
                if (!allowed) return defaultValue;
            }
            return name;
        }

        /// <summary>Message for GBTBUILD (GB-11): existing GBT-* styles are never overwritten.</summary>
        public static string FormatBuildAllMessage(int created, int skippedExisting)
        {
            if (skippedExisting <= 0)
                return "已新建全部 " + created + " 套行业×图幅标注样式（当前样式未改变）。";
            return "已新建 " + created + " 套缺失标注样式，保留 " + skippedExisting + " 套已有样式（未覆盖自定义，当前样式未改变）。";
        }

        /// <summary>
        /// Message for GBTRESTYLE / GBTRESTYLEALL (GB-09). When <paramref name="changed"/> is 0 nothing was written;
        /// locked-only selections are distinguished from selections/drawings without dimensions.
        /// </summary>
        public static string FormatRestyleMessage(bool wholeDrawing, int changed, int skippedLocked, string styleName)
        {
            if (changed <= 0)
            {
                if (skippedLocked > 0)
                    return wholeDrawing ? "当前图纸中的标注均位于锁定图层，未修改图纸。" : "所选标注均位于锁定图层，未修改图纸。";
                return wholeDrawing ? "当前图纸中没有标注，未修改图纸。" : "所选对象中没有可修改的标注，未修改图纸。";
            }
            string msg = (wholeDrawing ? "已把当前图纸中 " : "已把 ") + changed + " 个标注改为 " + styleName + " 样式（未覆盖已有样式定义，当前样式未改变）。";
            if (skippedLocked > 0) msg += "已跳过锁定图层上的 " + skippedLocked + " 个标注。";
            return msg;
        }

        private static bool InRange(double margin)
        {
            return margin >= MarginMin && margin <= MarginMax;
        }
    }
}
