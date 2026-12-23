using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S4f: CAD-free rules for GBTRESTYLE / GBTRESTYLEALL, resolved from a standard pack and a copy of
    /// explicitly applied dimension settings. Building a plan never touches a drawing or the persisted state.
    /// </summary>
    internal sealed class GbtRestylePlan
    {
        public const string DimLayerName = "GBT-标注";
        private const int MaxSymbolNameLength = 255;
        private const string InvalidSymbolChars = "<>/\\\":;?*|,=`";

        private GbtRestylePlan() { }

        public string PackId { get; private set; }
        public string PackName { get; private set; }
        public bool IsBuiltInPack { get; private set; }
        public string Discipline { get; private set; }
        public string BasePaper { get; private set; }
        public double Scale { get; private set; }
        public string BaseStyleName { get; private set; }
        public GbtSettings Settings { get; private set; }
        /// <summary>External packs only: a same-named style is reused only when its definition matches.</summary>
        public bool RequireRuleMatch { get; private set; }
        /// <summary>Null = dimensions keep their layers.</summary>
        public GbtLayerSpec TargetLayer { get; private set; }
        public IReadOnlyList<string> Notices { get; private set; }

        public static bool TryBuild(GbtStandardPack pack, GbtSettings rawSourceSettings, string explicitTargetLayerName,
            out GbtRestylePlan plan, out string error)
        {
            plan = null;
            if (pack == null) { error = "未加载标准包，无法洗图，未修改图纸。"; return false; }
            if (rawSourceSettings == null) { error = "缺少标注设置，无法洗图，未修改图纸。"; return false; }
            // Checked before Normalize(), which would silently replace an unsupported discipline.
            if (!pack.HasDiscipline(rawSourceSettings.Discipline))
            {
                error = "当前标准包“" + pack.Manifest.Name + "”不支持专业“" + rawSourceSettings.Discipline +
                        "”，已取消洗图，未修改图纸。请选择受支持的专业并重新套用标注样式。";
                return false;
            }

            using (ReferenceEquals(pack, GbtPackRuntime.EffectivePack) ? null : GbtPackRuntime.UsePackScope(pack))
            {
                GbtSettings working = rawSourceSettings.Clone();
                DisciplineSpec discipline = pack.GetDiscipline(working.Discipline);
                working.Discipline = discipline.Name;
                PaperSpec basePaper = GbtCatalog.GetBasePaper(GbtCatalog.GetPaper(working.Paper));
                working.Scale = GbtValidation.NormalizeScale(working.Scale);
                if (!pack.IsBuiltin)
                {
                    bool align = working.AlignDimTextWithDimensionLine;
                    bool suppressZeros = working.DimSuppressTrailingZeros;
                    pack.ApplyTextDefaults(working);
                    // Base paper: extended papers share one style name, so they must share one definition.
                    GbtTitleBlockModel.ApplyDimPreset(working, pack.GetDimPreset(discipline, basePaper, working.Scale));
                    working.AlignDimTextWithDimensionLine = align;
                    working.DimSuppressTrailingZeros = suppressZeros;
                }
                working.SetDimStyleCurrent = false;
                working.Normalize();

                bool explicitLayer = !string.IsNullOrWhiteSpace(explicitTargetLayerName);
                string wanted = explicitLayer ? explicitTargetLayerName.Trim() : DimLayerName;
                GbtLayerSpec target = pack.GetLayers(discipline.Name)
                    .Find(delegate(GbtLayerSpec l) { return string.Equals(l.Name, wanted, StringComparison.OrdinalIgnoreCase); });
                var notices = new List<string>();
                if (target == null)
                {
                    if (explicitLayer)
                    {
                        error = "当前专业的图层目录中没有图层“" + wanted + "”，已取消洗图，未修改图纸。";
                        return false;
                    }
                    notices.Add("标准包未定义“" + DimLayerName + "”图层，标注保留原图层。");
                }

                plan = new GbtRestylePlan
                {
                    PackId = pack.Manifest.Id,
                    PackName = pack.Manifest.Name,
                    IsBuiltInPack = pack.IsBuiltin,
                    Discipline = discipline.Name,
                    BasePaper = basePaper.Name,
                    Scale = working.Scale,
                    BaseStyleName = "GBT-" + discipline.Name + "-" + basePaper.Name,
                    Settings = working,
                    RequireRuleMatch = !pack.IsBuiltin,
                    TargetLayer = target,
                    Notices = notices.AsReadOnly(),
                };
            }
            error = null;
            return true;
        }

        /// <summary>Deterministic fallback name: attempt 1 → base-packId, attempt n ≥ 2 → base-packId-n.</summary>
        public static string BuildBackoffStyleName(string baseStyleName, string packId, int attempt)
        {
            if (attempt < 1) throw new ArgumentOutOfRangeException("attempt");
            string suffix = "-" + SanitizeToken(packId, 64) +
                (attempt > 1 ? "-" + attempt.ToString(CultureInfo.InvariantCulture) : "");
            return SanitizeToken(baseStyleName, MaxSymbolNameLength - suffix.Length) + suffix;
        }

        public static string BuildBackoffNotice(string conflictingStyleName, string appliedStyleName)
        {
            return "已有样式“" + conflictingStyleName + "”与当前标准包规则不一致，已保留原样式，改用“" +
                   appliedStyleName + "”。";
        }

        private static string SanitizeToken(string value, int maxLength)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").Trim())
                sb.Append(char.IsControl(c) || InvalidSymbolChars.IndexOf(c) >= 0 ? '_' : c);
            if (sb.Length > maxLength) sb.Length = maxLength;
            return sb.Length == 0 ? "pack" : sb.ToString();
        }
    }

    /// <summary>Outcome of one restyle run; counts describe committed changes only.</summary>
    internal sealed class GbtRestyleResult
    {
        private readonly List<string> _notices;

        public GbtRestyleResult(GbtRestylePlan plan)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            PackId = plan.PackId;
            PackName = plan.PackName;
            Discipline = plan.Discipline;
            TargetLayerName = plan.TargetLayer == null ? null : plan.TargetLayer.Name;
            _notices = new List<string>(plan.Notices);
        }

        public string PackId { get; private set; }
        public string PackName { get; private set; }
        public string Discipline { get; private set; }
        public string StyleName { get; set; }
        public int ChangedCount { get; set; }
        public int LayerMigratedCount { get; set; }
        public int SkippedLockedCount { get; set; }
        public bool SkippedTargetLayerUnavailable { get; private set; }
        public string TargetLayerName { get; private set; }
        public bool StyleConflictBackedOff { get; set; }
        public IReadOnlyList<string> Notices { get { return _notices; } }

        public void AddNotice(string notice)
        {
            if (!string.IsNullOrEmpty(notice)) _notices.Add(notice);
        }

        public void MarkTargetLayerUnavailable()
        {
            SkippedTargetLayerUnavailable = true;
            AddNotice("目标图层“" + TargetLayerName + "”已锁定、冻结或关闭，标注保留原图层。");
        }
    }

    public static partial class GbtValidation
    {
        /// <summary>V15-S4f: the message above plus layer migration, plan/run notices and the rule source.</summary>
        internal static string FormatRestyleMessage(bool wholeDrawing, GbtRestyleResult result)
        {
            string msg = FormatRestyleMessage(wholeDrawing, result.ChangedCount, result.SkippedLockedCount, result.StyleName);
            if (result.ChangedCount <= 0) return msg;
            if (result.LayerMigratedCount > 0)
                msg += "其中 " + result.LayerMigratedCount + " 个标注已迁移到图层“" + result.TargetLayerName + "”。";
            foreach (string notice in result.Notices) msg += notice;
            return msg + "规则来源：" + result.PackName + "（" + result.Discipline + "）。";
        }
    }
}
