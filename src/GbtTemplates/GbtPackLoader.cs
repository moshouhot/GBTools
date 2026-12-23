using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S1a: fail-closed loader for an extracted standard pack directory. Every declared file is
    /// size-capped and SHA-256 verified over its raw bytes before any JSON is parsed; any violation
    /// yields false, a null pack and a non-empty error. Pure BCL, identical on net48 and net8.
    /// </summary>
    internal static class GbtPackLoader
    {
        internal const string ManifestFileName = "manifest.json";
        internal const int MaxFiles = 512;
        internal const long MaxJsonBytes = 4L * 1024 * 1024;
        internal const long MaxResourceBytes = 64L * 1024 * 1024;
        internal const long MaxTotalBytes = 256L * 1024 * 1024;
        private const int MaxPathLength = 240;

        internal static readonly string[] CoreFiles = { "disciplines.json", "layers.json", "styles.json", "titleblocks.json", "checks.json" };
        private static readonly string[] ResourceDirs = { "frames/", "symbols/", "thumbnails/" };
        private static readonly string[] ResourceExtensions = { ".dwg", ".png" };
        private static readonly int[] LineWeights = { 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211 };
        private static readonly string[] Linetypes = { GbtLayerCatalog.Continuous, GbtLayerCatalog.Center, GbtLayerCatalog.Dashed };
        private static readonly string[] Severities = { "error", "warning", "info" };
        private static readonly string[] DeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        private sealed class PackException : Exception
        {
            public PackException(string message) : base(message) { }
        }

        // ------------------------------------------------------------------ public entry points

        public static bool TryReadManifest(string root, Version pluginVersion, out GbtPackManifest manifest, out string error)
        {
            manifest = null;
            error = null;
            try
            {
                string rootFull = NormalizeRoot(root);
                long total = 0;
                byte[] bytes = ReadCapped(rootFull, ManifestFileName, MaxJsonBytes, ref total);
                manifest = ParseManifest(ParseJson(ManifestFileName, bytes), pluginVersion ?? GbtStandardPack.CurrentPluginVersion);
                return true;
            }
            catch (PackException ex) { return Fail(ex.Message, out manifest, out error); }
            catch (Exception ex) when (IsIoError(ex)) { return Fail("读取标准包失败：" + ex.Message, out manifest, out error); }
        }

        public static bool TryLoad(string root, Version pluginVersion, out GbtStandardPack pack, out string error)
        {
            pack = null;
            error = null;
            try
            {
                pack = Load(root, pluginVersion ?? GbtStandardPack.CurrentPluginVersion);
                return true;
            }
            catch (PackException ex) { return Fail(ex.Message, out pack, out error); }
            catch (Exception ex) when (IsIoError(ex)) { return Fail("读取标准包失败：" + ex.Message, out pack, out error); }
        }

        /// <summary>
        /// Resolves a manifest-style relative path ('/' separators only) strictly inside <paramref name="root"/>,
        /// rejecting rooted/drive/UNC paths, '\\', ':', empty/'.'/'..' segments, trailing dots or spaces,
        /// device names, and reparse points on intermediate directories or the target. Existence is not required.
        /// </summary>
        public static bool TryResolveFile(string root, string relativePath, out string fullPath, out string error)
        {
            fullPath = null;
            error = null;
            try
            {
                fullPath = Resolve(NormalizeRoot(root), relativePath);
                return true;
            }
            catch (PackException ex) { return Fail(ex.Message, out fullPath, out error); }
            catch (Exception ex) when (IsIoError(ex)) { return Fail("路径无效：" + ex.Message, out fullPath, out error); }
        }

        /// <summary>
        /// V15-S1b: parses and validates manifest.json from already-read raw bytes (the caller keeps the exact
        /// bytes and their SHA-256). Same rules as <see cref="TryReadManifest"/>.
        /// </summary>
        internal static bool TryParseManifestBytes(byte[] bytes, Version pluginVersion, out GbtPackManifest manifest, out string error)
        {
            manifest = null;
            error = null;
            try
            {
                if (bytes == null) throw new PackException("缺少文件：" + ManifestFileName);
                if (bytes.LongLength > MaxJsonBytes) throw new PackException(ManifestFileName + "：文件超过大小上限（" + MaxJsonBytes + " 字节）。");
                manifest = ParseManifest(ParseJson(ManifestFileName, bytes), pluginVersion ?? GbtStandardPack.CurrentPluginVersion);
                return true;
            }
            catch (PackException ex) { return Fail(ex.Message, out manifest, out error); }
        }

        /// <summary>V15-S1b: lowercase hex SHA-256 of an in-memory byte array.</summary>
        internal static string ComputeSha256(byte[] bytes)
        {
            return Sha256Hex(bytes ?? new byte[0]);
        }

        /// <summary>Lowercase hex SHA-256 of the raw file bytes.</summary>
        public static string ComputeSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return ToHex(sha.ComputeHash(fs));
        }

        // ------------------------------------------------------------------ load pipeline

        private static GbtStandardPack Load(string root, Version pluginVersion)
        {
            string rootFull = NormalizeRoot(root);
            long total = 0;
            GbtPackManifest manifest = ParseManifest(ParseJson(ManifestFileName, ReadCapped(rootFull, ManifestFileName, MaxJsonBytes, ref total)), pluginVersion);

            // 1) Integrity first: every declared file must exist, respect the caps and match its hash.
            var core = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (GbtPackFile f in manifest.Files)
            {
                declared.Add(f.Path);
                bool isCore = Array.IndexOf(CoreFiles, f.Path) >= 0;
                string actual;
                if (isCore)
                {
                    byte[] bytes = ReadCapped(rootFull, f.Path, MaxJsonBytes, ref total);
                    actual = Sha256Hex(bytes);
                    core[f.Path] = bytes;
                }
                else
                {
                    string full = RequireFile(rootFull, f.Path, MaxResourceBytes, ref total);
                    actual = ComputeSha256(full);
                }
                if (!string.Equals(actual, f.Sha256, StringComparison.Ordinal))
                    throw new PackException(f.Path + "：SHA-256 校验失败（文件已被修改或损坏）。");
            }

            // 2) Semantics.
            DisciplineSpec[] disciplines;
            List<string> papers, framePapers;
            List<double> scales;
            ParseDisciplines(ParseJson("disciplines.json", core["disciplines.json"]), out disciplines, out papers, out framePapers, out scales);

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (DisciplineSpec d in disciplines) names.Add(d.Name);
            var manifestNames = new HashSet<string>(manifest.Disciplines, StringComparer.Ordinal);
            if (!names.SetEquals(manifestNames))
                throw new PackException("manifest.json：disciplines 与 disciplines.json 中的专业名称不一致。");

            List<GbtLayerSpec> common;
            Dictionary<string, List<GbtLayerSpec>> groups;
            ParseLayers(ParseJson("layers.json", core["layers.json"]), names, out common, out groups);

            GbtPackTextStyleSpec text;
            GbtPackDimStyleSpec dim;
            ParseStyles(ParseJson("styles.json", core["styles.json"]), out text, out dim);

            List<GbtPackTitleBlockRef> titleBlocks = ParseTitleBlocks(ParseJson("titleblocks.json", core["titleblocks.json"]), rootFull, names, declared);
            List<GbtPackCheckRuleRef> checks = ParseChecks(ParseJson("checks.json", core["checks.json"]));

            return new GbtStandardPack(manifest, false, text, dim, disciplines, common, groups,
                SelectPapers(GbtCatalog.Papers, papers), SelectPapers(GbtCatalog.FramePapers, framePapers),
                scales.Count > 0 ? scales : new List<double>(GbtCatalog.RecommendedScales), titleBlocks, checks);
        }

        // ------------------------------------------------------------------ manifest.json

        private static GbtPackManifest ParseManifest(IDictionary<string, object> o, Version pluginVersion)
        {
            const string F = "manifest.json";
            object sv;
            if (!o.TryGetValue("schemaVersion", out sv) || !(sv is long) || (long)sv != 1)
                throw new PackException(F + "：schemaVersion 必须是整数 1。");

            string id = ReqString(o, "id", F);
            if (!IsValidPackId(id)) throw new PackException(F + "：id“" + id + "”无效（须为 1–64 位小写字母、数字、'.'、'_'、'-'，不能含 '..' 或设备名）。");
            if (string.Equals(id, GbtStandardPack.BuiltinId, StringComparison.Ordinal))
                throw new PackException(F + "：外部标准包不能使用保留 id“" + GbtStandardPack.BuiltinId + "”。");

            string name = ReqString(o, "name", F).Trim();
            if (name.Length == 0 || name.Length > 128) throw new PackException(F + "：name 不能为空且不能超过 128 个字符。");

            Version version = ParseVersion(ReqString(o, "version", F), F + "：version");
            Version minPlugin = ParseVersion(ReqString(o, "minPluginVersion", F), F + "：minPluginVersion");
            var plugin = new Version(pluginVersion.Major, pluginVersion.Minor, Math.Max(0, pluginVersion.Build));
            if (minPlugin > plugin)
                throw new PackException(F + "：需要插件版本 " + minPlugin + " 或更高（当前 " + plugin + "）。");

            var disciplines = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in ReqArray(o, "disciplines", F))
            {
                string d = item as string;
                if (string.IsNullOrWhiteSpace(d) || d != d.Trim()) throw new PackException(F + "：disciplines 必须是非空字符串数组。");
                string nameError;
                if (!IsValidDisciplineName(d, out nameError)) throw new PackException(F + "：disciplines 中专业名称“" + d + "”" + nameError); // R1-04
                if (!seen.Add(d)) throw new PackException(F + "：disciplines 中专业“" + d + "”重复（不区分大小写）。");
                disciplines.Add(d);
            }
            if (disciplines.Count == 0) throw new PackException(F + "：disciplines 不能为空。");
            string def = ReqString(o, "defaultDiscipline", F);
            string defError;
            if (!IsValidDisciplineName(def, out defError)) throw new PackException(F + "：defaultDiscipline“" + def + "”" + defError); // R1-04
            if (!disciplines.Contains(def)) throw new PackException(F + "：defaultDiscipline“" + def + "”不在 disciplines 中。");

            List<object> fileItems = ReqArray(o, "files", F);
            if (fileItems.Count > MaxFiles) throw new PackException(F + "：files 超过 " + MaxFiles + " 项。");
            var files = new List<GbtPackFile>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in fileItems)
            {
                var fo = item as IDictionary<string, object>;
                if (fo == null) throw new PackException(F + "：files 的每一项都必须是对象。");
                string path = ReqString(fo, "path", F + " files");
                string pathError;
                if (!TryValidateRelativePath(path, out pathError)) throw new PackException(F + "：files 路径“" + path + "”" + pathError);
                if (string.Equals(path, ManifestFileName, StringComparison.OrdinalIgnoreCase))
                    throw new PackException(F + "：files 不能列出 manifest.json 本身。");
                if (!paths.Add(path)) throw new PackException(F + "：files 路径“" + path + "”重复（不区分大小写）。");
                if (Array.IndexOf(CoreFiles, path) < 0 && !IsAllowedResource(path))
                    throw new PackException(F + "：不允许的文件“" + path + "”（附加文件只能是 frames/、symbols/、thumbnails/ 下的 .dwg 或 .png）。");
                string sha = ReqString(fo, "sha256", F + " files");
                if (!IsSha256Hex(sha)) throw new PackException(F + "：文件“" + path + "”的 sha256 必须是 64 位十六进制。");
                files.Add(new GbtPackFile(path, sha.ToLowerInvariant()));
            }
            foreach (string c in CoreFiles)
            {
                bool found = false;
                foreach (GbtPackFile f in files) if (string.Equals(f.Path, c, StringComparison.Ordinal)) { found = true; break; }
                if (!found) throw new PackException(F + "：files 缺少核心文件 " + c + "。");
            }
            return new GbtPackManifest(1, id, name, version, minPlugin, def, disciplines, files);
        }

        /// <summary>R1-04: upper bound for a discipline name (it becomes part of CAD symbol-table names).</summary>
        internal const int MaxDisciplineNameLength = 128;
        /// <summary>R1-04: CAD symbol-table names (dimstyles, layers) are limited to 255 characters.</summary>
        internal const int MaxCadSymbolNameLength = 255;
        private static readonly char[] CadIllegalNameChars = { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', ',', '=', '`' };

        /// <summary>
        /// R1-04: a discipline name is embedded in CAD symbol-table names ("GBT-" + discipline + "-" + paper, see
        /// GbtDrawing). Rejects empty/blank or padded names, names over <see cref="MaxDisciplineNameLength"/>,
        /// CAD-illegal characters (&lt; &gt; / \ " : ; ? * | , = `), control characters (&lt; 0x20) and names whose
        /// longest derived dimstyle name would exceed <see cref="MaxCadSymbolNameLength"/>.
        /// </summary>
        internal static bool IsValidDisciplineName(string name, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim()) error = "不能为空或含首尾空白。";
            else if (name.Length > MaxDisciplineNameLength) error = "超过 " + MaxDisciplineNameLength + " 个字符。";
            else if (name.IndexOfAny(CadIllegalNameChars) >= 0) error = "含 CAD 非法字符（< > / \\ \" : ; ? * | , = `）。";
            else
            {
                foreach (char c in name) if (c < 0x20) { error = "含控制字符。"; return false; }
                if (("GBT-" + name + "-" + LongestPaperName()).Length > MaxCadSymbolNameLength)
                    error = "过长：生成的 CAD 标注样式名会超过 " + MaxCadSymbolNameLength + " 个字符。";
            }
            return error == null;
        }

        private static string LongestPaperName()
        {
            string longest = "";
            foreach (PaperSpec p in GbtCatalog.Papers) if (p.Name != null && p.Name.Length > longest.Length) longest = p.Name;
            foreach (PaperSpec p in GbtCatalog.FramePapers) if (p.Name != null && p.Name.Length > longest.Length) longest = p.Name;
            return longest;
        }

        internal static bool IsValidPackId(string id)
        {
            if (id == null || id.Length < 1 || id.Length > 64 || id.Contains("..")) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool alnum = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (i == 0 ? !alnum : !(alnum || c == '.' || c == '_' || c == '-')) return false;
            }
            return !IsDeviceName(id);
        }

        private static bool IsDeviceName(string segment)
        {
            int dot = segment.IndexOf('.');
            string stem = (dot >= 0 ? segment.Substring(0, dot) : segment).TrimEnd(' ').ToUpperInvariant();
            return Array.IndexOf(DeviceNames, stem) >= 0;
        }

        private static Version ParseVersion(string text, string what)
        {
            string[] parts = text.Split('.');
            var n = new int[3];
            bool ok = parts.Length == 3;
            for (int i = 0; ok && i < 3; i++)
            {
                string p = parts[i];
                ok = p.Length > 0 && p.Length <= 9 && (p.Length == 1 || p[0] != '0');
                foreach (char c in p) ok = ok && c >= '0' && c <= '9';
                ok = ok && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out n[i]);
            }
            if (!ok) throw new PackException(what + "“" + text + "”必须是 主.次.修订 三段非负整数。");
            return new Version(n[0], n[1], n[2]);
        }

        private static bool IsSha256Hex(string s)
        {
            if (s.Length != 64) return false;
            foreach (char c in s)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }

        private static bool IsAllowedResource(string path)
        {
            bool dirOk = false, extOk = false;
            foreach (string d in ResourceDirs) if (path.StartsWith(d, StringComparison.Ordinal) && path.Length > d.Length) dirOk = true;
            foreach (string e in ResourceExtensions) if (path.EndsWith(e, StringComparison.OrdinalIgnoreCase) && path.Length > e.Length) extOk = true;
            return dirOk && extOk;
        }

        // ------------------------------------------------------------------ disciplines.json

        private static void ParseDisciplines(IDictionary<string, object> o, out DisciplineSpec[] disciplines,
            out List<string> papers, out List<string> framePapers, out List<double> scales)
        {
            const string F = "disciplines.json";
            var list = new List<DisciplineSpec>();
            var nameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var codeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            papers = new List<string>();
            framePapers = new List<string>();
            scales = new List<double>();
            foreach (object item in ReqArray(o, "items", F))
            {
                var d = item as IDictionary<string, object>;
                if (d == null) throw new PackException(F + "：items 的每一项都必须是对象。");
                string name = ReqString(d, "name", F);
                if (name.Trim().Length == 0 || name != name.Trim()) throw new PackException(F + "：专业名称不能为空或含首尾空白。");
                string ctx = F + " 专业“" + name + "”";
                string nameError;
                if (!IsValidDisciplineName(name, out nameError)) throw new PackException(ctx + "：名称" + nameError); // R1-04
                if (!nameSet.Add(name)) throw new PackException(ctx + "：名称重复（不区分大小写）。");

                string code = ReqString(d, "code", ctx);
                if (code.Length == 0 || code.Length > 32) throw new PackException(ctx + "：code 长度必须为 1–32。");
                foreach (char c in code)
                    if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                        throw new PackException(ctx + "：code 只能包含 ASCII 字母、数字、'_'、'-'。");
                if (!codeSet.Add(code)) throw new PackException(ctx + "：code“" + code + "”重复。");

                List<object> fieldItems = ReqArray(d, "fields", ctx);
                if (fieldItems.Count != GbtCatalog.FieldCount) throw new PackException(ctx + "：fields 必须恰好 " + GbtCatalog.FieldCount + " 项。");
                var fields = new string[GbtCatalog.FieldCount];
                var fieldSet = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < fields.Length; i++)
                {
                    string f = fieldItems[i] as string;
                    if (string.IsNullOrWhiteSpace(f)) throw new PackException(ctx + "：fields 必须是非空字符串。");
                    if (!fieldSet.Add(f)) throw new PackException(ctx + "：fields 中“" + f + "”重复。");
                    fields[i] = f;
                }

                long decimals = ReqLong(d, "decimals", ctx);
                if (decimals < 0 || decimals > 4) throw new PackException(ctx + "：decimals 必须是 0–4 的整数。");
                double textFactor = ReqNumber(d, "textFactor", ctx);
                if (!(textFactor > 0 && textFactor <= 10)) throw new PackException(ctx + "：textFactor 必须在 (0, 10] 范围内。");
                bool slash = ReqBool(d, "useSlashTicks", ctx);

                CollectNames(d, "papers", GbtCatalog.Papers, papers, ctx);
                CollectNames(d, "framePapers", GbtCatalog.FramePapers, framePapers, ctx);
                object rs;
                if (d.TryGetValue("recommendedScales", out rs))
                {
                    var arr = rs as List<object>;
                    if (arr == null) throw new PackException(ctx + "：recommendedScales 必须是数组。");
                    foreach (object v in arr)
                    {
                        double s;
                        if (!TryNumber(v, out s) || !(s > 0) || !GbtValidation.IsFinite(s)) throw new PackException(ctx + "：recommendedScales 必须是正的有限数。");
                        if (!scales.Contains(s)) scales.Add(s);
                    }
                }

                list.Add(new DisciplineSpec { Name = name, Code = code, Fields = fields, Decimals = (int)decimals, TextFactor = textFactor, UseSlashTicks = slash });
            }
            if (list.Count == 0) throw new PackException(F + "：items 不能为空。");
            scales.Sort();
            disciplines = list.ToArray();
        }

        private static void CollectNames(IDictionary<string, object> d, string key, PaperSpec[] known, List<string> into, string ctx)
        {
            object raw;
            if (!d.TryGetValue(key, out raw)) return;
            var arr = raw as List<object>;
            if (arr == null) throw new PackException(ctx + "：" + key + " 必须是字符串数组。");
            foreach (object v in arr)
            {
                string s = v as string;
                bool knownName = false;
                if (s != null) foreach (PaperSpec p in known) if (string.Equals(p.Name, s, StringComparison.Ordinal)) knownName = true;
                if (!knownName) throw new PackException(ctx + "：" + key + " 含未知图幅“" + s + "”。");
                if (!into.Contains(s)) into.Add(s);
            }
        }

        private static List<PaperSpec> SelectPapers(PaperSpec[] catalog, List<string> names)
        {
            var result = new List<PaperSpec>();
            foreach (PaperSpec p in catalog)
                if (names.Count == 0 || names.Contains(p.Name)) result.Add(p);
            return result;
        }

        // ------------------------------------------------------------------ layers.json

        private static void ParseLayers(IDictionary<string, object> o, HashSet<string> disciplines,
            out List<GbtLayerSpec> common, out Dictionary<string, List<GbtLayerSpec>> groups)
        {
            const string F = "layers.json";
            var commonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            common = ParseLayerList(ReqArray(o, "common", F), commonNames, null, F + " common");
            if (common.Count == 0) throw new PackException(F + "：common 不能为空。");

            groups = new Dictionary<string, List<GbtLayerSpec>>(StringComparer.Ordinal);
            object raw;
            if (!o.TryGetValue("groups", out raw)) return;
            var arr = raw as List<object>;
            if (arr == null) throw new PackException(F + "：groups 必须是数组。");
            foreach (object item in arr)
            {
                var g = item as IDictionary<string, object>;
                if (g == null) throw new PackException(F + "：groups 的每一项都必须是对象。");
                string discipline = ReqString(g, "discipline", F + " groups");
                if (!disciplines.Contains(discipline)) throw new PackException(F + "：groups 引用了未知专业“" + discipline + "”。");
                if (groups.ContainsKey(discipline)) throw new PackException(F + "：专业“" + discipline + "”的图层组重复。");
                groups[discipline] = ParseLayerList(ReqArray(g, "layers", F + " " + discipline), new HashSet<string>(StringComparer.OrdinalIgnoreCase), commonNames, F + " " + discipline);
            }
        }

        private static List<GbtLayerSpec> ParseLayerList(List<object> items, HashSet<string> seen, HashSet<string> common, string ctx)
        {
            var list = new List<GbtLayerSpec>();
            foreach (object item in items)
            {
                var l = item as IDictionary<string, object>;
                if (l == null) throw new PackException(ctx + "：图层定义必须是对象。");
                string name = ReqString(l, "name", ctx);
                string nameError;
                if (!IsValidLayerName(name, out nameError)) throw new PackException(ctx + "：图层名“" + name + "”" + nameError);
                if (!seen.Add(name) || (common != null && common.Contains(name))) throw new PackException(ctx + "：图层名“" + name + "”重复。");
                string lctx = ctx + " 图层“" + name + "”";

                long aci = ReqLong(l, "aci", lctx);
                if (aci < 1 || aci > 255) throw new PackException(lctx + "：aci 必须是 1–255。");
                string lt = ReqString(l, "linetype", lctx);
                string linetype = null;
                foreach (string k in Linetypes) if (string.Equals(k, lt, StringComparison.OrdinalIgnoreCase)) linetype = k;
                if (linetype == null) throw new PackException(lctx + "：不支持的线型“" + lt + "”（仅 Continuous / CENTER / DASHED）。");
                long lw = ReqLong(l, "lineWeightHundredthsMm", lctx);
                if (lw < 0 || lw > 211 || Array.IndexOf(LineWeights, (int)lw) < 0) throw new PackException(lctx + "：lineWeightHundredthsMm“" + lw + "”不是标准线宽。");
                bool plot = ReqBool(l, "isPlottable", lctx);
                list.Add(new GbtLayerSpec { Name = name, Aci = (short)aci, Linetype = linetype, LineWeightHundredthsMm = (int)lw, IsPlottable = plot });
            }
            return list;
        }

        private static bool IsValidLayerName(string name, out string error)
        {
            error = null;
            if (name.Length == 0 || name.Length > 255 || name != name.Trim()) error = "为空、过长或含首尾空白。";
            else if (name.IndexOfAny(new[] { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', ',', '=', '`' }) >= 0) error = "含 CAD 非法字符。";
            else if (name == "0" || string.Equals(name, "Defpoints", StringComparison.OrdinalIgnoreCase)) error = "是 CAD 系统图层。";
            else
            {
                foreach (char c in name) if (c < 0x20) { error = "含控制字符。"; return false; }
                foreach (string r in GbtLayerCatalog.ReservedLayerNames)
                    if (string.Equals(r, name, StringComparison.OrdinalIgnoreCase)) { error = "是插件保留图层。"; return false; }
            }
            return error == null;
        }

        // ------------------------------------------------------------------ styles.json

        private static void ParseStyles(IDictionary<string, object> o, out GbtPackTextStyleSpec text, out GbtPackDimStyleSpec dim)
        {
            const string F = "styles.json";
            IDictionary<string, object> t = ReqObject(o, "text", F);
            string mode = ReqString(t, "fontMode", F + " text");
            if (mode != GbtValidation.FontModeTtf && mode != GbtValidation.FontModeShx)
                throw new PackException(F + "：fontMode 必须严格为 \"TTF\" 或 \"SHX\"。");
            string ttf = ReqFontFile(t, "ttfFontFile", GbtValidation.TtfFontExtensions, false);
            string shx = ReqFontFile(t, "shxFontFile", GbtValidation.ShxFontExtensions, false);
            string big = ReqFontFile(t, "bigFontFile", GbtValidation.ShxFontExtensions, true);
            text = new GbtPackTextStyleSpec(mode, ttf, shx, big);

            object raw;
            if (!o.TryGetValue("dimension", out raw)) { dim = GbtPackDimStyleSpec.None; return; }
            var d = raw as IDictionary<string, object>;
            if (d == null) throw new PackException(F + "：dimension 必须是对象。");
            object align;
            if (d.TryGetValue("alignDimTextWithDimensionLine", out align))
            {
                if (!(align is bool)) throw new PackException(F + "：alignDimTextWithDimensionLine 必须是布尔值。");
                if ((bool)align) throw new PackException(F + "：标准包不能开启标注文字沿尺寸线排列（必须保持 DIMTIH=1/DIMTOH=1）。");
            }
            int? decimals = null;
            if (d.ContainsKey("decimals"))
            {
                long dec = ReqLong(d, "decimals", F + " dimension");
                if (dec < 0 || dec > 4) throw new PackException(F + "：dimension.decimals 必须是 0–4 的整数。");
                decimals = (int)dec;
            }
            dim = new GbtPackDimStyleSpec(OptRatio(d, "textHeightScale"), OptRatio(d, "arrowScale"), OptRatio(d, "dimexeScale"),
                OptRatio(d, "dimexoScale"), OptRatio(d, "dimgapScale"), OptRatio(d, "tickScale"), decimals);
        }

        private static string ReqFontFile(IDictionary<string, object> t, string key, string[] extensions, bool allowEmpty)
        {
            string v = ReqString(t, key, "styles.json text");
            if (allowEmpty && v.Length == 0) return v;
            // Raw value must already be a bare, valid file name: no trimming or other normalisation.
            if (GbtValidation.NormalizeFontFileName(v, null, extensions) != v)
                throw new PackException("styles.json：" + key + "“" + v + "”必须是不含路径的 " + string.Join("/", extensions) + " 字体文件名。");
            return v;
        }

        private static double? OptRatio(IDictionary<string, object> d, string key)
        {
            if (!d.ContainsKey(key)) return null;
            double v = ReqNumber(d, key, "styles.json dimension");
            if (!(v > 0 && v <= 10)) throw new PackException("styles.json：dimension." + key + " 必须在 (0, 10] 范围内。");
            return v;
        }

        // ------------------------------------------------------------------ titleblocks.json / checks.json

        private static List<GbtPackTitleBlockRef> ParseTitleBlocks(IDictionary<string, object> o, string rootFull,
            HashSet<string> disciplines, HashSet<string> declared)
        {
            const string F = "titleblocks.json";
            var list = new List<GbtPackTitleBlockRef>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in ReqArray(o, "items", F))
            {
                var t = item as IDictionary<string, object>;
                if (t == null) throw new PackException(F + "：items 的每一项都必须是对象。");
                string id = ReqString(t, "id", F);
                if (!IsSafeId(id)) throw new PackException(F + "：标题栏 id“" + id + "”无效。");
                if (!ids.Add(id)) throw new PackException(F + "：标题栏 id“" + id + "”重复。");
                string ctx = F + " 标题栏“" + id + "”";
                string discipline = ReqString(t, "discipline", ctx);
                if (!disciplines.Contains(discipline)) throw new PackException(ctx + "：引用了未知专业“" + discipline + "”。");
                string frame = OptResource(t, "framePath", ".dwg", rootFull, declared, ctx);
                string thumb = OptResource(t, "thumbnailPath", ".png", rootFull, declared, ctx);
                bool hasMapping = false;
                object m;
                if (t.TryGetValue("mapping", out m))
                {
                    var map = m as IDictionary<string, object>;
                    if (map == null) throw new PackException(ctx + "：mapping 必须是对象。");
                    foreach (KeyValuePair<string, object> kv in map)
                        if (!(kv.Value is string)) throw new PackException(ctx + "：mapping 的值必须是字符串。");
                    hasMapping = map.Count > 0;
                }
                list.Add(new GbtPackTitleBlockRef(id, discipline, frame, thumb, hasMapping));
            }
            return list;
        }

        private static string OptResource(IDictionary<string, object> t, string key, string extension, string rootFull,
            HashSet<string> declared, string ctx)
        {
            if (!t.ContainsKey(key)) return null;
            string path = ReqString(t, key, ctx);
            Resolve(rootFull, path);
            if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) throw new PackException(ctx + "：" + key + " 必须是 " + extension + " 文件。");
            if (!declared.Contains(path)) throw new PackException(ctx + "：" + key + "“" + path + "”未在 manifest.json files 中声明。");
            return path;
        }

        private static List<GbtPackCheckRuleRef> ParseChecks(IDictionary<string, object> o)
        {
            const string F = "checks.json";
            var list = new List<GbtPackCheckRuleRef>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in ReqArray(o, "items", F))
            {
                var c = item as IDictionary<string, object>;
                if (c == null) throw new PackException(F + "：items 的每一项都必须是对象。");
                string id = ReqString(c, "id", F);
                if (id.Trim().Length == 0) throw new PackException(F + "：检查规则 id 不能为空。");
                if (!ids.Add(id)) throw new PackException(F + "：检查规则 id“" + id + "”重复。");
                string severity = ReqString(c, "severity", F + " " + id);
                if (Array.IndexOf(Severities, severity) < 0) throw new PackException(F + "：规则“" + id + "”的 severity 必须是 error / warning / info。");
                list.Add(new GbtPackCheckRuleRef(id, severity, ReqBool(c, "enabled", F + " " + id)));
            }
            return list;
        }

        private static bool IsSafeId(string id)
        {
            if (id.Length == 0 || id.Length > 64) return false;
            foreach (char c in id)
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.')) return false;
            return !id.Contains("..");
        }

        // ------------------------------------------------------------------ paths & files

        private static string NormalizeRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new PackException("标准包目录不能为空。");
            string full = Path.GetFullPath(root);
            if (!Directory.Exists(full)) throw new PackException("标准包目录不存在：" + full);
            return full;
        }

        private static bool TryValidateRelativePath(string path, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path)) error = "为空。";
            else if (path.Length > MaxPathLength) error = "过长。";
            else if (path.IndexOf('\\') >= 0) error = "只能使用 '/' 分隔符。";
            else if (path.IndexOf(':') >= 0) error = "不能包含 ':'（盘符或流）。";
            else if (path[0] == '/' || Path.IsPathRooted(path)) error = "不能是绝对路径或 UNC 路径。";
            else
            {
                char[] invalid = Path.GetInvalidFileNameChars();
                foreach (string seg in path.Split('/'))
                {
                    if (seg.Length == 0) { error = "含空路径段。"; break; }
                    if (seg == "." || seg == "..") { error = "不能包含 '.' 或 '..' 路径段。"; break; }
                    if (seg.EndsWith(".", StringComparison.Ordinal) || seg.EndsWith(" ", StringComparison.Ordinal)) { error = "路径段不能以 '.' 或空格结尾。"; break; }
                    if (seg.IndexOfAny(invalid) >= 0) { error = "含非法字符。"; break; }
                    if (IsDeviceName(seg)) { error = "不能使用设备名。"; break; }
                }
            }
            return error == null;
        }

        private static string Resolve(string rootFull, string relativePath)
        {
            string error;
            if (!TryValidateRelativePath(relativePath, out error)) throw new PackException("路径“" + relativePath + "”" + error);
            string prefix = rootFull.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? rootFull : rootFull + Path.DirectorySeparatorChar;
            string[] segments = relativePath.Split('/');
            string full = Path.GetFullPath(Path.Combine(rootFull, string.Join(Path.DirectorySeparatorChar.ToString(), segments)));
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new PackException("路径“" + relativePath + "”越出标准包目录。");

            string dir = rootFull;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                dir = Path.Combine(dir, segments[i]);
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new PackException("路径“" + relativePath + "”经过符号链接或挂载点。");
            }
            if ((File.Exists(full) || Directory.Exists(full)) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new PackException("路径“" + relativePath + "”是符号链接或挂载点。");
            return full;
        }

        private static string RequireFile(string rootFull, string relativePath, long cap, ref long total)
        {
            string full = Resolve(rootFull, relativePath);
            if (!File.Exists(full)) throw new PackException("缺少文件：" + relativePath);
            long length = new FileInfo(full).Length;
            if (length > cap) throw new PackException(relativePath + "：文件超过大小上限（" + cap + " 字节）。");
            total += length;
            if (total > MaxTotalBytes) throw new PackException("标准包总大小超过上限（" + MaxTotalBytes + " 字节）。");
            return full;
        }

        private static byte[] ReadCapped(string rootFull, string relativePath, long cap, ref long total)
        {
            long before = total;
            string full = RequireFile(rootFull, relativePath, cap, ref total);
            byte[] bytes = File.ReadAllBytes(full);
            if (bytes.LongLength > cap) throw new PackException(relativePath + "：文件超过大小上限（" + cap + " 字节）。");
            total = before + bytes.LongLength;
            if (total > MaxTotalBytes) throw new PackException("标准包总大小超过上限（" + MaxTotalBytes + " 字节）。");
            return bytes;
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create()) return ToHex(sha.ComputeHash(bytes));
        }

        private static string ToHex(byte[] hash)
        {
            const string digits = "0123456789abcdef";
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(digits[b >> 4]).Append(digits[b & 0xF]);
            return sb.ToString();
        }

        // ------------------------------------------------------------------ JSON accessors (no coercion)

        private static IDictionary<string, object> ParseJson(string file, byte[] bytes)
        {
            IDictionary<string, object> value;
            string error;
            if (!GbtJson.TryParsePackBytes(bytes, out value, out error)) throw new PackException(file + "：" + error);
            return value;
        }

        private static object Req(IDictionary<string, object> o, string key, string ctx)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) throw new PackException(ctx + "：缺少必填字段 " + key + "。");
            return v;
        }

        private static string ReqString(IDictionary<string, object> o, string key, string ctx)
        {
            string s = Req(o, key, ctx) as string;
            if (s == null) throw new PackException(ctx + "：" + key + " 必须是字符串。");
            return s;
        }

        private static long ReqLong(IDictionary<string, object> o, string key, string ctx)
        {
            object v = Req(o, key, ctx);
            if (!(v is long)) throw new PackException(ctx + "：" + key + " 必须是整数。");
            return (long)v;
        }

        private static double ReqNumber(IDictionary<string, object> o, string key, string ctx)
        {
            double d;
            if (!TryNumber(Req(o, key, ctx), out d) || !GbtValidation.IsFinite(d)) throw new PackException(ctx + "：" + key + " 必须是有限数字。");
            return d;
        }

        private static bool TryNumber(object v, out double d)
        {
            if (v is long) { d = (long)v; return true; }
            if (v is double) { d = (double)v; return true; }
            d = 0;
            return false;
        }

        private static bool ReqBool(IDictionary<string, object> o, string key, string ctx)
        {
            object v = Req(o, key, ctx);
            if (!(v is bool)) throw new PackException(ctx + "：" + key + " 必须是布尔值。");
            return (bool)v;
        }

        private static List<object> ReqArray(IDictionary<string, object> o, string key, string ctx)
        {
            var a = Req(o, key, ctx) as List<object>;
            if (a == null) throw new PackException(ctx + "：" + key + " 必须是数组。");
            return a;
        }

        private static IDictionary<string, object> ReqObject(IDictionary<string, object> o, string key, string ctx)
        {
            var d = Req(o, key, ctx) as IDictionary<string, object>;
            if (d == null) throw new PackException(ctx + "：" + key + " 必须是对象。");
            return d;
        }

        private static bool IsIoError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is NotSupportedException || ex is System.Security.SecurityException;
        }

        private static bool Fail<T>(string message, out T value, out string error) where T : class
        {
            value = null;
            error = string.IsNullOrEmpty(message) ? "标准包无效。" : message;
            return false;
        }
    }
}
