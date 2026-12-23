using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GbtTemplates.Tests
{
    /// <summary>
    /// V15-S1a: builds a valid standard pack in a fresh temp directory with real SHA-256 hashes.
    /// Tests mutate files/manifest fields and call <see cref="WriteManifest"/> (done automatically by the
    /// Write*/Add* helpers) or deliberately skip it (<see cref="Tamper"/>) to break integrity.
    /// JSON helpers accept single quotes for readability: <see cref="J"/> turns ' into ".
    /// </summary>
    internal sealed class GbtPackFixture : IDisposable
    {
        internal static readonly string[] CoreFiles = { "disciplines.json", "layers.json", "styles.json", "titleblocks.json", "checks.json" };
        private static readonly string[] ManifestOrder = { "schemaVersion", "id", "name", "version", "minPluginVersion", "defaultDiscipline", "disciplines", "files" };

        public static string J(string singleQuoted) { return singleQuoted.Replace('\'', '"'); }

        public static string Fields(string prefix)
        {
            var sb = new StringBuilder("[");
            for (int i = 1; i <= 12; i++) sb.Append(i > 1 ? "," : "").Append('"').Append(prefix).Append(i).Append('"');
            return sb.Append(']').ToString();
        }

        public static string Discipline(string name, string code, string extra = null)
        {
            return J("{'name':'" + name + "','code':'" + code + "','fields':") + Fields(name + "字段") +
                   J(",'decimals':2,'textFactor':1,'useSlashTicks':" + (name == "建筑" ? "true" : "false") + (extra ?? "") + "}");
        }

        public static string Layer(string name, string aci = "7", string linetype = "'Continuous'", string lw = "25", string plot = "true")
        {
            return J("{'name':'" + name + "','aci':" + aci + ",'linetype':" + linetype + ",'lineWeightHundredthsMm':" + lw + ",'isPlottable':" + plot + "}");
        }

        public static readonly string DefaultDisciplines = "{\"items\":[" + Discipline("机械", "JX") + "," + Discipline("建筑", "JZ") + "]}";

        public static readonly string DefaultLayers = "{\"common\":[" + Layer("STD-粗实线", "7", "'Continuous'", "50") + "," +
            Layer("STD-中心线", "1", "'center'", "25") + "],\"groups\":[{\"discipline\":\"建筑\",\"layers\":[" +
            Layer("STD-墙体", "7", "'Continuous'", "70") + "]}]}";

        public static readonly string DefaultStyles = J("{'text':{'fontMode':'TTF','ttfFontFile':'仿宋_GB2312.ttf','shxFontFile':'gbenor.shx','bigFontFile':'gbcbig.shx'}," +
            "'dimension':{'arrowScale':1,'tickScale':0.5}}");

        public static readonly string DefaultTitleBlocks = J("{'items':[]}");
        public static readonly string DefaultChecks = J("{'items':[{'id':'layer-standard','severity':'warning','enabled':true}]}");

        /// <summary>Raw JSON value overrides for manifest fields; a null value removes the field.</summary>
        public readonly Dictionary<string, string> ManifestOverrides = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Files listed in manifest.files (in order); hashes are computed from disk on WriteManifest.</summary>
        public readonly List<string> Declared = new List<string>(CoreFiles);

        /// <summary>Per-path hash overrides (raw string written into manifest).</summary>
        public readonly Dictionary<string, string> HashOverrides = new Dictionary<string, string>(StringComparer.Ordinal);

        public bool ManifestBom;
        public bool UppercaseHashes;

        public GbtPackFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "gbtpack-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            WriteRaw("disciplines.json", DefaultDisciplines);
            WriteRaw("layers.json", DefaultLayers);
            WriteRaw("styles.json", DefaultStyles);
            WriteRaw("titleblocks.json", DefaultTitleBlocks);
            WriteRaw("checks.json", DefaultChecks);
            WriteManifest();
        }

        public string Root { get; private set; }

        public string FullPath(string relative) { return Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)); }

        /// <summary>Writes a file (UTF-8, optional BOM) and refreshes the manifest hashes.</summary>
        public void WriteJson(string relative, string json, bool bom = false)
        {
            WriteRaw(relative, json, bom);
            WriteManifest();
        }

        /// <summary>Writes and declares a resource file (frames/, symbols/, thumbnails/).</summary>
        public void AddResource(string relative, byte[] content = null, bool declare = true)
        {
            WriteBytes(relative, content ?? Encoding.ASCII.GetBytes("resource:" + relative));
            if (declare && !Declared.Contains(relative)) Declared.Add(relative);
            WriteManifest();
        }

        /// <summary>Changes a file on disk without updating the manifest (integrity break).</summary>
        public void Tamper(string relative)
        {
            byte[] bytes = File.ReadAllBytes(FullPath(relative));
            var changed = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, changed, 0, bytes.Length);
            changed[bytes.Length] = (byte)' ';
            File.WriteAllBytes(FullPath(relative), changed);
        }

        public void SetManifestField(string key, string rawJson)
        {
            ManifestOverrides[key] = rawJson;
            WriteManifest();
        }

        public void WriteRawManifest(string json)
        {
            WriteBytes("manifest.json", new UTF8Encoding(false).GetBytes(json));
        }

        public string Hash(string relative)
        {
            return File.Exists(FullPath(relative)) ? GbtPackLoader.ComputeSha256(FullPath(relative)) : new string('0', 64);
        }

        public void WriteManifest()
        {
            var files = new StringBuilder("[");
            for (int i = 0; i < Declared.Count; i++)
            {
                string p = Declared[i];
                string sha;
                if (!HashOverrides.TryGetValue(p, out sha)) sha = Hash(p);
                if (UppercaseHashes) sha = sha.ToUpperInvariant();
                files.Append(i > 0 ? "," : "").Append("{\"path\":").Append(Quote(p)).Append(",\"sha256\":").Append(Quote(sha)).Append('}');
            }
            files.Append(']');

            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "schemaVersion", "1" },
                { "id", "\"acme.std-pack\"" },
                { "name", "\"某设计院机械建筑标准\"" },
                { "version", "\"1.0.0\"" },
                { "minPluginVersion", "\"1.5.0\"" },
                { "defaultDiscipline", "\"机械\"" },
                { "disciplines", "[\"机械\",\"建筑\"]" },
                { "files", files.ToString() },
            };

            var sb = new StringBuilder("{");
            bool first = true;
            var keys = new List<string>(ManifestOrder);
            foreach (string k in ManifestOverrides.Keys) if (!keys.Contains(k)) keys.Add(k);
            foreach (string k in keys)
            {
                string raw;
                if (!ManifestOverrides.TryGetValue(k, out raw)) raw = defaults[k];
                if (raw == null) continue;
                sb.Append(first ? "" : ",").Append(Quote(k)).Append(':').Append(raw);
                first = false;
            }
            sb.Append('}');
            WriteRaw("manifest.json", sb.ToString(), ManifestBom);
        }

        public static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private void WriteRaw(string relative, string text, bool bom = false)
        {
            byte[] body = new UTF8Encoding(false).GetBytes(text);
            if (bom)
            {
                var withBom = new byte[body.Length + 3];
                withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
                Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
                body = withBom;
            }
            WriteBytes(relative, body);
        }

        private void WriteBytes(string relative, byte[] bytes)
        {
            string full = FullPath(relative);
            string dir = Path.GetDirectoryName(full);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(full, bytes);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
