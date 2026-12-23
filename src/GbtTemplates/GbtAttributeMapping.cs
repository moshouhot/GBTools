using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace GbtTemplates
{
    /// <summary>V15-S2a: one attribute of a block (definition and/or reference), captured without CAD types.</summary>
    internal sealed class GbtAttributeSample
    {
        internal GbtAttributeSample(string tag, string prompt, string sampleValue, bool hasDefinition, bool hasReference, bool isConstant)
        {
            Tag = tag ?? "";
            Prompt = prompt;
            SampleValue = sampleValue;
            HasDefinition = hasDefinition;
            HasReference = hasReference;
            IsConstant = isConstant;
        }

        public string Tag { get; private set; }
        public string Prompt { get; private set; }
        public string SampleValue { get; private set; }
        public bool HasDefinition { get; private set; }
        public bool HasReference { get; private set; }
        public bool IsConstant { get; private set; }
    }

    /// <summary>V15-S2a: immutable snapshot of a block (reference). Duplicate tags are kept in order.</summary>
    internal sealed class GbtBlockSnapshot
    {
        internal GbtBlockSnapshot(string effectiveName, string actualName, IEnumerable<GbtAttributeSample> attributes)
        {
            EffectiveName = effectiveName ?? "";
            ActualName = actualName ?? EffectiveName;
            var list = new List<GbtAttributeSample>();
            if (attributes != null)
                foreach (GbtAttributeSample a in attributes) if (a != null) list.Add(a);
            Attributes = list.AsReadOnly();
        }

        public string EffectiveName { get; private set; }
        public string ActualName { get; private set; }
        public IReadOnlyList<GbtAttributeSample> Attributes { get; private set; }
    }

    internal sealed class GbtSemanticFieldDef
    {
        internal GbtSemanticFieldDef(string key, string label, bool isStandard)
        {
            Key = key;
            Label = label;
            IsStandard = isStandard;
        }

        public string Key { get; private set; }
        public string Label { get; private set; }
        public bool IsStandard { get; private set; }
    }

    /// <summary>V15-S2a: block selectors. Patterns only know a literal '*' wildcard (never a regex); AllTags is an AND set.</summary>
    internal sealed class GbtBlockMatcher
    {
        internal GbtBlockMatcher(IEnumerable<string> exactNames, IEnumerable<string> patterns, IEnumerable<string> allTags)
        {
            ExactNames = Copy(exactNames);
            Patterns = Copy(patterns);
            AllTags = Copy(allTags);
        }

        public IReadOnlyList<string> ExactNames { get; private set; }
        public IReadOnlyList<string> Patterns { get; private set; }
        public IReadOnlyList<string> AllTags { get; private set; }
        public bool IsEmpty { get { return ExactNames.Count == 0 && Patterns.Count == 0 && AllTags.Count == 0; } }

        private static IReadOnlyList<string> Copy(IEnumerable<string> values)
        {
            var list = new List<string>();
            if (values != null)
                foreach (string v in values) if (!string.IsNullOrEmpty(v)) list.Add(v);
            return list.AsReadOnly();
        }
    }

    /// <summary>V15-S2a: one attribute mapping rule (pack V1/V2 item, built-in legacy rule or native layout).</summary>
    internal sealed class GbtMappingRule
    {
        internal GbtMappingRule(string id, string discipline, string framePath, string thumbnailPath, int priority, GbtBlockMatcher match,
            IDictionary<string, string[]> tagCandidates, bool isBuiltin = false, bool isLegacyV1 = false)
        {
            Id = id;
            Discipline = discipline;
            FramePath = framePath;
            ThumbnailPath = thumbnailPath;
            Priority = priority;
            Match = match;
            IsBuiltin = isBuiltin;
            IsLegacyV1 = isLegacyV1;
            var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            if (tagCandidates != null)
            {
                var keys = new List<string>(tagCandidates.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    string[] tags = tagCandidates[key];
                    if (string.IsNullOrEmpty(key) || tags == null) continue;
                    IReadOnlyList<string> old;
                    var list = map.TryGetValue(key, out old) ? new List<string>(old) : new List<string>();
                    foreach (string t in tags)
                        if (!string.IsNullOrWhiteSpace(t) && !list.Exists(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase))) list.Add(t);
                    if (list.Count > 0) map[key] = list.AsReadOnly();
                }
            }
            TagCandidates = new ReadOnlyDictionary<string, IReadOnlyList<string>>(map);
        }

        public string Id { get; private set; }
        public string Discipline { get; private set; }
        public string FramePath { get; private set; }
        public string ThumbnailPath { get; private set; }
        public int Priority { get; private set; }
        public GbtBlockMatcher Match { get; private set; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>> TagCandidates { get; private set; }
        public bool IsBuiltin { get; private set; }
        public bool IsLegacyV1 { get; private set; }
        public bool HasMapping { get { return TagCandidates.Count > 0; } }
    }

    internal enum GbtMatchStatus { NoMatch, Matched, Ambiguous }

    internal enum GbtMatchKind { None, ExactName, Wildcard, NativeGbTools, CharacteristicTags }

    internal sealed class GbtFieldBinding
    {
        internal GbtFieldBinding(string semanticKey, string tag, string sampleValue, string prompt, bool isConstant, bool isDuplicateTag, string source)
        {
            SemanticKey = semanticKey;
            Tag = tag;
            SampleValue = sampleValue;
            Prompt = prompt;
            IsConstant = isConstant;
            IsDuplicateTag = isDuplicateTag;
            Source = source;
        }

        public string SemanticKey { get; private set; }
        public string Tag { get; private set; }
        public string SampleValue { get; private set; }
        public string Prompt { get; private set; }
        public bool IsConstant { get; private set; }
        public bool IsDuplicateTag { get; private set; }
        /// <summary>"rule", "native" or "prompt" (prompt = recommendation only, never written).</summary>
        public string Source { get; private set; }
    }

    internal sealed class GbtMappingResult
    {
        internal GbtMappingResult(GbtMatchStatus status, GbtMatchKind matchKind, string matchedRuleId,
            IEnumerable<GbtFieldBinding> bindings, IEnumerable<string> diagnostics, bool hasTagConflict)
        {
            Status = status;
            MatchKind = matchKind;
            MatchedRuleId = matchedRuleId;
            Bindings = new List<GbtFieldBinding>(bindings ?? new GbtFieldBinding[0]).AsReadOnly();
            Diagnostics = new List<string>(diagnostics ?? new string[0]).AsReadOnly();
            HasTagConflict = hasTagConflict;
        }

        public GbtMatchStatus Status { get; private set; }
        public GbtMatchKind MatchKind { get; private set; }
        public string MatchedRuleId { get; private set; }
        public IReadOnlyList<GbtFieldBinding> Bindings { get; private set; }
        public IReadOnlyList<string> Diagnostics { get; private set; }
        public bool HasTagConflict { get; private set; }

        public GbtFieldBinding Find(string semanticKey)
        {
            foreach (GbtFieldBinding b in Bindings)
                if (string.Equals(b.SemanticKey, semanticKey, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }
    }

    /// <summary>V15-S2a: the 17 standard semantic keys, their labels, label normalisation and legacy tag aliases.</summary>
    internal static class GbtSemanticFields
    {
        internal const int MaxCustomKeyLength = 64;

        internal static readonly string[] StandardKeys =
        {
            "ProjectName", "SubProject", "DrawingTitle", "DrawingNo", "Scale", "PaperSize", "Discipline", "Stage", "Revision",
            "Date", "Designer", "Checker", "Reviewer", "Approver", "Company", "SheetIndex", "SheetTotal",
        };

        internal static readonly string[] StandardLabels =
        {
            "工程名称", "子项名称", "图名", "图号", "比例", "图幅", "专业", "设计阶段", "版次",
            "日期", "设计", "校对", "审核", "审定", "设计单位", "第几张", "共几张",
        };

        private static readonly Dictionary<string, string> LabelToKey = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> AliasToKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static GbtSemanticFields()
        {
            Label("DrawingNo", "图样代号", "图号");
            Label("DrawingTitle", "图样名称", "图名");
            Label("ProjectName", "工程名称", "项目名称");
            Label("Approver", "批准", "审定");
            Label("Checker", "校核", "校对");
            Label("Scale", "比例");
            Label("PaperSize", "图幅");
            Label("Designer", "设计");
            Label("Reviewer", "审核");
            Label("Date", "日期");
            Label("Stage", "阶段", "设计阶段");
            Label("Revision", "版次");
            Label("Company", "单位", "设计单位", "公司", "单位名称", "勘察单位", "测绘单位", "制造单位");
            Label("Discipline", "专业");
            Label("SubProject", "子项", "子项名称");
            Label("SheetIndex", "第几张", "张号");
            Label("SheetTotal", "共几张", "总张数");

            Alias("DrawingNo", "DWG_NO", "TH", "图号", "图样代号", "DRAWING_NO");
            Alias("DrawingTitle", "DWG_TITLE", "TM", "图名", "图样名称");
            Alias("ProjectName", "PROJECT_NAME", "XMMC", "工程名称", "项目名称");
            Alias("Scale", "SCALE", "BL", "比例");
            Alias("Designer", "DESIGNER", "SJ", "设计");
            Alias("Checker", "CHECKER", "JD", "校对", "校核");
            Alias("Reviewer", "REVIEWER", "SH", "审核");
            Alias("Approver", "APPROVER", "SD", "审定", "批准");
            Alias("Date", "DATE", "RQ", "日期");
            Alias("Revision", "REV", "REVISION", "BC", "版次");
            Alias("Stage", "STAGE", "JD_STAGE", "设计阶段", "阶段");
            Alias("PaperSize", "PAPER", "PAPER_SIZE", "TF", "图幅");
            Alias("Company", "COMPANY", "DW", "设计单位", "单位");
            Alias("Discipline", "DISCIPLINE", "ZY", "专业");
            Alias("SubProject", "SUB_PROJECT", "ZX", "子项名称", "子项");
            Alias("SheetIndex", "SHEET_NO", "SHEET_INDEX", "第几张");
            Alias("SheetTotal", "SHEET_TOTAL", "共几张");
        }

        private static void Label(string key, params string[] labels)
        {
            foreach (string l in labels) LabelToKey[l] = key;
        }

        private static void Alias(string key, params string[] tags)
        {
            Aliases[key] = tags;
            foreach (string t in tags) if (!AliasToKey.ContainsKey(t)) AliasToKey[t] = key;
        }

        internal static IReadOnlyList<GbtSemanticFieldDef> Standard
        {
            get { return WithCustom(null); }
        }

        /// <summary>The 17 standard fields (in order) followed by the custom ones.</summary>
        internal static IReadOnlyList<GbtSemanticFieldDef> WithCustom(IEnumerable<GbtSemanticFieldDef> custom)
        {
            var list = new List<GbtSemanticFieldDef>();
            for (int i = 0; i < StandardKeys.Length; i++) list.Add(new GbtSemanticFieldDef(StandardKeys[i], StandardLabels[i], true));
            if (custom != null)
                foreach (GbtSemanticFieldDef c in custom)
                    if (c != null && !IsStandardKey(c.Key)) list.Add(new GbtSemanticFieldDef(c.Key, c.Label, false));
            return list.AsReadOnly();
        }

        internal static bool TryGetStandardKey(string key, out string canonical)
        {
            canonical = null;
            if (key == null) return false;
            foreach (string k in StandardKeys)
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) { canonical = k; return true; }
            return false;
        }

        internal static bool IsStandardKey(string key)
        {
            string canonical;
            return TryGetStandardKey(key, out canonical);
        }

        /// <summary>ASCII identifier: a letter first, then letters, digits or '_', at most 64 characters.</summary>
        internal static bool IsValidCustomKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > MaxCustomKeyLength) return false;
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                bool letter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
                if (i == 0 ? !letter : !(letter || (c >= '0' && c <= '9') || c == '_')) return false;
            }
            return true;
        }

        /// <summary>Maps a Chinese label (whitespace and trailing ':'/'：' ignored) or a standard key name to its key.</summary>
        internal static bool TryNormalizeLabelToKey(string label, out string key)
        {
            key = null;
            if (label == null) return false;
            var sb = new StringBuilder(label.Length);
            foreach (char c in label) if (!char.IsWhiteSpace(c)) sb.Append(c);
            string s = sb.ToString().TrimEnd(':', '：');
            if (s.Length == 0) return false;
            if (LabelToKey.TryGetValue(s, out key)) return true;
            return TryGetStandardKey(s, out key);
        }

        internal static bool TryGetKeyByAlias(string tag, out string key)
        {
            key = null;
            return tag != null && AliasToKey.TryGetValue(tag.Trim(), out key);
        }

        internal static string[] GetDefaultAliases(string key)
        {
            string[] tags;
            return key != null && Aliases.TryGetValue(key, out tags) ? (string[])tags.Clone() : new string[0];
        }

        /// <summary>Deterministic order: standard keys in table order, then the rest ordinal-ignore-case.</summary>
        internal static List<string> OrderKeys(IEnumerable<string> keys)
        {
            var standard = new List<string>();
            var custom = new List<string>();
            foreach (string k in keys)
            {
                if (IsStandardKey(k)) standard.Add(k);
                else custom.Add(k);
            }
            standard.Sort((a, b) => IndexOf(a).CompareTo(IndexOf(b)));
            custom.Sort(StringComparer.OrdinalIgnoreCase);
            standard.AddRange(custom);
            return standard;
        }

        private static int IndexOf(string key)
        {
            for (int i = 0; i < StandardKeys.Length; i++)
                if (string.Equals(StandardKeys[i], key, StringComparison.OrdinalIgnoreCase)) return i;
            return int.MaxValue;
        }
    }

    /// <summary>
    /// V15-S2a: 3-layer attribute mapping. Layer 1 picks a rule (pack exact names, pack patterns, native GBT_TB_*,
    /// built-in legacy patterns, characteristic tags); layer 2 is the semantic key set; layer 3 binds each key to the
    /// first candidate tag present on the block. Pure BCL, fail-closed for writes.
    /// </summary>
    internal static class GbtAttributeMapping
    {
        internal const string NativePrefix = "GBT_TB_";
        internal const string BuiltinRuleId = "builtin-legacy";
        internal const string SourceRule = "rule";
        internal const string SourceNative = "native";
        internal const string SourcePrompt = "prompt";

        internal static readonly IReadOnlyList<GbtMappingRule> BuiltinRules = CreateBuiltinRules();

        private static IReadOnlyList<GbtMappingRule> CreateBuiltinRules()
        {
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in GbtSemanticFields.StandardKeys)
            {
                string[] aliases = GbtSemanticFields.GetDefaultAliases(key);
                if (aliases.Length > 0) map[key] = aliases;
            }
            var match = new GbtBlockMatcher(null, new[] { "*图签*", "*标题栏*", "*TITLEBLOCK*", "*TB_*" }, null);
            return new List<GbtMappingRule> { new GbtMappingRule(BuiltinRuleId, null, null, null, 0, match, map, true, false) }.AsReadOnly();
        }

        // ------------------------------------------------------------------ layer 1

        internal static GbtMappingResult Resolve(GbtBlockSnapshot block, IEnumerable<GbtMappingRule> rules, string discipline)
        {
            return Resolve(block, rules, discipline, null);
        }

        /// <param name="disciplines">Extra disciplines (e.g. the pack's) consulted before the built-in ones for native names.</param>
        internal static GbtMappingResult Resolve(GbtBlockSnapshot block, IEnumerable<GbtMappingRule> rules, string discipline,
            IEnumerable<DisciplineSpec> disciplines)
        {
            if (block == null) throw new ArgumentNullException("block");
            var diags = new List<string>();
            var exact = new List<GbtMappingRule>();
            var wild = new List<GbtMappingRule>();
            var chars = new List<GbtMappingRule>();
            var builtin = new List<GbtMappingRule>();
            if (rules != null)
                foreach (GbtMappingRule r in rules)
                {
                    if (r == null || r.Match == null || r.Match.IsEmpty) continue; // V1 items without match are never catch-alls
                    if (r.IsBuiltin) { builtin.Add(r); continue; }
                    if (!HasAllTags(block, r.Match)) continue;
                    if (MatchesExact(block, r.Match)) exact.Add(r);
                    else if (MatchesPattern(block, r.Match)) wild.Add(r);
                    else if (r.Match.ExactNames.Count == 0 && r.Match.Patterns.Count == 0) chars.Add(r);
                }

            GbtMappingResult result = PickTier(block, exact, GbtMatchKind.ExactName, discipline, diags);
            if (result != null) return result;
            result = PickTier(block, wild, GbtMatchKind.Wildcard, discipline, diags);
            if (result != null) return result;

            result = ResolveNative(block, disciplines, diags);
            if (result != null) return result;

            var legacy = new List<GbtMappingRule>();
            foreach (GbtMappingRule r in builtin.Count > 0 ? (IEnumerable<GbtMappingRule>)builtin : BuiltinRules)
                if (HasAllTags(block, r.Match) && (MatchesExact(block, r.Match) || MatchesPattern(block, r.Match))) legacy.Add(r);
            result = PickTier(block, legacy, GbtMatchKind.Wildcard, discipline, diags);
            if (result != null) return result;

            result = PickTier(block, chars, GbtMatchKind.CharacteristicTags, discipline, diags);
            if (result != null) return result;

            diags.Add("块“" + block.EffectiveName + "”没有匹配的标题栏规则。");
            return new GbtMappingResult(GbtMatchStatus.NoMatch, GbtMatchKind.None, null, null, diags, false);
        }

        private static GbtMappingResult PickTier(GbtBlockSnapshot block, List<GbtMappingRule> hits, GbtMatchKind kind, string discipline, List<string> diags)
        {
            if (hits.Count == 0) return null;
            hits.Sort((a, b) =>
            {
                int c = Score(b, discipline).CompareTo(Score(a, discipline));
                if (c == 0) c = b.Priority.CompareTo(a.Priority);
                if (c == 0) c = string.CompareOrdinal(a.Id, b.Id);
                return c;
            });
            GbtMappingRule top = hits[0];
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            var tied = new List<string>();
            foreach (GbtMappingRule r in hits)
            {
                if (Score(r, discipline) != Score(top, discipline) || r.Priority != top.Priority) break;
                bool ignored;
                signatures.Add(Signature(Bind(block, r, SourceRule, new List<string>(), out ignored)));
                tied.Add(r.Id);
            }
            if (signatures.Count > 1)
            {
                diags.Add("多条同级同优先级规则映射不同，无法确定：" + string.Join(", ", tied.ToArray()) + "。");
                return new GbtMappingResult(GbtMatchStatus.Ambiguous, kind, null, null, diags, false);
            }
            bool conflict;
            List<GbtFieldBinding> bindings = Bind(block, top, SourceRule, diags, out conflict);
            return new GbtMappingResult(GbtMatchStatus.Matched, kind, top.Id, bindings, diags, conflict);
        }

        private static int Score(GbtMappingRule r, string discipline)
        {
            if (string.IsNullOrEmpty(r.Discipline) || string.IsNullOrEmpty(discipline)) return 1;
            return string.Equals(r.Discipline, discipline, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        }

        private static string Signature(List<GbtFieldBinding> bindings)
        {
            var sb = new StringBuilder();
            foreach (GbtFieldBinding b in bindings) sb.Append(b.SemanticKey.ToUpperInvariant()).Append('=').Append(b.Tag.ToUpperInvariant()).Append('\n');
            return sb.ToString();
        }

        private static bool MatchesExact(GbtBlockSnapshot block, GbtBlockMatcher m)
        {
            foreach (string n in m.ExactNames)
                if (string.Equals(n, block.EffectiveName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, block.ActualName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool MatchesPattern(GbtBlockSnapshot block, GbtBlockMatcher m)
        {
            foreach (string p in m.Patterns)
                if (WildcardMatch(p, block.EffectiveName) || WildcardMatch(p, block.ActualName)) return true;
            return false;
        }

        private static bool HasAllTags(GbtBlockSnapshot block, GbtBlockMatcher m)
        {
            foreach (string t in m.AllTags)
            {
                int count;
                if (FindAttribute(block, t, out count) == null) return false;
            }
            return true;
        }

        /// <summary>Case-insensitive glob where '*' is the only wildcard (no regex, linear backtracking).</summary>
        internal static bool WildcardMatch(string pattern, string text)
        {
            if (pattern == null || text == null) return false;
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])) { p++; t++; }
                else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
                else if (star >= 0) { p = star + 1; t = ++mark; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        // ------------------------------------------------------------------ native GBT_TB_* blocks

        private static GbtMappingResult ResolveNative(GbtBlockSnapshot block, IEnumerable<DisciplineSpec> extra, List<string> diags)
        {
            var all = new List<DisciplineSpec>();
            if (extra != null) foreach (DisciplineSpec d in extra) if (d != null) all.Add(d);
            all.AddRange(GbtCatalog.GetBuiltinDisciplines());
            bool unresolved = false;
            foreach (string name in new[] { block.EffectiveName, block.ActualName })
            {
                DisciplineSpec d;
                string layout;
                if (!TryParseNativeName(name, all, out d, out layout)) continue;
                if (d == null) { unresolved = true; continue; }
                var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                List<string> labels = GbtTitleBlockModel.GetEditableFieldLabels(d, layout);
                for (int i = 0; i < labels.Count; i++)
                {
                    string key;
                    if (GbtSemanticFields.TryNormalizeLabelToKey(labels[i], out key) && !map.ContainsKey(key))
                        map[key] = new[] { GbtTitleBlockModel.SlotTag(i) };
                }
                string id = "native:" + d.Code + ":" + (layout == GbtTitleBlockModel.LayoutGb4 ? "GB4" : "GEN");
                var rule = new GbtMappingRule(id, d.Name, null, null, 0, null, map, true, false);
                bool conflict;
                List<GbtFieldBinding> bindings = Bind(block, rule, SourceNative, diags, out conflict);
                return new GbtMappingResult(GbtMatchStatus.Matched, GbtMatchKind.NativeGbTools, id, bindings, diags, conflict);
            }
            if (!unresolved) return null;
            diags.Add("块“" + block.EffectiveName + "”是 GBTools 原生标题栏，但专业代码或版式无法识别，请按提示确认映射。");
            return new GbtMappingResult(GbtMatchStatus.NoMatch, GbtMatchKind.None, null, null, diags, false);
        }

        /// <summary>
        /// Parses GBT_TB_&lt;CODE&gt;_&lt;PAPER&gt;_T&lt;H&gt;_&lt;GEN|GB4&gt;_v&lt;N&gt;[_&lt;n&gt;] from the end (the code "GEN" collides
        /// with the layout token). Returns true for the native syntax; <paramref name="discipline"/> is null when no code matches.
        /// </summary>
        internal static bool TryParseNativeName(string name, IList<DisciplineSpec> disciplines, out DisciplineSpec discipline, out string layout)
        {
            discipline = null;
            layout = null;
            if (name == null || !name.StartsWith(NativePrefix, StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = name.Substring(NativePrefix.Length).Split('_');
            int end = parts.Length - 1;
            if (end >= 1 && IsDigits(parts[end], 0) && IsTagged(parts[end - 1], 'V')) end--;
            if (end < 0 || !IsTagged(parts[end], 'V')) return false;
            end--;
            if (end < 0) return false;
            string lay = parts[end].ToUpperInvariant();
            if (lay == "GB4") layout = GbtTitleBlockModel.LayoutGb4;
            else if (lay == "GEN") layout = GbtTitleBlockModel.LayoutGeneric;
            else return false;
            end--;
            if (end < 0 || !IsTagged(parts[end], 'T')) { layout = null; return false; }
            end--;
            if (end < 1) { layout = null; return false; }
            string head = string.Join("_", parts, 0, end + 1);
            if (disciplines != null)
                foreach (DisciplineSpec d in disciplines)
                {
                    if (d == null || string.IsNullOrEmpty(d.Code)) continue;
                    if (head.Length > d.Code.Length + 1 && head.StartsWith(d.Code + "_", StringComparison.OrdinalIgnoreCase) &&
                        (discipline == null || d.Code.Length > discipline.Code.Length)) discipline = d;
                }
            return true;
        }

        private static bool IsTagged(string s, char prefix)
        {
            return s.Length >= 2 && char.ToUpperInvariant(s[0]) == prefix && IsDigits(s, 1);
        }

        private static bool IsDigits(string s, int start)
        {
            if (s.Length <= start) return false;
            for (int i = start; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        // ------------------------------------------------------------------ layer 3

        private static List<GbtFieldBinding> Bind(GbtBlockSnapshot block, GbtMappingRule rule, string source, List<string> diags, out bool conflict)
        {
            conflict = false;
            var list = new List<GbtFieldBinding>();
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in GbtSemanticFields.OrderKeys(rule.TagCandidates.Keys))
            {
                foreach (string tag in rule.TagCandidates[key])
                {
                    int count;
                    GbtAttributeSample a = FindAttribute(block, tag, out count);
                    if (a == null) continue;
                    if (count > 1) diags.Add("属性标记“" + a.Tag + "”在块中出现 " + count + " 次，只读取第一个，禁止写入。");
                    string owner;
                    if (owners.TryGetValue(a.Tag, out owner))
                    {
                        conflict = true;
                        diags.Add("属性标记“" + a.Tag + "”同时绑定到字段 " + owner + " 和 " + key + "。");
                    }
                    else owners[a.Tag] = key;
                    list.Add(new GbtFieldBinding(key, a.Tag, a.SampleValue, a.Prompt, a.IsConstant, count > 1, source));
                    break;
                }
            }
            return list;
        }

        private static GbtAttributeSample FindAttribute(GbtBlockSnapshot block, string tag, out int count)
        {
            count = 0;
            GbtAttributeSample first = null;
            if (string.IsNullOrEmpty(tag)) return null;
            foreach (GbtAttributeSample a in block.Attributes)
                if (string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                    if (first == null) first = a;
                }
            return first;
        }

        // ------------------------------------------------------------------ public operations

        /// <summary>Resolve, then (unless ambiguous) propose bindings for unbound keys from Prompt/Tag aliases (Source = "prompt").</summary>
        internal static GbtMappingResult Recommend(GbtBlockSnapshot block, GbtStandardPack pack, string discipline)
        {
            if (block == null) throw new ArgumentNullException("block");
            IEnumerable<GbtMappingRule> rules = pack != null ? (IEnumerable<GbtMappingRule>)pack.MappingRules : BuiltinRules;
            GbtMappingResult r = Resolve(block, rules, discipline, pack != null ? pack.GetDisciplines() : null);
            if (r.Status == GbtMatchStatus.Ambiguous) return r;

            var bindings = new List<GbtFieldBinding>(r.Bindings);
            var diags = new List<string>(r.Diagnostics);
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GbtFieldBinding b in bindings) { keys.Add(b.SemanticKey); tags.Add(b.Tag); }
            foreach (GbtAttributeSample a in block.Attributes)
            {
                if (a.Tag.Length == 0 || tags.Contains(a.Tag)) continue;
                string key;
                if (!GbtSemanticFields.TryNormalizeLabelToKey(a.Prompt, out key) &&
                    !GbtSemanticFields.TryGetKeyByAlias(a.Tag, out key) &&
                    !GbtSemanticFields.TryNormalizeLabelToKey(a.Tag, out key)) continue;
                if (keys.Contains(key)) continue;
                keys.Add(key);
                tags.Add(a.Tag);
                int count;
                FindAttribute(block, a.Tag, out count);
                bindings.Add(new GbtFieldBinding(key, a.Tag, a.SampleValue, a.Prompt, a.IsConstant, count > 1, SourcePrompt));
                diags.Add("推荐（需确认）：" + key + " ← " + a.Tag + "。");
            }
            return new GbtMappingResult(r.Status, r.MatchKind, r.MatchedRuleId, bindings, diags, r.HasTagConflict);
        }

        /// <summary>Semantic key -> current value. A key without a binding (or whose tag is gone) is absent, never "".</summary>
        internal static Dictionary<string, string> ReadValues(GbtBlockSnapshot block, GbtMappingResult mapping)
        {
            if (block == null) throw new ArgumentNullException("block");
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (mapping == null) return values;
            foreach (GbtFieldBinding b in mapping.Bindings)
            {
                int count;
                GbtAttributeSample a = FindAttribute(block, b.Tag, out count);
                if (a != null && !values.ContainsKey(b.SemanticKey)) values[b.SemanticKey] = a.SampleValue ?? "";
            }
            return values;
        }

        /// <summary>
        /// Fail-closed translation of semantic values into tag writes. Requires a unique match without tag conflicts.
        /// Only keys that are both requested and bound by a rule/native layout are emitted; requested writes to constant
        /// or duplicated tags fail; unbound and prompt-only keys are never written.
        /// </summary>
        internal static bool TryBuildWrites(GbtBlockSnapshot block, GbtMappingResult mapping, IDictionary<string, string> semanticValues,
            out Dictionary<string, string> tagValues, out string error)
        {
            tagValues = null;
            error = null;
            if (block == null || mapping == null) { error = "缺少块或映射结果。"; return false; }
            if (mapping.Status != GbtMatchStatus.Matched) { error = "标题栏规则未唯一匹配（" + mapping.Status + "），拒绝写入。"; return false; }
            if (mapping.HasTagConflict) { error = "映射存在属性标记冲突，拒绝写入。"; return false; }
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (semanticValues != null)
            {
                var keys = new List<string>(semanticValues.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    GbtFieldBinding b = mapping.Find(key);
                    if (b == null || b.Source == SourcePrompt) continue;
                    int count;
                    GbtAttributeSample a = FindAttribute(block, b.Tag, out count);
                    if (a == null) { error = "字段 " + key + " 绑定的属性“" + b.Tag + "”在块中不存在。"; return false; }
                    if (count > 1 || b.IsDuplicateTag) { error = "字段 " + key + " 绑定的属性“" + b.Tag + "”在块中重复，拒绝写入。"; return false; }
                    if (a.IsConstant || b.IsConstant) { error = "字段 " + key + " 绑定的属性“" + b.Tag + "”是常量属性，不能写入。"; return false; }
                    result[a.Tag] = semanticValues[key] ?? "";
                }
            }
            tagValues = result;
            return true;
        }
    }
}
