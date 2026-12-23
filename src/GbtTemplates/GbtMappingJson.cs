using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S2a: what titleblocks.json may reference. <c>Disciplines</c> null = no discipline check (standalone rule);
    /// <c>PackRoot</c> null = no file references allowed (standalone rule).
    /// </summary>
    internal sealed class GbtMappingParseContext
    {
        internal GbtMappingParseContext(IEnumerable<string> disciplines, string packRoot, IEnumerable<string> declaredFiles)
        {
            Disciplines = disciplines == null ? null : new HashSet<string>(disciplines, StringComparer.Ordinal);
            PackRoot = packRoot;
            Declared = new HashSet<string>(declaredFiles ?? new string[0], StringComparer.Ordinal);
        }

        internal static readonly GbtMappingParseContext Standalone = new GbtMappingParseContext(null, null, null);

        internal HashSet<string> Disciplines { get; private set; }
        internal string PackRoot { get; private set; }
        internal HashSet<string> Declared { get; private set; }
    }

    /// <summary>V15-S2a: parsed titleblocks.json (V1 = no mappingVersion, V2 = "mappingVersion": 2).</summary>
    internal sealed class GbtMappingCatalog
    {
        internal GbtMappingCatalog(int mappingVersion, IEnumerable<GbtMappingRule> rules, IEnumerable<GbtSemanticFieldDef> customFields,
            IEnumerable<GbtPackSymbolRef> symbols)
        {
            MappingVersion = mappingVersion;
            Rules = new List<GbtMappingRule>(rules ?? new GbtMappingRule[0]).AsReadOnly();
            CustomFields = new List<GbtSemanticFieldDef>(customFields ?? new GbtSemanticFieldDef[0]).AsReadOnly();
            Symbols = new List<GbtPackSymbolRef>(symbols ?? new GbtPackSymbolRef[0]).AsReadOnly();
        }

        public int MappingVersion { get; private set; }
        public IReadOnlyList<GbtMappingRule> Rules { get; private set; }
        public IReadOnlyList<GbtSemanticFieldDef> CustomFields { get; private set; }
        public IReadOnlyList<GbtPackSymbolRef> Symbols { get; private set; }
    }

    /// <summary>V15-S2a: strict titleblocks.json V1/V2 parser and canonical standalone V2 rule exporter. Pure BCL.</summary>
    internal static class GbtMappingJson
    {
        internal const string FileName = "titleblocks.json";
        internal const int MinPriority = -1000;
        internal const int MaxPriority = 1000;
        private const int MaxTextLength = 255;
        private const string F = FileName;

        private static readonly string[] RootKeysV2 = { "mappingVersion", "metadata", "customFields", "items", "symbols" };
        private static readonly string[] ItemKeysV2 = { "id", "discipline", "framePath", "thumbnailPath", "priority", "match", "mapping" };
        private static readonly string[] MatchKeys = { "exactNames", "patterns", "allTags" };
        private static readonly string[] CustomFieldKeys = { "key", "label" };
        private static readonly string[] SymbolKeys = { "id", "name", "symbolPath", "thumbnailPath" };

        private sealed class MappingException : Exception
        {
            public MappingException(string message) : base(message) { }
        }

        internal static bool TryParse(string json, GbtMappingParseContext context, out GbtMappingCatalog catalog, out string error)
        {
            catalog = null;
            IDictionary<string, object> root;
            if (!GbtJson.TryParsePackObject(json, out root, out error)) { error = F + "：" + error; return false; }
            return TryParse(root, context, out catalog, out error);
        }

        internal static bool TryParse(IDictionary<string, object> root, GbtMappingParseContext context, out GbtMappingCatalog catalog, out string error)
        {
            catalog = null;
            error = null;
            try
            {
                if (root == null) throw new MappingException(F + "：根节点必须是对象。");
                GbtMappingParseContext ctx = context ?? GbtMappingParseContext.Standalone;
                object version = null;
                foreach (KeyValuePair<string, object> kv in root)
                {
                    if (!string.Equals(kv.Key, "mappingVersion", StringComparison.OrdinalIgnoreCase)) continue;
                    if (kv.Key != "mappingVersion") throw new MappingException(F + "：属性名必须是 mappingVersion（区分大小写）。");
                    version = kv.Value;
                }
                if (version == null && !root.ContainsKey("mappingVersion")) catalog = ParseV1(root, ctx);
                else if (version is long && (long)version == 2) catalog = ParseV2(root, ctx);
                else throw new MappingException(F + "：不支持的 mappingVersion（只支持整数 2，或省略表示 V1）。");
                return true;
            }
            catch (MappingException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------ V1

        private static GbtMappingCatalog ParseV1(IDictionary<string, object> o, GbtMappingParseContext ctx)
        {
            var rules = new List<GbtMappingRule>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in ReqArray(o, "items", F))
            {
                var t = item as IDictionary<string, object>;
                if (t == null) throw new MappingException(F + "：items 的每一项都必须是对象。");
                string id = ReqString(t, "id", F);
                if (!IsSafeId(id)) throw new MappingException(F + "：标题栏 id“" + id + "”无效。");
                if (!ids.Add(id)) throw new MappingException(F + "：标题栏 id“" + id + "”重复。");
                string c = F + " 标题栏“" + id + "”";
                string discipline = ReqString(t, "discipline", c);
                CheckDiscipline(ctx, discipline, c);
                string frame = OptResource(t, "framePath", ".dwg", null, ctx, c);
                string thumb = OptResource(t, "thumbnailPath", ".png", null, ctx, c);
                var candidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                object m;
                if (t.TryGetValue("mapping", out m))
                {
                    var map = m as IDictionary<string, object>;
                    if (map == null) throw new MappingException(c + "：mapping 必须是对象。");
                    var keys = new List<string>(map.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    foreach (string rawKey in keys)
                    {
                        string tag = map[rawKey] as string;
                        if (tag == null) throw new MappingException(c + "：mapping 的值必须是字符串。");
                        if (tag.Trim().Length == 0) continue;
                        string key;
                        if (!GbtSemanticFields.TryNormalizeLabelToKey(rawKey, out key)) key = rawKey; // legacy custom key
                        string[] old;
                        var list = new List<string>(candidates.TryGetValue(key, out old) ? old : new string[0]);
                        list.Add(tag.Trim());
                        candidates[key] = list.ToArray();
                    }
                }
                rules.Add(new GbtMappingRule(id, discipline, frame, thumb, 0, null, candidates, false, true));
            }
            return new GbtMappingCatalog(1, rules, null, null);
        }

        // ------------------------------------------------------------------ V2

        private static GbtMappingCatalog ParseV2(IDictionary<string, object> o, GbtMappingParseContext ctx)
        {
            CheckKeys(o, RootKeysV2, F);
            object meta;
            if (o.TryGetValue("metadata", out meta))
            {
                var md = meta as IDictionary<string, object>;
                if (md == null) throw new MappingException(F + "：metadata 必须是对象。");
                foreach (KeyValuePair<string, object> kv in md)
                    if (!(kv.Value is string)) throw new MappingException(F + "：metadata." + kv.Key + " 必须是字符串。");
            }

            var custom = new List<GbtSemanticFieldDef>();
            var customByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (o.ContainsKey("customFields"))
                foreach (object item in ReqArray(o, "customFields", F))
                {
                    var cf = item as IDictionary<string, object>;
                    if (cf == null) throw new MappingException(F + "：customFields 的每一项都必须是对象。");
                    CheckKeys(cf, CustomFieldKeys, F + " customFields");
                    string key = ReqString(cf, "key", F + " customFields");
                    if (!GbtSemanticFields.IsValidCustomKey(key))
                        throw new MappingException(F + "：自定义字段 key“" + key + "”无效（须以字母开头，仅含字母、数字、'_'，不超过 64 个字符）。");
                    if (GbtSemanticFields.IsStandardKey(key) || customByKey.ContainsKey(key))
                        throw new MappingException(F + "：自定义字段 key“" + key + "”与标准字段或其他自定义字段重复（不区分大小写）。");
                    string label = ReqString(cf, "label", F + " customFields").Trim();
                    if (label.Length == 0 || label.Length > 64) throw new MappingException(F + "：自定义字段“" + key + "”的 label 不能为空且不能超过 64 个字符。");
                    customByKey[key] = key;
                    custom.Add(new GbtSemanticFieldDef(key, label, false));
                }

            var rules = new List<GbtMappingRule>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in ReqArray(o, "items", F))
            {
                var t = item as IDictionary<string, object>;
                if (t == null) throw new MappingException(F + "：items 的每一项都必须是对象。");
                string id = ReqString(t, "id", F);
                if (!IsSafeId(id)) throw new MappingException(F + "：标题栏 id“" + id + "”无效。");
                if (!ids.Add(id)) throw new MappingException(F + "：标题栏 id“" + id + "”重复。");
                string c = F + " 标题栏“" + id + "”";
                CheckKeys(t, ItemKeysV2, c);
                string discipline = null;
                if (t.ContainsKey("discipline"))
                {
                    discipline = ReqString(t, "discipline", c);
                    CheckDiscipline(ctx, discipline, c);
                }
                string frame = OptResource(t, "framePath", ".dwg", "frames/", ctx, c);
                string thumb = OptResource(t, "thumbnailPath", ".png", "thumbnails/", ctx, c);
                int priority = 0;
                if (t.ContainsKey("priority"))
                {
                    long p = ReqLong(t, "priority", c);
                    if (p < MinPriority || p > MaxPriority) throw new MappingException(c + "：priority 必须在 " + MinPriority + "–" + MaxPriority + " 范围内。");
                    priority = (int)p;
                }
                GbtBlockMatcher match = null;
                if (t.ContainsKey("match")) match = ParseMatch(ReqObject(t, "match", c), c);
                else if (frame == null) throw new MappingException(c + "：没有 framePath 时必须提供 match。");

                var candidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                if (t.ContainsKey("mapping"))
                {
                    IDictionary<string, object> map = ReqObject(t, "mapping", c);
                    var keys = new List<string>(map.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    foreach (string rawKey in keys)
                    {
                        string key;
                        if (!GbtSemanticFields.TryGetStandardKey(rawKey, out key) && !customByKey.TryGetValue(rawKey, out key))
                            throw new MappingException(c + "：mapping 引用了未声明的字段“" + rawKey + "”。");
                        List<string> tags = StringList(map[rawKey], c + " mapping." + rawKey);
                        if (tags.Count == 0) throw new MappingException(c + "：mapping." + rawKey + " 不能是空数组。");
                        candidates[key] = tags.ToArray();
                    }
                }
                rules.Add(new GbtMappingRule(id, discipline, frame, thumb, priority, match, candidates, false, false));
            }

            var symbols = new List<GbtPackSymbolRef>();
            var symbolIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (o.ContainsKey("symbols"))
                foreach (object item in ReqArray(o, "symbols", F))
                {
                    var s = item as IDictionary<string, object>;
                    if (s == null) throw new MappingException(F + "：symbols 的每一项都必须是对象。");
                    string id = ReqString(s, "id", F + " symbols");
                    if (!IsSafeId(id)) throw new MappingException(F + "：符号 id“" + id + "”无效。");
                    if (!symbolIds.Add(id)) throw new MappingException(F + "：符号 id“" + id + "”重复。");
                    string c = F + " 符号“" + id + "”";
                    CheckKeys(s, SymbolKeys, c);
                    string name = ReqString(s, "name", c).Trim();
                    if (name.Length == 0 || name.Length > 128) throw new MappingException(c + "：name 不能为空且不能超过 128 个字符。");
                    if (!s.ContainsKey("symbolPath")) throw new MappingException(c + "：缺少必填字段 symbolPath。");
                    string path = OptResource(s, "symbolPath", ".dwg", "symbols/", ctx, c);
                    string thumb = OptResource(s, "thumbnailPath", ".png", "thumbnails/", ctx, c);
                    symbols.Add(new GbtPackSymbolRef(id, name, path, thumb));
                }
            return new GbtMappingCatalog(2, rules, custom, symbols);
        }

        private static GbtBlockMatcher ParseMatch(IDictionary<string, object> m, string c)
        {
            CheckKeys(m, MatchKeys, c + " match");
            List<string> exact = m.ContainsKey("exactNames") ? StringList(m["exactNames"], c + " match.exactNames") : new List<string>();
            List<string> patterns = m.ContainsKey("patterns") ? StringList(m["patterns"], c + " match.patterns") : new List<string>();
            List<string> tags = m.ContainsKey("allTags") ? StringList(m["allTags"], c + " match.allTags") : new List<string>();
            foreach (string p in patterns)
                if (p.Replace("*", "").Length == 0) throw new MappingException(c + "：match.patterns 不能只包含 '*'（不允许通配全部块）。");
            if (exact.Count == 0 && patterns.Count == 0 && tags.Count == 0)
                throw new MappingException(c + "：match 至少需要一个非空的 exactNames、patterns 或 allTags。");
            return new GbtBlockMatcher(exact, patterns, tags);
        }

        /// <summary>Array of non-blank, untrimmed-equal, case-insensitively unique strings (≤ 255 chars).</summary>
        private static List<string> StringList(object v, string c)
        {
            var a = v as List<object>;
            if (a == null) throw new MappingException(c + " 必须是字符串数组。");
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object x in a)
            {
                string s = x as string;
                if (s == null || s.Trim().Length == 0 || s != s.Trim() || s.Length > MaxTextLength)
                    throw new MappingException(c + " 只能包含非空、无首尾空格且不超过 " + MaxTextLength + " 个字符的字符串。");
                if (!seen.Add(s)) throw new MappingException(c + " 中“" + s + "”重复。");
                list.Add(s);
            }
            return list;
        }

        private static void CheckDiscipline(GbtMappingParseContext ctx, string discipline, string c)
        {
            if (ctx.Disciplines != null && !ctx.Disciplines.Contains(discipline))
                throw new MappingException(c + "：引用了未知专业“" + discipline + "”。");
            if (ctx.Disciplines == null && discipline.Trim().Length == 0)
                throw new MappingException(c + "：discipline 不能为空。");
        }

        /// <summary>Resolve (path safety) → extension → directory (V2 only) → declared in manifest.json files.</summary>
        private static string OptResource(IDictionary<string, object> t, string key, string extension, string directory,
            GbtMappingParseContext ctx, string c)
        {
            if (!t.ContainsKey(key)) return null;
            string path = ReqString(t, key, c);
            if (ctx.PackRoot == null) throw new MappingException(c + "：独立映射规则不能引用文件（" + key + "）。");
            string full, error;
            if (!GbtPackLoader.TryResolveFile(ctx.PackRoot, path, out full, out error)) throw new MappingException(c + "：" + error);
            if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) throw new MappingException(c + "：" + key + " 必须是 " + extension + " 文件。");
            if (directory != null && !path.StartsWith(directory, StringComparison.Ordinal))
                throw new MappingException(c + "：" + key + " 必须位于 " + directory + " 目录下。");
            if (!ctx.Declared.Contains(path)) throw new MappingException(c + "：" + key + "“" + path + "”未在 manifest.json files 中声明。");
            return path;
        }

        private static void CheckKeys(IDictionary<string, object> o, string[] allowed, string c)
        {
            foreach (string k in o.Keys)
                if (Array.IndexOf(allowed, k) < 0) throw new MappingException(c + "：不支持的属性“" + k + "”。");
        }

        private static object Req(IDictionary<string, object> o, string key, string c)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) throw new MappingException(c + "：缺少必填字段 " + key + "。");
            return v;
        }

        private static string ReqString(IDictionary<string, object> o, string key, string c)
        {
            string s = Req(o, key, c) as string;
            if (s == null) throw new MappingException(c + "：" + key + " 必须是字符串。");
            return s;
        }

        private static long ReqLong(IDictionary<string, object> o, string key, string c)
        {
            object v = Req(o, key, c);
            if (!(v is long)) throw new MappingException(c + "：" + key + " 必须是整数。");
            return (long)v;
        }

        private static List<object> ReqArray(IDictionary<string, object> o, string key, string c)
        {
            var a = Req(o, key, c) as List<object>;
            if (a == null) throw new MappingException(c + "：" + key + " 必须是数组。");
            return a;
        }

        private static IDictionary<string, object> ReqObject(IDictionary<string, object> o, string key, string c)
        {
            var d = Req(o, key, c) as IDictionary<string, object>;
            if (d == null) throw new MappingException(c + "：" + key + " 必须是对象。");
            return d;
        }

        /// <summary>Same rule as the loader: ASCII letters/digits/'_'/'-'/'.', 1–64 chars, no "..".</summary>
        internal static bool IsSafeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            foreach (char ch in id)
                if (!((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-' || ch == '.')) return false;
            return !id.Contains("..");
        }

        // ------------------------------------------------------------------ standalone export

        /// <summary>
        /// Canonical, indented V2 JSON holding only metadata, the custom fields the rule uses and items[0]
        /// (id, discipline, priority, match, mapping). Never contains sample values or file paths; re-parsed before returning.
        /// </summary>
        internal static bool TrySerializeStandaloneRule(GbtMappingRule rule, IEnumerable<GbtSemanticFieldDef> customFields,
            out string json, out string error)
        {
            json = null;
            error = null;
            if (rule == null) { error = "缺少映射规则。"; return false; }
            if (!IsSafeId(rule.Id)) { error = "规则 id“" + rule.Id + "”无效。"; return false; }
            if (rule.Match == null || (rule.Match.ExactNames.Count == 0 && rule.Match.Patterns.Count == 0 && rule.Match.AllTags.Count == 0))
            { error = "规则“" + rule.Id + "”缺少 match，独立规则必须能匹配块。"; return false; }
            if (rule.Priority < MinPriority || rule.Priority > MaxPriority) { error = "规则“" + rule.Id + "”的 priority 超出范围。"; return false; }

            var customs = new Dictionary<string, GbtSemanticFieldDef>(StringComparer.OrdinalIgnoreCase);
            if (customFields != null)
                foreach (GbtSemanticFieldDef f in customFields)
                    if (f != null && f.Key != null && !customs.ContainsKey(f.Key)) customs[f.Key] = f;
            List<string> keys = GbtSemanticFields.OrderKeys(rule.TagCandidates.Keys);
            var used = new List<GbtSemanticFieldDef>();
            foreach (string key in keys)
            {
                if (GbtSemanticFields.IsStandardKey(key)) continue;
                GbtSemanticFieldDef f;
                if (!GbtSemanticFields.IsValidCustomKey(key) || !customs.TryGetValue(key, out f))
                { error = "字段“" + key + "”既不是标准字段，也不是已声明的自定义字段，无法导出。"; return false; }
                used.Add(f);
            }

            var sb = new StringBuilder();
            sb.Append("{\n  \"mappingVersion\": 2,\n");
            sb.Append("  \"metadata\": {\n    \"generator\": \"GBTools ").Append(GbtStandardPack.CurrentPluginVersion.ToString(3)).Append("\"\n  },\n");
            sb.Append("  \"customFields\": [");
            for (int i = 0; i < used.Count; i++)
            {
                sb.Append(i == 0 ? "\n" : ",\n").Append("    { \"key\": ");
                Str(sb, used[i].Key);
                sb.Append(", \"label\": ");
                Str(sb, string.IsNullOrWhiteSpace(used[i].Label) ? used[i].Key : used[i].Label.Trim());
                sb.Append(" }");
            }
            sb.Append(used.Count > 0 ? "\n  ],\n" : "],\n");
            sb.Append("  \"items\": [\n    {\n      \"id\": ");
            Str(sb, rule.Id);
            sb.Append(",\n");
            if (!string.IsNullOrEmpty(rule.Discipline))
            {
                sb.Append("      \"discipline\": ");
                Str(sb, rule.Discipline);
                sb.Append(",\n");
            }
            sb.Append("      \"priority\": ").Append(rule.Priority.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("      \"match\": {");
            bool first = true;
            first = Selector(sb, "exactNames", rule.Match.ExactNames, first);
            first = Selector(sb, "patterns", rule.Match.Patterns, first);
            Selector(sb, "allTags", rule.Match.AllTags, first);
            sb.Append("\n      },\n      \"mapping\": {");
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                string canonical;
                if (!GbtSemanticFields.TryGetStandardKey(key, out canonical)) canonical = customs[key].Key;
                sb.Append(i == 0 ? "\n" : ",\n").Append("        ");
                Str(sb, canonical);
                sb.Append(": ");
                WriteArray(sb, rule.TagCandidates[key]);
            }
            sb.Append(keys.Count > 0 ? "\n      }\n" : "}\n");
            sb.Append("    }\n  ]\n}\n");

            string text = sb.ToString();
            GbtMappingCatalog check;
            string parseError;
            if (!TryParse(text, GbtMappingParseContext.Standalone, out check, out parseError))
            { error = "导出的规则未通过校验：" + parseError; return false; }
            json = text;
            return true;
        }

        private static bool Selector(StringBuilder sb, string name, IReadOnlyList<string> values, bool first)
        {
            if (values.Count == 0) return first;
            sb.Append(first ? "\n" : ",\n").Append("        \"").Append(name).Append("\": ");
            WriteArray(sb, values);
            return false;
        }

        private static void WriteArray(StringBuilder sb, IReadOnlyList<string> values)
        {
            sb.Append('[');
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                Str(sb, values[i]);
            }
            sb.Append(']');
        }

        private static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char ch in s ?? "")
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20 || ch == '\u2028' || ch == '\u2029')
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
