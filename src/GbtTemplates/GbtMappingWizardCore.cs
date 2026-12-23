using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S2c: pure-BCL core logic behind the GBTMAP legacy-frame mapping wizard and GBTRESOURCE dialog.
    /// Zero CAD or WinForms dependencies so every validation, export and path-safety rule is unit-tested on both TFMs.
    /// </summary>
    internal static class GbtMappingWizardCore
    {
        internal const string UnmappedSentinel = "";

        /// <summary>Detects headless CAD host (accoreconsole.exe or non-interactive session) per Probe P-F.</summary>
        internal static bool IsHeadlessHost()
        {
            try
            {
                if (!Environment.UserInteractive) return true;
                string proc = Process.GetCurrentProcess().ProcessName;
                return string.Equals(proc, "accoreconsole", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return !Environment.UserInteractive;
            }
        }

        /// <summary>Builds a deterministic, GbtMappingJson.IsSafeId-compliant default rule ID from a block name.</summary>
        internal static string SuggestRuleId(string effectiveBlockName)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(effectiveBlockName))
            {
                bool lastDash = false;
                foreach (char c in effectiveBlockName.Trim())
                {
                    if (sb.Length >= 48) break;
                    if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    {
                        sb.Append(char.ToLowerInvariant(c));
                        lastDash = false;
                    }
                    else if ((c == '_' || c == '-') && sb.Length > 0 && !lastDash)
                    {
                        sb.Append('-');
                        lastDash = true;
                    }
                    else if (sb.Length > 0 && !lastDash)
                    {
                        sb.Append('-');
                        lastDash = true;
                    }
                }
            }
            string raw = sb.ToString().Trim('-');
            if (raw.Length == 0 || !GbtMappingJson.IsSafeId(raw)) return "legacy-titleblock";
            return raw;
        }

        /// <summary>
        /// Returns the block name suitable for exactNames matching (effective name, never an anonymous '*U...' name).
        /// Returns null when the block has no usable non-anonymous effective name.
        /// </summary>
        internal static string SuggestMatchBlockName(GbtBlockSnapshot block)
        {
            if (block == null) return null;
            string eff = (block.EffectiveName ?? "").Trim();
            if (eff.Length > 0 && !eff.StartsWith("*", StringComparison.Ordinal)) return eff;
            return null;
        }

        /// <summary>
        /// Validates wizard selections, detects duplicate target tags, builds an immutable V2 rule and serializes it
        /// through the shared <see cref="GbtMappingJson.TrySerializeStandaloneRule"/> path (never emits sample values).
        /// </summary>
        internal static bool TryBuildAndSerializeRule(
            GbtBlockSnapshot block,
            string ruleId,
            string discipline,
            int priority,
            IDictionary<string, string> selectedBindings,
            IEnumerable<GbtSemanticFieldDef> customFields,
            out GbtMappingRule rule,
            out string json,
            out string error)
        {
            rule = null;
            json = null;
            error = null;
            if (block == null) { error = "缺少标题栏块快照。"; return false; }

            string id = (ruleId ?? "").Trim();
            if (!GbtMappingJson.IsSafeId(id))
            {
                error = "规则 ID“" + id + "”无效（仅允许 1–64 个 ASCII 字母、数字、'_'、'-'、'.'，且不含 '..'）。";
                return false;
            }
            if (priority < GbtMappingJson.MinPriority || priority > GbtMappingJson.MaxPriority)
            {
                error = "优先级必须在 " + GbtMappingJson.MinPriority + " 到 " + GbtMappingJson.MaxPriority + " 之间。";
                return false;
            }

            var tagToKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var usedTags = new List<string>();
            if (selectedBindings != null)
            {
                foreach (string key in GbtSemanticFields.OrderKeys(selectedBindings.Keys))
                {
                    string rawTag = selectedBindings[key];
                    if (string.IsNullOrWhiteSpace(rawTag)) continue;
                    string tag = rawTag.Trim();
                    string owner;
                    if (tagToKey.TryGetValue(tag, out owner))
                    {
                        error = "属性标记“" + tag + "”同时绑定到字段 " + owner + " 和 " + key + "，请消除重复绑定后再导出。";
                        return false;
                    }
                    tagToKey[tag] = key;
                    candidates[key] = new[] { tag };
                    usedTags.Add(tag);
                }
            }
            if (candidates.Count == 0)
            {
                error = "请至少映射一个标准或自定义字段后再导出。";
                return false;
            }

            string exactName = SuggestMatchBlockName(block);
            GbtBlockMatcher matcher = exactName != null
                ? new GbtBlockMatcher(new[] { exactName }, null, null)
                : new GbtBlockMatcher(null, null, usedTags);

            string cleanDiscipline = string.IsNullOrWhiteSpace(discipline) ? null : discipline.Trim();
            var built = new GbtMappingRule(id, cleanDiscipline, null, null, priority, matcher, candidates, false, false);
            if (!GbtMappingJson.TrySerializeStandaloneRule(built, customFields, out json, out error))
                return false;

            rule = built;
            return true;
        }

        /// <summary>
        /// Fail-closed guard: returns true if <paramref name="targetFilePath"/> sits inside the active snapshot or local
        /// pack cache directory (so GBTMAP never corrupts or overwrites cached snapshots/manifest).
        /// </summary>
        internal static bool IsPathInsideProtectedCache(string targetFilePath, string snapshotRoot, string cacheRoot)
        {
            if (string.IsNullOrWhiteSpace(targetFilePath)) return true;
            return IsUnderDirectory(targetFilePath, snapshotRoot) || IsUnderDirectory(targetFilePath, cacheRoot);
        }

        private static bool IsUnderDirectory(string filePath, string dirPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(dirPath)) return false;
            try
            {
                string fullFile = Path.GetFullPath(filePath);
                string fullDir = Path.GetFullPath(dirPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(fullFile, fullDir, StringComparison.OrdinalIgnoreCase)) return true;
                return fullFile.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return true; // fail closed on invalid path
            }
        }

        /// <summary>
        /// Derives initial semantic values for frame insertion from existing <see cref="GbtSettings"/> title fields and
        /// scale/paper/discipline metadata. Blank values are omitted so target DWG defaults remain intact.
        /// </summary>
        internal static Dictionary<string, string> BuildSemanticValuesFromSettings(GbtSettings settings, GbtStandardPack pack)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (settings == null) return values;

            DisciplineSpec spec = pack != null
                ? pack.GetDiscipline(settings.Discipline)
                : GbtCatalog.GetDiscipline(settings.Discipline);
            if (spec != null && settings.Fields != null)
            {
                string layout = settings.TitleBlockLayout ?? GbtTitleBlockModel.LayoutGeneric;
                List<string> labels = GbtTitleBlockModel.GetEditableFieldLabels(spec, layout);
                for (int i = 0; i < labels.Count; i++)
                {
                    string key;
                    if (!GbtSemanticFields.TryNormalizeLabelToKey(labels[i], out key)) continue;
                    string val;
                    if (settings.Fields.TryGetValue(labels[i], out val) && !string.IsNullOrWhiteSpace(val))
                        values[key] = val.Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(settings.Discipline)) values["Discipline"] = settings.Discipline.Trim();
            if (!string.IsNullOrWhiteSpace(settings.Paper)) values["PaperSize"] = settings.Paper.Trim();
            if (settings.Scale > 0 && !double.IsNaN(settings.Scale) && !double.IsInfinity(settings.Scale))
                values["Scale"] = GbtCatalog.FormatScale(settings.Scale);
            return values;
        }
    }
}
