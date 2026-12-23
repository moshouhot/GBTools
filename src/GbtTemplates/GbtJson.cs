using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
#if NETFRAMEWORK
using System.Reflection;
using System.Web.Script.Serialization;
#else
using System.Text.Encodings.Web;
using System.Text.Json;
#endif

namespace GbtTemplates
{
    /// <summary>
    /// JSON persistence for settings/profiles. net8 uses System.Text.Json; net48 uses
    /// JavaScriptSerializer with the same property names/schema and unescaped CJK text.
    /// Null profile entries are always dropped on read.
    /// </summary>
    internal static class GbtJson
    {
        public static Dictionary<string, GbtSettings> DeserializeProfiles(string json)
        {
            var result = new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(json)) return result;
#if NETFRAMEWORK
            var map = CreateSerializer().DeserializeObject(json) as IDictionary<string, object>;
            if (map == null) return result;
            foreach (KeyValuePair<string, object> kv in map)
            {
                var obj = kv.Value as IDictionary<string, object>;
                if (kv.Key != null && obj != null) result[kv.Key] = MapSettings(obj);
            }
#else
            Dictionary<string, GbtSettings> raw = JsonSerializer.Deserialize<Dictionary<string, GbtSettings>>(json, Options);
            if (raw == null) return result;
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                foreach (KeyValuePair<string, GbtSettings> kv in raw)
                {
                    if (kv.Value == null) continue;
                    JsonElement element;
                    bool current = doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty(kv.Key, out element) && HasCurrentVersion(element);
                    result[kv.Key] = UpgradeIfLegacy(kv.Value, current);
                }
            }
#endif
            return result;
        }

        // GbtSettings.SettingsVersion defaults to the current version, so "legacy" is decided from the
        // raw JSON: only an explicit integer SettingsVersion >= current counts as a current file.
        private static GbtSettings UpgradeIfLegacy(GbtSettings s, bool current)
        {
            if (s != null && !current)
            {
                s.SettingsVersion = 1;
                GbtTitleBlockModel.SanitizeLegacyFields(s);
            }
            return s;
        }

        // ---- Strict readers (S3). Same semantics on net48 and net8: the root must be an object,
        // every non-null entry must be a settings object whose fields have the right JSON types.

        /// <summary>Strict profiles.json parse: null entries are dropped, anything else invalid fails the file.</summary>
        public static bool TryParseProfilesStrict(string json, out Dictionary<string, GbtSettings> profiles, out string error)
        {
            profiles = new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
            object root;
            List<KeyValuePair<string, object>> props;
            if (!TryParseRoot(json, out root, out props, out error)) return false;
            foreach (KeyValuePair<string, object> kv in props)
            {
                if (IsNull(kv.Value)) { profiles.Remove(kv.Key); continue; }
                GbtSettings s;
                if (!TryReadSettingsStrict(kv.Value, out s))
                {
                    profiles.Clear();
                    error = "方案“" + kv.Key + "”不是有效的设置对象。";
                    return false;
                }
                s.NormalizeForPersistence(); // R1-01: never rewrite another pack's discipline on load
                profiles[kv.Key] = s;
            }
            return true;
        }

        /// <summary>
        /// settings.json: v3 state object (integer StateVersion >= 3), or a legacy flat GbtSettings whose
        /// three slots all map to the (S2-sanitized) legacy settings.
        /// </summary>
        public static bool TryDeserializeState(string json, out GbtPersistedState state, out string error)
        {
            state = null;
            object root, versionNode;
            List<KeyValuePair<string, object>> props;
            if (!TryParseRoot(json, out root, out props, out error)) return false;

            if (!TryFindLast(props, "StateVersion", out versionNode))
            {
                // A legacy flat file has no v3 envelope keys and at least one real GbtSettings field;
                // anything else ({}, unknown keys, versionless envelopes) is corrupt, never migrated.
                bool hasSettingsKey = false;
                foreach (KeyValuePair<string, object> kv in props)
                {
                    if (StateSlotNames.Contains(kv.Key)) { error = "缺少 StateVersion 的状态文件无效。"; return false; }
                    if (SettingsPropertyNames.Contains(kv.Key)) hasSettingsKey = true;
                }
                if (!hasSettingsKey) { error = "旧版设置文件缺少有效设置字段。"; return false; }
                GbtSettings legacy;
                if (!TryReadSettingsStrict(root, out legacy)) { error = "旧版设置格式无效。"; return false; }
                legacy.Normalize();
                state = new GbtPersistedState
                {
                    LastUiSettings = legacy,
                    LastAppliedFrame = legacy.Clone(),
                    LastAppliedDimStyle = legacy.Clone(),
                };
                return true;
            }

            int version;
            if (!TryReadInt(versionNode, out version) || version < GbtPersistedState.CurrentStateVersion)
            {
                error = "StateVersion 无效。";
                return false;
            }
            GbtSettings ui, frame, dim;
            if (!TryReadSlot(props, "LastUiSettings", out ui, out error) ||
                !TryReadSlot(props, "LastAppliedFrame", out frame, out error) ||
                !TryReadSlot(props, "LastAppliedDimStyle", out dim, out error)) return false;
            state = new GbtPersistedState
            {
                StateVersion = version,
                LastUiSettings = ui ?? GbtSettings.CreateDefault(),
                LastAppliedFrame = frame,
                LastAppliedDimStyle = dim,
            };
            return true;
        }

        private static bool TryReadSlot(List<KeyValuePair<string, object>> props, string name, out GbtSettings settings, out string error)
        {
            settings = null;
            error = null;
            object node;
            if (!TryFindLast(props, name, out node) || IsNull(node)) return true;
            if (!TryReadSettingsStrict(node, out settings)) { error = name + " 不是有效的设置对象。"; return false; }
            settings.NormalizeForPersistence(); // R1-01: unrelated slots survive commits under another pack
            return true;
        }

        private static readonly HashSet<string> StateSlotNames = new HashSet<string>(
            new[] { "LastUiSettings", "LastAppliedFrame", "LastAppliedDimStyle" }, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SettingsPropertyNames = BuildSettingsPropertyNames();

        private static HashSet<string> BuildSettingsPropertyNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in typeof(GbtSettings).GetProperties())
            {
                if (prop.GetSetMethod() != null && prop.GetIndexParameters().Length == 0) names.Add(prop.Name);
            }
            return names;
        }

        // Case-insensitive like the settings reader; the last matching property wins.
        private static bool TryFindLast(List<KeyValuePair<string, object>> props, string name, out object node)
        {
            bool found = false;
            node = null;
            foreach (KeyValuePair<string, object> kv in props)
            {
                if (!string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                node = kv.Value;
                found = true;
            }
            return found;
        }

#if NETFRAMEWORK
        public static string SerializeState(GbtPersistedState state)
        {
            if (state == null) throw new ArgumentNullException("state");
            var map = new SortedDictionary<string, object>(StringComparer.Ordinal);
            map["LastAppliedDimStyle"] = ToOrdered(state.LastAppliedDimStyle);
            map["LastAppliedFrame"] = ToOrdered(state.LastAppliedFrame);
            map["LastUiSettings"] = ToOrdered(state.LastUiSettings);
            map["StateVersion"] = state.StateVersion;
            return Serialize(map);
        }

        // Raw nodes on net48 come from StrictJsonParser (RFC 8259, same acceptance as System.Text.Json):
        // StrictObject for objects, List<object>, string, bool, long, double, null.
        private static bool TryParseRoot(string json, out object root, out List<KeyValuePair<string, object>> props, out string error)
        {
            root = null;
            props = null;
            object value;
            if (!StrictJsonParser.TryParse(json ?? "", out value, out error)) { error = "JSON 解析失败：" + error; return false; }
            var obj = value as StrictObject;
            if (obj == null) { error = "JSON 根节点必须是对象。"; return false; }
            root = obj;
            props = obj.Props;
            return true;
        }
#endif

        // ---- V15-S1a: standard pack JSON. The strict RFC 8259 reader below is shared by both TFMs so
        // net48 and net8 accept/reject exactly the same documents; pack files additionally reject
        // duplicate property names (settings/profiles keep their historical last-wins behaviour).

        /// <summary>Strict UTF-8 (one optional leading BOM) to a pack JSON object; see <see cref="TryParsePackObject"/>.</summary>
        internal static bool TryParsePackBytes(byte[] bytes, out IDictionary<string, object> value, out string error)
        {
            value = null;
            if (bytes == null) { error = "JSON 文件为空。"; return false; }
            string text;
            try
            {
                // GetString keeps a BOM as U+FEFF; TryParsePackObject strips exactly one.
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (ArgumentException)
            {
                error = "JSON 文件不是有效的 UTF-8 编码。";
                return false;
            }
            return TryParsePackObject(text, out value, out error);
        }

        /// <summary>
        /// Pack JSON: root must be an object. Objects become Dictionary&lt;string, object&gt; (ordinal), arrays
        /// List&lt;object&gt;, strings string, true/false bool, integral numbers long (else double), null null.
        /// Duplicate property names (also differing only in case) fail the document.
        /// </summary>
        internal static bool TryParsePackObject(string json, out IDictionary<string, object> value, out string error)
        {
            value = null;
            object raw;
            json = json ?? "";
            if (json.Length > 0 && json[0] == '\uFEFF') json = json.Substring(1);
            if (!StrictJsonParser.TryParse(json, true, out raw, out error)) { error = "JSON 解析失败：" + error; return false; }
            var obj = raw as StrictObject;
            if (obj == null) { error = "JSON 根节点必须是对象。"; return false; }
            value = (IDictionary<string, object>)ToPlain(obj);
            error = null;
            return true;
        }

        private static object ToPlain(object node)
        {
            var obj = node as StrictObject;
            if (obj != null)
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in obj.Props) map.Add(kv.Key, ToPlain(kv.Value));
                return map;
            }
            var list = node as List<object>;
            if (list != null)
            {
                var copy = new List<object>(list.Count);
                foreach (object item in list) copy.Add(ToPlain(item));
                return copy;
            }
            return node;
        }

        /// <summary>JSON object: ordinal last-wins map plus the properties in document order (duplicates kept).</summary>
        private sealed class StrictObject : Dictionary<string, object>
        {
            public readonly List<KeyValuePair<string, object>> Props = new List<KeyValuePair<string, object>>();
            public StrictObject() : base(StringComparer.Ordinal) { }
        }

        /// <summary>Minimal strict RFC 8259 reader (no comments, trailing commas, single quotes or leading zeros).</summary>
        private sealed class StrictJsonParser
        {
            private const int MaxDepth = 64;
            private readonly string _s;
            private int _i;
            private int _depth;

            private readonly bool _rejectDuplicateKeys;

            private StrictJsonParser(string s, bool rejectDuplicateKeys) { _s = s; _rejectDuplicateKeys = rejectDuplicateKeys; }

            /// <summary>Settings/profiles mode: duplicate keys are kept (last wins in the map).</summary>
            public static bool TryParse(string json, out object value, out string error)
            {
                return TryParse(json, false, out value, out error);
            }

            public static bool TryParse(string json, bool rejectDuplicateKeys, out object value, out string error)
            {
                var p = new StrictJsonParser(json, rejectDuplicateKeys);
                value = null;
                error = null;
                try
                {
                    p.SkipWs();
                    value = p.ParseValue();
                    p.SkipWs();
                    if (p._i != p._s.Length) throw p.Fail("根值之后存在多余内容");
                    return true;
                }
                catch (FormatException ex)
                {
                    value = null;
                    error = ex.Message;
                    return false;
                }
            }

            private FormatException Fail(string what) { return new FormatException(what + "（位置 " + _i + "）。"); }

            private void SkipWs()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n') return;
                    _i++;
                }
            }

            private object ParseValue()
            {
                if (_i >= _s.Length) throw Fail("意外的结尾");
                char c = _s[_i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                if (Literal("true")) return true;
                if (Literal("false")) return false;
                if (Literal("null")) return null;
                throw Fail("无效的 JSON 值");
            }

            private bool Literal(string word)
            {
                if (_i + word.Length > _s.Length || string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) return false;
                _i += word.Length;
                return true;
            }

            private void Enter() { if (++_depth > MaxDepth) throw Fail("嵌套层级超过 " + MaxDepth); }

            private StrictObject ParseObject()
            {
                Enter();
                var obj = new StrictObject();
                _i++; // {
                SkipWs();
                if (_i < _s.Length && _s[_i] == '}') { _i++; _depth--; return obj; }
                HashSet<string> seen = _rejectDuplicateKeys ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
                while (true)
                {
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != '"') throw Fail("对象键必须是双引号字符串");
                    string key = ParseString();
                    if (seen != null && !seen.Add(key)) throw Fail("重复的属性名“" + key + "”");
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != ':') throw Fail("缺少冒号");
                    _i++;
                    SkipWs();
                    object v = ParseValue();
                    obj[key] = v;
                    obj.Props.Add(new KeyValuePair<string, object>(key, v));
                    SkipWs();
                    if (_i >= _s.Length) throw Fail("对象未结束");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; _depth--; return obj; }
                    throw Fail("对象中缺少逗号或右花括号");
                }
            }

            private List<object> ParseArray()
            {
                Enter();
                var list = new List<object>();
                _i++; // [
                SkipWs();
                if (_i < _s.Length && _s[_i] == ']') { _i++; _depth--; return list; }
                while (true)
                {
                    SkipWs();
                    list.Add(ParseValue());
                    SkipWs();
                    if (_i >= _s.Length) throw Fail("数组未结束");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; _depth--; return list; }
                    throw Fail("数组中缺少逗号或右方括号");
                }
            }

            private string ParseString()
            {
                _i++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (_i >= _s.Length) throw Fail("字符串未结束");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw Fail("字符串包含未转义的控制字符");
                    if (char.IsHighSurrogate(c))
                    {
                        if (_i >= _s.Length || !char.IsLowSurrogate(_s[_i])) throw Fail("无效的 UTF-16 代理项");
                        sb.Append(c).Append(_s[_i++]);
                        continue;
                    }
                    if (char.IsLowSurrogate(c)) throw Fail("无效的 UTF-16 代理项");
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_i >= _s.Length) throw Fail("字符串未结束");
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            char u = ReadHex4();
                            if (char.IsHighSurrogate(u))
                            {
                                if (_i + 1 >= _s.Length || _s[_i] != '\\' || _s[_i + 1] != 'u') throw Fail("无效的 UTF-16 代理项");
                                _i += 2;
                                char low = ReadHex4();
                                if (!char.IsLowSurrogate(low)) throw Fail("无效的 UTF-16 代理项");
                                sb.Append(u).Append(low);
                            }
                            else if (char.IsLowSurrogate(u)) throw Fail("无效的 UTF-16 代理项");
                            else sb.Append(u);
                            break;
                        default: throw Fail("无效的转义序列");
                    }
                }
            }

            private char ReadHex4()
            {
                if (_i + 4 > _s.Length) throw Fail("\\u 转义不完整");
                int code = 0;
                for (int k = 0; k < 4; k++)
                {
                    char h = _s[_i++];
                    int d = h >= '0' && h <= '9' ? h - '0' : h >= 'a' && h <= 'f' ? h - 'a' + 10 : h >= 'A' && h <= 'F' ? h - 'A' + 10 : -1;
                    if (d < 0) throw Fail("\\u 转义包含非十六进制字符");
                    code = code * 16 + d;
                }
                return (char)code;
            }

            private object ParseNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                if (_i >= _s.Length || !IsDigit(_s[_i])) throw Fail("无效的数字");
                if (_s[_i] == '0') _i++;
                else while (_i < _s.Length && IsDigit(_s[_i])) _i++;
                bool integral = true;
                if (_i < _s.Length && _s[_i] == '.')
                {
                    integral = false;
                    _i++;
                    if (_i >= _s.Length || !IsDigit(_s[_i])) throw Fail("小数点后缺少数字");
                    while (_i < _s.Length && IsDigit(_s[_i])) _i++;
                }
                if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    integral = false;
                    _i++;
                    if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    if (_i >= _s.Length || !IsDigit(_s[_i])) throw Fail("指数缺少数字");
                    while (_i < _s.Length && IsDigit(_s[_i])) _i++;
                }
                // A leading zero followed by more digits ("01") stops after "0" and fails as trailing content.
                string text = _s.Substring(start, _i - start);
                long l;
                if (integral && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) return l;
                double d;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ||
                    double.IsInfinity(d) || double.IsNaN(d)) throw Fail("数字超出范围");
                return d;
            }

            private static bool IsDigit(char c) { return c >= '0' && c <= '9'; }
        }

#if NETFRAMEWORK
        private static bool IsNull(object node) { return node == null; }

        private static bool TryReadInt(object node, out int value)
        {
            value = 0;
            if (node is int) { value = (int)node; return true; }
            if (!(node is long)) return false;
            long l = (long)node;
            if (l < int.MinValue || l > int.MaxValue) return false;
            value = (int)l;
            return true;
        }

        // Rejects every value System.Text.Json would reject for GbtSettings, then maps as usual.
        private static bool TryReadSettingsStrict(object node, out GbtSettings settings)
        {
            settings = null;
            var obj = node as StrictObject;
            if (obj == null) return false;
            // Case-insensitive, last property wins (System.Text.Json with PropertyNameCaseInsensitive).
            var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> kv in obj.Props) map[kv.Key] = kv.Value;
            foreach (PropertyInfo prop in typeof(GbtSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                object raw, value;
                if (!prop.CanWrite || !TryGetValue(map, prop.Name, out raw)) continue;
                if (!TryConvert(raw, prop.PropertyType, out value)) return false;
                if (prop.PropertyType == typeof(int) && !(raw is int || raw is long)) return false;
                if (prop.PropertyType == typeof(Dictionary<string, string>) && !IsStringMap(raw)) return false;
                if (prop.PropertyType == typeof(Dictionary<string, Dictionary<string, string>>) && raw != null)
                {
                    foreach (KeyValuePair<string, object> kv in (IDictionary<string, object>)raw)
                        if (!IsStringMap(kv.Value)) return false;
                }
            }
            settings = MapSettings(map);
            return true;
        }

        private static bool IsStringMap(object raw)
        {
            if (raw == null) return true;
            var src = raw as IDictionary<string, object>;
            if (src == null) return false;
            foreach (KeyValuePair<string, object> kv in src)
                if (kv.Value != null && !(kv.Value is string)) return false;
            return true;
        }

        public static string SerializeSettings(GbtSettings settings) { return Serialize(ToOrdered(settings)); }

        public static string SerializeProfiles(Dictionary<string, GbtSettings> profiles)
        {
            var map = new SortedDictionary<string, object>(StringComparer.Ordinal);
            if (profiles != null)
                foreach (KeyValuePair<string, GbtSettings> kv in profiles) map[kv.Key] = ToOrdered(kv.Value);
            return Serialize(map);
        }

        // Reflection property order is not guaranteed on net48, so emit keys in ordinal-sorted order
        // (Fields too) to keep the output deterministic.
        private static SortedDictionary<string, object> ToOrdered(GbtSettings settings)
        {
            if (settings == null) return null;
            var map = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (PropertyInfo prop in typeof(GbtSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length != 0) continue;
                object value = prop.GetValue(settings, null);
                var fields = value as Dictionary<string, string>;
                if (fields != null) value = new SortedDictionary<string, string>(fields, StringComparer.Ordinal);
                var nested = value as Dictionary<string, Dictionary<string, string>>;
                if (nested != null)
                {
                    var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, Dictionary<string, string>> kv in nested)
                        sorted[kv.Key] = kv.Value == null ? null : new SortedDictionary<string, string>(kv.Value, StringComparer.Ordinal);
                    value = sorted;
                }
                map[prop.Name] = value;
            }
            return map;
        }

        public static GbtSettings DeserializeSettings(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var map = CreateSerializer().DeserializeObject(json) as IDictionary<string, object>;
            return map == null ? null : MapSettings(map);
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        private static string Serialize(object value)
        {
            return UnescapeNonAscii(CreateSerializer().Serialize(value));
        }

        // Turns \uXXXX escapes of non-ASCII BMP characters back into literal characters
        // (matching System.Text.Json UnsafeRelaxedJsonEscaping); other escapes are kept.
        private static string UnescapeNonAscii(string json)
        {
            var sb = new StringBuilder(json.Length);
            int i = 0;
            while (i < json.Length)
            {
                char c = json[i];
                if (c != '\\' || i + 1 >= json.Length) { sb.Append(c); i++; continue; }
                int code;
                if (json[i + 1] == 'u' && i + 5 < json.Length &&
                    int.TryParse(json.Substring(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code) &&
                    code >= 0x80 && (code < 0xD800 || code > 0xDFFF))
                {
                    sb.Append((char)code);
                    i += 6;
                }
                else
                {
                    sb.Append(c).Append(json[i + 1]);
                    i += 2;
                }
            }
            return sb.ToString();
        }

        private static GbtSettings MapSettings(IDictionary<string, object> map)
        {
            var s = new GbtSettings();
            foreach (PropertyInfo prop in typeof(GbtSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                object raw, value;
                if (!prop.CanWrite || !TryGetValue(map, prop.Name, out raw)) continue;
                if (TryConvert(raw, prop.PropertyType, out value)) prop.SetValue(s, value, null);
            }
            object rawVersion, version;
            bool current = TryGetValue(map, "SettingsVersion", out rawVersion) &&
                TryConvert(rawVersion, typeof(int), out version) && (int)version >= GbtSettings.CurrentSettingsVersion;
            return UpgradeIfLegacy(s, current);
        }

        private static bool TryGetValue(IDictionary<string, object> map, string name, out object value)
        {
            if (map.TryGetValue(name, out value)) return true;
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) { value = kv.Value; return true; }
            }
            value = null;
            return false;
        }

        // Mirrors System.Text.Json semantics; a mismatched field keeps its default instead of failing the file.
        private static bool TryConvert(object raw, Type type, out object value)
        {
            value = null;
            if (type == typeof(string))
            {
                value = raw as string;
                return raw == null || value != null;
            }
            if (type == typeof(bool))
            {
                if (!(raw is bool)) return false;
                value = raw;
                return true;
            }
            bool numeric = raw is int || raw is long || raw is decimal || raw is double;
            if (type == typeof(double))
            {
                if (!numeric) return false;
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return true;
            }
            if (type == typeof(int))
            {
                if (!numeric) return false;
                double d = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (d != Math.Floor(d) || d < int.MinValue || d > int.MaxValue) return false;
                value = (int)d;
                return true;
            }
            if (type == typeof(Dictionary<string, string>))
            {
                if (raw == null) return true;
                var src = raw as IDictionary<string, object>;
                if (src == null) return false;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in src)
                {
                    if (kv.Value == null || kv.Value is string) dict[kv.Key] = (string)kv.Value;
                }
                value = dict;
                return true;
            }
            if (type == typeof(Dictionary<string, Dictionary<string, string>>))
            {
                if (raw == null) return true;
                var src = raw as IDictionary<string, object>;
                if (src == null) return false;
                var dict = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in src)
                {
                    object inner;
                    if (kv.Value != null && TryConvert(kv.Value, typeof(Dictionary<string, string>), out inner))
                        dict[kv.Key] = (Dictionary<string, string>)inner;
                }
                value = dict;
                return true;
            }
            return false;
        }
#else
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNameCaseInsensitive = true,
        };

        public static string SerializeSettings(GbtSettings settings)
        {
            return JsonSerializer.Serialize(settings, Options);
        }

        public static string SerializeProfiles(Dictionary<string, GbtSettings> profiles)
        {
            return JsonSerializer.Serialize(profiles ?? new Dictionary<string, GbtSettings>(StringComparer.Ordinal), Options);
        }

        public static GbtSettings DeserializeSettings(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            GbtSettings s = JsonSerializer.Deserialize<GbtSettings>(json, Options);
            if (s == null) return null;
            using (JsonDocument doc = JsonDocument.Parse(json))
                return UpgradeIfLegacy(s, HasCurrentVersion(doc.RootElement));
        }

        // Case-insensitive like Options; the last matching property wins, as in the serializer.
        private static bool HasCurrentVersion(JsonElement obj)
        {
            if (obj.ValueKind != JsonValueKind.Object) return false;
            bool current = false;
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (!string.Equals(p.Name, "SettingsVersion", StringComparison.OrdinalIgnoreCase)) continue;
                int v;
                current = p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out v) &&
                    v >= GbtSettings.CurrentSettingsVersion;
            }
            return current;
        }

        public static string SerializeState(GbtPersistedState state)
        {
            if (state == null) throw new ArgumentNullException("state");
            return JsonSerializer.Serialize(state, Options);
        }

        // Raw nodes on net8 are boxed JsonElements cloned out of the (disposed) document.
        private static bool TryParseRoot(string json, out object root, out List<KeyValuePair<string, object>> props, out string error)
        {
            root = null;
            props = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "JSON 根节点必须是对象。"; return false; }
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) { error = "JSON 根节点必须是对象。"; return false; }
                    JsonElement clone = doc.RootElement.Clone();
                    root = clone;
                    props = new List<KeyValuePair<string, object>>();
                    foreach (JsonProperty p in clone.EnumerateObject())
                        props.Add(new KeyValuePair<string, object>(p.Name, p.Value));
                }
            }
            catch (Exception ex) { error = "JSON 解析失败：" + ex.Message; return false; }
            return true;
        }

        private static bool IsNull(object node) { return ((JsonElement)node).ValueKind == JsonValueKind.Null; }

        private static bool TryReadInt(object node, out int value)
        {
            value = 0;
            var e = (JsonElement)node;
            return e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value);
        }

        private static bool TryReadSettingsStrict(object node, out GbtSettings settings)
        {
            settings = null;
            var e = (JsonElement)node;
            if (e.ValueKind != JsonValueKind.Object) return false;
            try { settings = JsonSerializer.Deserialize<GbtSettings>(e.GetRawText(), Options); }
            catch (Exception) { return false; }
            if (settings == null) return false;
            settings = UpgradeIfLegacy(settings, HasCurrentVersion(e));
            return true;
        }
#endif
    }
}
