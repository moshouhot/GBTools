using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using GbtTemplates;

[assembly: InternalsVisibleTo("GBToolsPackStudio.Tests")]

namespace GBToolsPackStudio
{
    /// <summary>One stable, locatable diagnostic (file / sheet!cell / field). Codes and messages are English.</summary>
    internal sealed class StudioDiagnostic
    {
        public const string Error = "error";
        public const string Warning = "warning";

        public string Code { get; set; }
        public string Severity { get; set; }
        public string File { get; set; }
        public string Sheet { get; set; }
        public string Cell { get; set; }
        public string Field { get; set; }
        public string Message { get; set; }

        public static StudioDiagnostic NewError(string code, string file, string field, string message)
            => new StudioDiagnostic { Code = code, Severity = Error, File = file, Field = field, Message = message };

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["code"] = Code, ["severity"] = Severity, ["file"] = File, ["sheet"] = Sheet,
            ["cell"] = Cell, ["field"] = Field, ["message"] = Message,
        };
    }

    /// <summary>The single JSON result object every studio CLI command writes to stdout.</summary>
    internal sealed class StudioResult
    {
        public bool Ok { get; set; }
        public string Command { get; set; }
        public string PackId { get; set; }
        public string Version { get; set; }
        public string OutputDirectory { get; set; }
        public string ArchivePath { get; set; }
        public int FileCount { get; set; }
        public List<StudioDiagnostic> Errors { get; } = new List<StudioDiagnostic>();
        public List<StudioDiagnostic> Warnings { get; } = new List<StudioDiagnostic>();
        public Dictionary<string, object> Data { get; } = new Dictionary<string, object>(StringComparer.Ordinal);

        public static StudioResult Fail(string command, string code, string message)
        {
            var r = new StudioResult { Ok = false, Command = command };
            r.Errors.Add(StudioDiagnostic.NewError(code, null, null, message));
            return r;
        }

        public Dictionary<string, object> ToJson()
        {
            var errors = new List<object>();
            foreach (StudioDiagnostic d in Errors) errors.Add(d.ToJson());
            var warnings = new List<object>();
            foreach (StudioDiagnostic d in Warnings) warnings.Add(d.ToJson());
            var json = new Dictionary<string, object>
            {
                ["ok"] = Ok, ["command"] = Command, ["packId"] = PackId, ["version"] = Version,
                ["outputDirectory"] = OutputDirectory, ["archivePath"] = ArchivePath, ["fileCount"] = FileCount,
                ["errors"] = errors, ["warnings"] = warnings,
            };
            if (Data.Count > 0) json["data"] = Data;
            return json;
        }
    }

    /// <summary>Editing-source project.json (never part of a release pack). projectVersion is independent of the runtime schemaVersion.</summary>
    internal sealed class PackProjectMetadata
    {
        public const string FileName = "project.json";
        public const int CurrentProjectVersion = 1;
        internal const int MaxFileBytes = 64 * 1024;
        internal const int MaxNameLength = 128;

        private static readonly string[] KnownFields = { "projectVersion", "id", "name", "version", "minPluginVersion", "defaultDiscipline" };

        public int ProjectVersion { get; set; } = CurrentProjectVersion;
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string MinPluginVersion { get; set; }
        public string DefaultDiscipline { get; set; }

        /// <summary>Semantic validation shared by load and save. Returns an empty list when valid.</summary>
        public static List<StudioDiagnostic> ValidateMetadata(PackProjectMetadata m)
        {
            var errors = new List<StudioDiagnostic>();
            if (m == null) { errors.Add(Err("project_missing", null, "Project metadata is missing.")); return errors; }
            if (m.ProjectVersion != CurrentProjectVersion)
                errors.Add(Err("project_version_unsupported", "projectVersion", "projectVersion must be " + CurrentProjectVersion + "."));
            if (string.Equals(m.Id, GbtStandardPack.BuiltinId, StringComparison.Ordinal))
                errors.Add(Err("pack_id_reserved", "id", "Pack id '" + GbtStandardPack.BuiltinId + "' is reserved for the built-in pack."));
            else if (!GbtPackLoader.IsValidPackId(m.Id))
                errors.Add(Err("pack_id_invalid", "id", "Pack id must be 1-64 lowercase letters, digits, '.', '_' or '-', start with a letter or digit, and must not contain '..' or a device name."));
            string name = m.Name == null ? "" : m.Name.Trim();
            if (name.Length == 0 || name.Length > MaxNameLength)
                errors.Add(Err("name_invalid", "name", "name must be non-empty and at most " + MaxNameLength + " characters."));
            if (!TryParseVersion(m.Version, out _))
                errors.Add(Err("version_invalid", "version", "version must be major.minor.patch (non-negative integers, no leading zeros)."));
            Version minPlugin;
            if (!TryParseVersion(m.MinPluginVersion, out minPlugin))
                errors.Add(Err("min_plugin_version_invalid", "minPluginVersion", "minPluginVersion must be major.minor.patch (non-negative integers, no leading zeros)."));
            else if (minPlugin > GbtStandardPack.CurrentPluginVersion)
                errors.Add(Err("min_plugin_version_too_high", "minPluginVersion", "minPluginVersion " + minPlugin + " is newer than the current plugin version " + GbtStandardPack.CurrentPluginVersion + "."));
            string discError;
            if (!GbtPackLoader.IsValidDisciplineName(m.DefaultDiscipline, out discError))
                errors.Add(Err("default_discipline_invalid", "defaultDiscipline", "defaultDiscipline is not a valid discipline name."));
            return errors;
        }

        /// <summary>Same strict format as GbtPackLoader: exactly three non-negative integer parts, no leading zeros.</summary>
        internal static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('.');
            if (parts.Length != 3) return false;
            foreach (string p in parts)
            {
                if (p.Length == 0 || p.Length > 9 || (p.Length > 1 && p[0] == '0')) return false;
                foreach (char c in p) if (c < '0' || c > '9') return false;
            }
            Version v;
            if (!System.Version.TryParse(text, out v)) return false;
            version = v;
            return true;
        }

        /// <summary>Strict, fail-closed parse of project.json bytes (UTF-8, duplicate/unknown keys rejected).</summary>
        public static bool TryParseMetadata(byte[] bytes, out PackProjectMetadata metadata, out List<StudioDiagnostic> errors)
        {
            metadata = null;
            errors = new List<StudioDiagnostic>();
            if (bytes != null && bytes.Length > MaxFileBytes)
            {
                errors.Add(Err("project_json_too_large", null, FileName + " exceeds " + MaxFileBytes + " bytes."));
                return false;
            }
            IDictionary<string, object> o;
            string parseError;
            if (!GbtJson.TryParsePackBytes(bytes, out o, out parseError))
            {
                errors.Add(Err("project_json_invalid", null, FileName + " is not a valid JSON object."));
                return false;
            }
            foreach (string key in o.Keys)
                if (Array.IndexOf(KnownFields, key) < 0)
                    errors.Add(Err("field_unknown", key, "Unknown field '" + key + "'."));

            var m = new PackProjectMetadata();
            object pv;
            if (!o.TryGetValue("projectVersion", out pv)) errors.Add(Err("field_missing", "projectVersion", "Missing field 'projectVersion'."));
            else if (!(pv is long)) errors.Add(Err("field_type", "projectVersion", "projectVersion must be an integer."));
            else m.ProjectVersion = (long)pv == CurrentProjectVersion ? CurrentProjectVersion : -1;

            m.Id = ReadString(o, "id", errors);
            m.Name = ReadString(o, "name", errors);
            m.Version = ReadString(o, "version", errors);
            m.MinPluginVersion = ReadString(o, "minPluginVersion", errors);
            m.DefaultDiscipline = ReadString(o, "defaultDiscipline", errors);
            if (errors.Count > 0) return false;

            errors.AddRange(ValidateMetadata(m));
            if (errors.Count > 0) return false;
            metadata = m;
            return true;
        }

        /// <summary>Loads &lt;projectRoot&gt;\project.json. Any I/O, format or validation problem fails closed.</summary>
        public static bool TryLoadMetadata(string projectRoot, out PackProjectMetadata metadata, out List<StudioDiagnostic> errors)
        {
            metadata = null;
            byte[] bytes;
            try
            {
                string path = Path.Combine(Path.GetFullPath(projectRoot), FileName);
                if (!System.IO.File.Exists(path))
                {
                    errors = new List<StudioDiagnostic> { Err("project_json_missing", null, FileName + " was not found in the project directory.") };
                    return false;
                }
                if (new FileInfo(path).Length > MaxFileBytes)
                {
                    errors = new List<StudioDiagnostic> { Err("project_json_too_large", null, FileName + " exceeds " + MaxFileBytes + " bytes.") };
                    return false;
                }
                bytes = System.IO.File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                errors = new List<StudioDiagnostic> { Err("project_json_unreadable", null, FileName + " could not be read: " + ex.Message) };
                return false;
            }
            return TryParseMetadata(bytes, out metadata, out errors);
        }

        /// <summary>Validates, then writes project.json as UTF-8 (no BOM) via a temp file. Throws InvalidDataException when invalid.</summary>
        public static void SaveMetadata(string projectRoot, PackProjectMetadata metadata)
        {
            List<StudioDiagnostic> errors = ValidateMetadata(metadata);
            if (errors.Count > 0) throw new InvalidDataException(errors[0].Code + ": " + errors[0].Message);
            string root = Path.GetFullPath(projectRoot);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, FileName);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                System.IO.File.WriteAllBytes(temp, new UTF8Encoding(false).GetBytes(Serialize(metadata)));
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temp, path, null);
                else System.IO.File.Move(temp, path);
            }
            finally
            {
                if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp);
            }
        }

        internal static string Serialize(PackProjectMetadata m)
        {
            var ordered = new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("projectVersion", m.ProjectVersion),
                new KeyValuePair<string, object>("id", m.Id),
                new KeyValuePair<string, object>("name", m.Name),
                new KeyValuePair<string, object>("version", m.Version),
                new KeyValuePair<string, object>("minPluginVersion", m.MinPluginVersion),
                new KeyValuePair<string, object>("defaultDiscipline", m.DefaultDiscipline),
            };
            return StudioJson.Serialize(ordered, true) + "\n";
        }

        private static string ReadString(IDictionary<string, object> o, string key, List<StudioDiagnostic> errors)
        {
            object v;
            if (!o.TryGetValue(key, out v)) { errors.Add(Err("field_missing", key, "Missing field '" + key + "'.")); return null; }
            string s = v as string;
            if (s == null) errors.Add(Err("field_type", key, "Field '" + key + "' must be a string."));
            return s;
        }

        private static StudioDiagnostic Err(string code, string field, string message)
            => StudioDiagnostic.NewError(code, FileName, field, message);
    }

    /// <summary>Minimal deterministic JSON writer (raw UTF-8 text, no \u escaping of CJK). Objects keep insertion order.</summary>
    internal static class StudioJson
    {
        public static string Serialize(object value, bool indented = false)
        {
            var sb = new StringBuilder();
            Write(sb, value, indented, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v, bool indent, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case double d: sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture)); return;
                case IEnumerable<KeyValuePair<string, object>> obj:
                {
                    sb.Append('{');
                    bool first = true;
                    foreach (KeyValuePair<string, object> kv in obj)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, depth + 1);
                        WriteString(sb, kv.Key);
                        sb.Append(indent ? ": " : ":");
                        Write(sb, kv.Value, indent, depth + 1);
                    }
                    if (!first) NewLine(sb, indent, depth);
                    sb.Append('}');
                    return;
                }
                case IEnumerable list:
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (object item in list)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, depth + 1);
                        Write(sb, item, indent, depth + 1);
                    }
                    if (!first) NewLine(sb, indent, depth);
                    sb.Append(']');
                    return;
                }
                default: WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
        }

        private static void NewLine(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append('\n').Append(' ', depth * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
