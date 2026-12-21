using System;
using System.Collections.Generic;
#if NETFRAMEWORK
using System.Globalization;
using System.Reflection;
using System.Text;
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

#if NETFRAMEWORK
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
#endif
    }
}
