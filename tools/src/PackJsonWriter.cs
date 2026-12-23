using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GbtTemplates;

namespace GBToolsPackStudio
{
    /// <summary>
    /// Deterministic builders for the runtime pack JSON files. Output is indented, UTF-8 without BOM, raw CJK,
    /// '\n' line endings and a trailing newline. Objects keep the documented key order.
    /// </summary>
    internal static class PackJsonWriter
    {
        public const int ManifestSchemaVersion = 1;
        public static readonly string Generator = "GBTools Pack Studio " + CommandLine.StudioVersion;

        private static KeyValuePair<string, object> P(string key, object value) => new KeyValuePair<string, object>(key, value);

        private static string Text(object value) => StudioJson.Serialize(value, true) + "\n";

        /// <summary>disciplines.json. papers / framePapers / scales are written on every discipline when non-null.</summary>
        public static string Disciplines(IEnumerable<DisciplineSpec> disciplines, IEnumerable<string> papers,
            IEnumerable<string> framePapers, IEnumerable<double> scales)
        {
            var items = new List<object>();
            foreach (DisciplineSpec d in disciplines)
            {
                var o = new List<KeyValuePair<string, object>>
                {
                    P("name", d.Name), P("code", d.Code), P("fields", new List<string>(d.Fields)),
                    P("decimals", d.Decimals), P("textFactor", d.TextFactor), P("useSlashTicks", d.UseSlashTicks),
                };
                if (papers != null) o.Add(P("papers", new List<string>(papers)));
                if (framePapers != null) o.Add(P("framePapers", new List<string>(framePapers)));
                if (scales != null) o.Add(P("recommendedScales", new List<double>(scales)));
                items.Add(o);
            }
            return Text(new[] { P("items", items) });
        }

        /// <summary>layers.json: common[] then groups[] ({discipline, layers}) in the given order.</summary>
        public static string Layers(IEnumerable<GbtLayerSpec> common, IEnumerable<KeyValuePair<string, List<GbtLayerSpec>>> groups)
        {
            var groupList = new List<object>();
            if (groups != null)
                foreach (KeyValuePair<string, List<GbtLayerSpec>> g in groups)
                    groupList.Add(new[] { P("discipline", g.Key), P("layers", LayerList(g.Value)) });
            return Text(new[] { P("common", LayerList(common)), P("groups", groupList) });
        }

        private static List<object> LayerList(IEnumerable<GbtLayerSpec> layers)
        {
            var list = new List<object>();
            foreach (GbtLayerSpec l in layers)
                list.Add(new[]
                {
                    P("name", l.Name), P("aci", (int)l.Aci), P("linetype", l.Linetype),
                    P("lineWeightHundredthsMm", l.LineWeightHundredthsMm), P("isPlottable", l.IsPlottable),
                });
            return list;
        }

        /// <summary>styles.json: text, plus dimension when any override is set. Dim-text alignment is never written as true.</summary>
        public static string Styles(GbtPackTextStyleSpec text, GbtPackDimStyleSpec dimension)
        {
            var root = new List<KeyValuePair<string, object>>
            {
                P("text", new[]
                {
                    P("fontMode", text.FontMode), P("ttfFontFile", text.TtfFontFile),
                    P("shxFontFile", text.ShxFontFile), P("bigFontFile", text.BigFontFile ?? ""),
                }),
            };
            if (dimension != null)
            {
                var dim = new List<KeyValuePair<string, object>>();
                AddIf(dim, "textHeightScale", dimension.TextHeightScale);
                AddIf(dim, "arrowScale", dimension.ArrowScale);
                AddIf(dim, "dimexeScale", dimension.DimexeScale);
                AddIf(dim, "dimexoScale", dimension.DimexoScale);
                AddIf(dim, "dimgapScale", dimension.DimgapScale);
                AddIf(dim, "tickScale", dimension.TickScale);
                if (dimension.Decimals.HasValue) dim.Add(P("decimals", dimension.Decimals.Value));
                if (dim.Count > 0) root.Add(P("dimension", dim));
            }
            return Text(root);
        }

        private static void AddIf(List<KeyValuePair<string, object>> o, string key, double? value)
        {
            if (value.HasValue) o.Add(P(key, value.Value));
        }

        /// <summary>Clean titleblocks.json V2 skeleton.</summary>
        public static string TitleBlocksV2() => Text(new[]
        {
            P("mappingVersion", 2), P("metadata", new[] { P("generator", Generator) }),
            P("customFields", new List<object>()), P("items", new List<object>()), P("symbols", new List<object>()),
        });

        public static string Checks() => Text(new[] { P("items", new List<object>()) });

        /// <summary>manifest.json. <paramref name="files"/> maps '/'-relative path → lowercase SHA-256; written sorted ordinally.</summary>
        public static string Manifest(PackProjectMetadata m, IEnumerable<string> disciplines, IDictionary<string, string> files)
        {
            var paths = new List<string>(files.Keys);
            paths.Sort(StringComparer.Ordinal);
            var fileList = new List<object>();
            foreach (string p in paths)
            {
                if (string.Equals(p, GbtPackLoader.ManifestFileName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("manifest.json must not list itself.");
                fileList.Add(new[] { P("path", p), P("sha256", files[p]) });
            }
            return Text(new[]
            {
                P("schemaVersion", ManifestSchemaVersion), P("id", m.Id), P("name", m.Name.Trim()), P("version", m.Version),
                P("minPluginVersion", m.MinPluginVersion), P("defaultDiscipline", m.DefaultDiscipline),
                P("disciplines", new List<string>(disciplines)), P("files", fileList),
            });
        }

        /// <summary>Writes UTF-8 (no BOM), flushed to disk. Never overwrites an existing file.</summary>
        public static void WriteFile(string path, string content)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }
    }
}
