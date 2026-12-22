using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    /// <summary>Outcome of <see cref="GbtFontSelection.Resolve(GbtSettings, Func{string, bool}, Func{string, bool})"/>.</summary>
    public sealed class GbtResolvedFont
    {
        public bool Resolved { get; internal set; }
        public string RequestedMode { get; internal set; }
        /// <summary>"TTF" or "SHX"; empty when nothing was resolved.</summary>
        public string ActualMode { get; internal set; }
        public string PrimaryFont { get; internal set; }
        /// <summary>SHX big font; empty on the TTF route.</summary>
        public string BigFont { get; internal set; }
        public bool UsedFallback { get; internal set; }
        /// <summary>Chinese fallback note for the command line; empty when the requested fonts were used.</summary>
        public string Diagnostic { get; internal set; }
        /// <summary>Chinese error when <see cref="Resolved"/> is false.</summary>
        public string Error { get; internal set; }
    }

    /// <summary>
    /// V14-S4: single source of the font candidate order and fallback rules shared by CAD, UI and self-test.
    /// Availability is decided by host predicates; this class never touches the file system or CAD.
    /// </summary>
    public static class GbtFontSelection
    {
        public const string NoFontError = "未找到可用的中文字体，已取消本次操作，图纸未修改。";

        private static readonly string[] BuiltInTtf = { "simfang.ttf", "simsun.ttc", "simhei.ttf" };
        private static readonly string[] BuiltInBigFont = { "gbcbig.shx", "hztxt.shx" };

        public static IList<string> BuiltInTtfFallbacks { get { return Array.AsReadOnly(BuiltInTtf); } }
        public static IList<string> BuiltInBigFontFallbacks { get { return Array.AsReadOnly(BuiltInBigFont); } }

        /// <summary>[configured TTF, simfang.ttf, simsun.ttc, simhei.ttf], deduplicated case-insensitively.</summary>
        public static List<string> GetTtfCandidates(string ttfFontFile)
        {
            return Dedupe(ttfFontFile, BuiltInTtf);
        }

        /// <summary>[configured big font, gbcbig.shx, hztxt.shx], deduplicated case-insensitively.</summary>
        public static List<string> GetBigFontCandidates(string bigFontFile)
        {
            return Dedupe(bigFontFile, BuiltInBigFont);
        }

        public static GbtResolvedFont Resolve(GbtSettings settings, Func<string, bool> isTtfAvailable, Func<string, bool> isShxAvailable)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            return Resolve(settings.FontMode, settings.TtfFontFile, settings.ShxFontFile, settings.BigFontFile, isTtfAvailable, isShxAvailable);
        }

        /// <summary>
        /// SHX is used only when the primary SHX and a Chinese big font are both available; otherwise the TTF
        /// chain is tried. Inputs are normalized first; the caller's settings are never modified.
        /// </summary>
        public static GbtResolvedFont Resolve(string fontMode, string ttfFontFile, string shxFontFile, string bigFontFile,
            Func<string, bool> isTtfAvailable, Func<string, bool> isShxAvailable)
        {
            if (isTtfAvailable == null) throw new ArgumentNullException("isTtfAvailable");
            if (isShxAvailable == null) throw new ArgumentNullException("isShxAvailable");

            string mode = GbtValidation.NormalizeFontMode(fontMode);
            string ttf = GbtValidation.NormalizeFontFileName(ttfFontFile, GbtValidation.DefaultTtfFontFile, GbtValidation.TtfFontExtensions);
            string shx = GbtValidation.NormalizeFontFileName(shxFontFile, GbtValidation.DefaultShxFontFile, GbtValidation.ShxFontExtensions);
            string big = GbtValidation.NormalizeFontFileName(bigFontFile, GbtValidation.DefaultBigFontFile, GbtValidation.ShxFontExtensions);

            if (mode == GbtValidation.FontModeShx)
            {
                if (SafeCheck(isShxAvailable, shx))
                {
                    foreach (string candidate in GetBigFontCandidates(big))
                    {
                        if (!SafeCheck(isShxAvailable, candidate)) continue;
                        bool fallback = !string.Equals(candidate, big, StringComparison.OrdinalIgnoreCase);
                        return new GbtResolvedFont
                        {
                            Resolved = true,
                            RequestedMode = mode,
                            ActualMode = GbtValidation.FontModeShx,
                            PrimaryFont = shx,
                            BigFont = candidate,
                            UsedFallback = fallback,
                            Diagnostic = fallback ? "未找到大字体 " + big + "，已使用 " + candidate + "。" : "",
                            Error = "",
                        };
                    }
                }
                string matched = FirstAvailable(GetTtfCandidates(ttf), isTtfAvailable);
                if (matched == null) return Failed(mode);
                return new GbtResolvedFont
                {
                    Resolved = true,
                    RequestedMode = mode,
                    ActualMode = GbtValidation.FontModeTtf,
                    PrimaryFont = matched,
                    BigFont = "",
                    UsedFallback = true,
                    Diagnostic = "未找到可用的 SHX 中文字体组合，本次改用 " + matched + "（原字体设置已保留）。",
                    Error = "",
                };
            }

            string ttfMatched = FirstAvailable(GetTtfCandidates(ttf), isTtfAvailable);
            if (ttfMatched == null) return Failed(mode);
            bool ttfFallback = !string.Equals(ttfMatched, ttf, StringComparison.OrdinalIgnoreCase);
            return new GbtResolvedFont
            {
                Resolved = true,
                RequestedMode = mode,
                ActualMode = GbtValidation.FontModeTtf,
                PrimaryFont = ttfMatched,
                BigFont = "",
                UsedFallback = ttfFallback,
                Diagnostic = ttfFallback ? "未找到字体 " + ttf + "，本次改用 " + ttfMatched + "（原字体设置已保留）。" : "",
                Error = "",
            };
        }

        private static GbtResolvedFont Failed(string mode)
        {
            return new GbtResolvedFont
            {
                Resolved = false,
                RequestedMode = mode,
                ActualMode = "",
                PrimaryFont = "",
                BigFont = "",
                UsedFallback = false,
                Diagnostic = "",
                Error = NoFontError,
            };
        }

        private static string FirstAvailable(List<string> candidates, Func<string, bool> isAvailable)
        {
            foreach (string c in candidates)
                if (SafeCheck(isAvailable, c)) return c;
            return null;
        }

        // A throwing host probe means "not available" for that candidate; the chain continues.
        private static bool SafeCheck(Func<string, bool> isAvailable, string fileName)
        {
            try { return isAvailable(fileName); }
            catch (Exception) { return false; }
        }

        private static List<string> Dedupe(string first, string[] builtIns)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(first) && seen.Add(first)) list.Add(first);
            foreach (string b in builtIns)
                if (seen.Add(b)) list.Add(b);
            return list;
        }
    }
}
