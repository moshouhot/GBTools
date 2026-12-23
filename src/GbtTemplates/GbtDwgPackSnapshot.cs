using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace GbtTemplates
{
    /// <summary>V15-S3f: one layer as found in the source drawing. Raw CAD values; no CAD types.</summary>
    internal sealed class GbtDwgLayerRecord
    {
        public string Name { get; set; }
        /// <summary>CAD ColorMethod name, e.g. "ByAci" or "ByColor".</summary>
        public string ColorMethod { get; set; }
        /// <summary>AutoCAD Color Index; null unless <see cref="ColorMethod"/> is "ByAci".</summary>
        public int? Aci { get; set; }
        public string Linetype { get; set; }
        /// <summary>Raw CAD LineWeight value; negative for ByLayer / ByBlock / Default.</summary>
        public int LineWeightHundredthsMm { get; set; }
        public bool IsPlottable { get; set; }
        public bool IsLocked { get; set; }
        public bool IsFrozen { get; set; }
        public bool IsOff { get; set; }
        public bool IsDependent { get; set; }
        public bool IsSystem { get; set; }
        /// <summary>True when the layer can be expressed in layers.json; see <see cref="Classify"/>.</summary>
        public bool Supported { get; set; }
        /// <summary>Empty when supported.</summary>
        public string UnsupportedReason { get; set; }

        private static readonly int[] LineWeights =
            { 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211 };
        private static readonly string[] Linetypes = { GbtLayerCatalog.Continuous, GbtLayerCatalog.Center, GbtLayerCatalog.Dashed };

        /// <summary>Sets IsSystem, Supported and UnsupportedReason from the raw values (same limits as GbtPackLoader).</summary>
        public void Classify()
        {
            var reasons = new List<string>();
            IsSystem = Name == "0" || string.Equals(Name, "Defpoints", StringComparison.OrdinalIgnoreCase);
            if (IsSystem) reasons.Add("CAD 系统图层");
            if (IsDependent) reasons.Add("外部参照依赖图层");
            if (ColorMethod != "ByAci") reasons.Add("颜色不是 ACI 索引色（" + ColorMethod + "）");
            else if (!Aci.HasValue || Aci.Value < 1 || Aci.Value > 255) reasons.Add("ACI 颜色不在 1–255 范围内");
            string linetype = Linetype;
            if (!Array.Exists(Linetypes, delegate(string x) { return string.Equals(x, linetype, StringComparison.OrdinalIgnoreCase); }))
                reasons.Add("不支持的线型“" + linetype + "”（仅 Continuous / CENTER / DASHED）");
            if (Array.IndexOf(LineWeights, LineWeightHundredthsMm) < 0)
                reasons.Add("线宽 " + LineWeightHundredthsMm.ToString(CultureInfo.InvariantCulture) + " 不是标准线宽");
            Supported = reasons.Count == 0;
            UnsupportedReason = string.Join("；", reasons.ToArray());
        }
    }

    internal sealed class GbtDwgTextStyleRecord
    {
        public string Name { get; set; }
        public string FileName { get; set; }
        public string BigFontFileName { get; set; }
        public double TextSize { get; set; }
        public double XScale { get; set; }
        /// <summary>Raw CAD value (radians).</summary>
        public double ObliquingAngle { get; set; }
        public bool IsShapeFile { get; set; }
        public bool IsDependent { get; set; }
    }

    /// <summary>Raw dimension-style values, unconverted; Dimtih/Dimtoh are informational and never imported.</summary>
    internal sealed class GbtDwgDimStyleRecord
    {
        public string Name { get; set; }
        public double Dimscale { get; set; }
        public double Dimtxt { get; set; }
        public double Dimasz { get; set; }
        public double Dimexe { get; set; }
        public double Dimexo { get; set; }
        public double Dimgap { get; set; }
        public double Dimtsz { get; set; }
        public int Dimdec { get; set; }
        public bool Dimtih { get; set; }
        public bool Dimtoh { get; set; }
        public string TextStyleName { get; set; }
        public bool IsDependent { get; set; }
    }

    internal sealed class GbtDwgAttrDefRecord
    {
        public string Tag { get; set; }
        public string Prompt { get; set; }
        /// <summary>Default text of the definition, never a value filled in on an inserted block.</summary>
        public string DefaultValue { get; set; }
        public bool IsConstant { get; set; }
        public bool IsInvisible { get; set; }
        /// <summary>Zero-based position among the block's attribute definitions.</summary>
        public int Order { get; set; }
    }

    internal sealed class GbtDwgBlockRecord
    {
        public GbtDwgBlockRecord()
        {
            Attributes = new List<GbtDwgAttrDefRecord>();
            DuplicateTags = new List<string>();
        }

        public string Name { get; set; }
        public List<GbtDwgAttrDefRecord> Attributes { get; set; }
        /// <summary>Tags used more than once (case-insensitive), first spelling, each listed once.</summary>
        public List<string> DuplicateTags { get; set; }
    }

    internal sealed class GbtDwgDiagnostic
    {
        public const string Info = "info";
        public const string Warning = "warning";
        public const string Error = "error";

        public string Code { get; set; }
        public string Severity { get; set; }
        public string Target { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// V15-S3f snapshot V1: the drawing standard extracted by GBTEXPORTPACK and imported by Pack Studio. Pure BCL and
    /// shared by link, so writer and importer use the same contract. Anything over a cap or off-contract fails as a
    /// whole; nothing is ever truncated.
    /// </summary>
    internal sealed class GbtDwgPackSnapshot
    {
        /// <summary>The only format version written or accepted (JSON key "snapshotVersion").</summary>
        public const int SnapshotVersion = 1;
        public const string SnapshotFileName = "standard-dwg.json";
        public const string ReportFileName = "extraction-report.json";
        public const int MaxLayers = 4096;
        public const int MaxTextStyles = 1024;
        public const int MaxDimStyles = 1024;
        public const int MaxBlocks = 4096;
        public const int MaxAttributesPerBlock = 512;
        public const int MaxJsonBytes = 16 * 1024 * 1024;

        public GbtDwgPackSnapshot()
        {
            DrawingName = "";
            Layers = new List<GbtDwgLayerRecord>();
            TextStyles = new List<GbtDwgTextStyleRecord>();
            DimStyles = new List<GbtDwgDimStyleRecord>();
            Blocks = new List<GbtDwgBlockRecord>();
            Diagnostics = new List<GbtDwgDiagnostic>();
        }

        public string DrawingName { get; set; }
        public List<GbtDwgLayerRecord> Layers { get; set; }
        public List<GbtDwgTextStyleRecord> TextStyles { get; set; }
        public List<GbtDwgDimStyleRecord> DimStyles { get; set; }
        public List<GbtDwgBlockRecord> Blocks { get; set; }
        public List<GbtDwgDiagnostic> Diagnostics { get; set; }

        public int SupportedLayerCount
        {
            get { return Layers.FindAll(delegate(GbtDwgLayerRecord x) { return x.Supported; }).Count; }
        }

        public void AddDiagnostic(string code, string severity, string target, string message)
        {
            Diagnostics.Add(new GbtDwgDiagnostic { Code = code, Severity = severity, Target = target ?? "", Message = message });
        }

        /// <summary>Throws InvalidDataException when a count is over its cap.</summary>
        public static void CheckCap(string what, int count, int max)
        {
            if (count > max) throw new InvalidDataException(what + "数量超过上限（" + max.ToString(CultureInfo.InvariantCulture) + "），已中止且未截断。");
        }

        // ------------------------------------------------------------------ write

        /// <summary>
        /// Writes both JSON files into a new or empty directory. The snapshot is proven to round-trip before the
        /// directory is touched; on failure everything this call created is removed.
        /// </summary>
        public static bool TryWrite(string outputDirectory, GbtDwgPackSnapshot snapshot, out string error)
        {
            error = null;
            string createdDirectory = null;
            var owned = new List<string>();
            try
            {
                byte[] main = Serialize(snapshot);
                byte[] report = SerializeReport(snapshot);
                if (!SameBytes(main, Serialize(Parse(main)))) throw new InvalidDataException("快照回读校验不一致。");
                ParseRoot(report);

                string full = NormalizeDirectory(outputDirectory);
                FileAttributes attributes;
                if (TryGetAttributes(full, out attributes))
                {
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("输出目录是符号链接或挂载点：" + full);
                    if ((attributes & FileAttributes.Directory) == 0) throw new InvalidDataException("输出路径已存在同名文件：" + full);
                    if (Directory.GetFileSystemEntries(full).Length > 0) throw new InvalidDataException("输出目录不为空，请指定新目录：" + full);
                }
                else
                {
                    Directory.CreateDirectory(full);
                    createdDirectory = full;
                }

                string suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
                string mainPath = Path.Combine(full, SnapshotFileName);
                string reportPath = Path.Combine(full, ReportFileName);
                StageFile(mainPath + suffix, main, owned);
                StageFile(reportPath + suffix, report, owned);
                // The snapshot is published last: its presence marks a complete export.
                PublishFile(reportPath + suffix, reportPath, owned);
                PublishFile(mainPath + suffix, mainPath, owned);
                return true;
            }
            catch (Exception ex)
            {
                error = "写入抽取快照失败：" + ex.Message;
                CleanUp(owned, createdDirectory);
                return false;
            }
        }

        private static void StageFile(string path, byte[] bytes, List<string> owned)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned.Add(path);
                stream.Write(bytes, 0, bytes.Length);
            }
            if (!SameBytes(bytes, File.ReadAllBytes(path))) throw new IOException("文件回读校验失败：" + path);
        }

        private static void PublishFile(string staged, string path, List<string> owned)
        {
            File.Move(staged, path); // never overwrites
            owned.Remove(staged);
            owned.Add(path);
        }

        private static void CleanUp(List<string> files, string directory)
        {
            foreach (string file in files)
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (directory == null) return;
            // Non-recursive on purpose: files somebody else put there are kept.
            try { Directory.Delete(directory); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string NormalizeDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("目录不能为空。");
            string full = Path.GetFullPath(path.Trim());
            // A trailing separator would make the reparse-point check look at the link target.
            return full.Length > Path.GetPathRoot(full).Length
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }

        private static bool TryGetAttributes(string path, out FileAttributes attributes)
        {
            attributes = 0;
            try { attributes = File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // ------------------------------------------------------------------ serialization (fixed key order, LF, no BOM)

        /// <summary>Deterministic UTF-8 JSON. Throws InvalidDataException on cap violations and non-finite numbers.</summary>
        internal static byte[] Serialize(GbtDwgPackSnapshot s)
        {
            if (s == null || s.Layers == null || s.TextStyles == null || s.DimStyles == null || s.Blocks == null || s.Diagnostics == null)
                throw new InvalidDataException("抽取快照为空或不完整。");
            CheckCap("图层", s.Layers.Count, MaxLayers);
            CheckCap("文字样式", s.TextStyles.Count, MaxTextStyles);
            CheckCap("标注样式", s.DimStyles.Count, MaxDimStyles);
            CheckCap("图块", s.Blocks.Count, MaxBlocks);
            foreach (GbtDwgBlockRecord b in s.Blocks) CheckCap("图块“" + b.Name + "”的属性", b.Attributes.Count, MaxAttributesPerBlock);

            return ToJsonBytes(O(
                "snapshotVersion", SnapshotVersion,
                "drawingName", S(s.DrawingName),
                "layers", s.Layers.ConvertAll<object>(delegate(GbtDwgLayerRecord x)
                {
                    return O("name", S(x.Name), "colorMethod", S(x.ColorMethod), "aci", x.Aci, "linetype", S(x.Linetype),
                        "lineWeightHundredthsMm", x.LineWeightHundredthsMm, "isPlottable", x.IsPlottable, "isLocked", x.IsLocked,
                        "isFrozen", x.IsFrozen, "isOff", x.IsOff, "isDependent", x.IsDependent, "isSystem", x.IsSystem,
                        "supported", x.Supported, "unsupportedReason", S(x.UnsupportedReason));
                }),
                "textStyles", s.TextStyles.ConvertAll<object>(delegate(GbtDwgTextStyleRecord x)
                {
                    return O("name", S(x.Name), "fileName", S(x.FileName), "bigFontFileName", S(x.BigFontFileName),
                        "textSize", x.TextSize, "xScale", x.XScale, "obliquingAngle", x.ObliquingAngle,
                        "isShapeFile", x.IsShapeFile, "isDependent", x.IsDependent);
                }),
                "dimStyles", s.DimStyles.ConvertAll<object>(delegate(GbtDwgDimStyleRecord x)
                {
                    return O("name", S(x.Name), "dimscale", x.Dimscale, "dimtxt", x.Dimtxt, "dimasz", x.Dimasz, "dimexe", x.Dimexe,
                        "dimexo", x.Dimexo, "dimgap", x.Dimgap, "dimtsz", x.Dimtsz, "dimdec", x.Dimdec, "dimtih", x.Dimtih,
                        "dimtoh", x.Dimtoh, "textStyleName", S(x.TextStyleName), "isDependent", x.IsDependent);
                }),
                "blocks", s.Blocks.ConvertAll<object>(delegate(GbtDwgBlockRecord x)
                {
                    return O("name", S(x.Name),
                        "attributes", x.Attributes.ConvertAll<object>(delegate(GbtDwgAttrDefRecord a)
                        {
                            return O("tag", S(a.Tag), "prompt", S(a.Prompt), "defaultValue", S(a.DefaultValue),
                                "isConstant", a.IsConstant, "isInvisible", a.IsInvisible, "order", a.Order);
                        }),
                        "duplicateTags", x.DuplicateTags);
                }),
                "diagnostics", DiagnosticNodes(s)));
        }

        private static byte[] SerializeReport(GbtDwgPackSnapshot s)
        {
            int attributes = 0;
            foreach (GbtDwgBlockRecord b in s.Blocks) attributes += b.Attributes.Count;
            return ToJsonBytes(O(
                "snapshotVersion", SnapshotVersion,
                "drawingName", S(s.DrawingName),
                "counts", O("layers", s.Layers.Count, "supportedLayers", s.SupportedLayerCount, "textStyles", s.TextStyles.Count,
                    "dimStyles", s.DimStyles.Count, "blocks", s.Blocks.Count, "attributes", attributes, "diagnostics", s.Diagnostics.Count),
                "unsupportedLayers", s.Layers.FindAll(delegate(GbtDwgLayerRecord x) { return !x.Supported; })
                    .ConvertAll<object>(delegate(GbtDwgLayerRecord x) { return O("name", S(x.Name), "reason", S(x.UnsupportedReason)); }),
                "unsupportedBlocks", s.Blocks.FindAll(delegate(GbtDwgBlockRecord x) { return x.DuplicateTags.Count > 0; })
                    .ConvertAll<object>(delegate(GbtDwgBlockRecord x)
                    {
                        return O("name", S(x.Name), "reason", "属性标记重复：" + string.Join("、", x.DuplicateTags.ToArray()));
                    }),
                "diagnostics", DiagnosticNodes(s)));
        }

        private static List<object> DiagnosticNodes(GbtDwgPackSnapshot s)
        {
            return s.Diagnostics.ConvertAll<object>(delegate(GbtDwgDiagnostic x)
            {
                return O("code", S(x.Code), "severity", S(x.Severity), "target", S(x.Target), "message", S(x.Message));
            });
        }

        /// <summary>JSON object as alternating key, value, key, value… in output order.</summary>
        private static object[] O(params object[] pairs) { return pairs; }
        private static string S(string s) { return s ?? ""; }

        private static byte[] ToJsonBytes(object[] root)
        {
            var sb = new StringBuilder();
            AppendValue(sb, root, 0);
            sb.Append('\n');
            // Throwing encoder: a lone surrogate must fail, not silently become U+FFFD.
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(sb.ToString());
            if (bytes.Length > MaxJsonBytes) throw new InvalidDataException("抽取结果超过大小上限（" + MaxJsonBytes.ToString(CultureInfo.InvariantCulture) + " 字节）。");
            return bytes;
        }

        private static void AppendValue(StringBuilder sb, object value, int depth)
        {
            var pairs = value as object[];
            var list = value as IList;
            if (value == null) sb.Append("null");
            else if (value is string) AppendString(sb, (string)value);
            else if (value is bool) sb.Append((bool)value ? "true" : "false");
            else if (value is int) sb.Append(((int)value).ToString(CultureInfo.InvariantCulture));
            else if (value is double) sb.Append(FormatDouble((double)value));
            else if (pairs != null)
            {
                sb.Append('{');
                for (int i = 0; i < pairs.Length; i += 2)
                {
                    NewLine(sb, i > 0, depth + 1);
                    AppendString(sb, (string)pairs[i]);
                    sb.Append(": ");
                    AppendValue(sb, pairs[i + 1], depth + 1);
                }
                NewLine(sb, false, depth);
                sb.Append('}');
            }
            else if (list != null)
            {
                sb.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    NewLine(sb, i > 0, depth + 1);
                    AppendValue(sb, list[i], depth + 1);
                }
                if (list.Count > 0) NewLine(sb, false, depth);
                sb.Append(']');
            }
            else throw new InvalidDataException("不支持的 JSON 值类型：" + value.GetType().Name);
        }

        private static void NewLine(StringBuilder sb, bool comma, int depth)
        {
            if (comma) sb.Append(',');
            sb.Append('\n').Append(' ', depth * 2);
        }

        private static void AppendString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        private static string FormatDouble(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new InvalidDataException("抽取结果包含非有限数值（NaN/Infinity）。");
            if (v == 0) return "0"; // also normalises -0
            string text = v.ToString("R", CultureInfo.InvariantCulture);
            // "R" is not always exact on .NET Framework x64.
            return double.Parse(text, CultureInfo.InvariantCulture) == v ? text : v.ToString("G17", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ strict load

        /// <summary>Loads standard-dwg.json from an export directory. Any deviation from the V1 contract fails the load.</summary>
        public static bool TryLoadSnapshot(string snapshotDirectory, out GbtDwgPackSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;
            try
            {
                string full = NormalizeDirectory(snapshotDirectory);
                FileAttributes attributes;
                if (!TryGetAttributes(full, out attributes) || (attributes & FileAttributes.Directory) == 0)
                    throw new InvalidDataException("快照目录不存在：" + full);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("快照目录是符号链接或挂载点：" + full);
                string path = Path.Combine(full, SnapshotFileName);
                if (!TryGetAttributes(path, out attributes) || (attributes & FileAttributes.Directory) != 0)
                    throw new InvalidDataException("缺少文件：" + SnapshotFileName);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException(SnapshotFileName + " 是符号链接。");
                if (new FileInfo(path).Length > MaxJsonBytes)
                    throw new InvalidDataException(SnapshotFileName + " 超过大小上限（" + MaxJsonBytes.ToString(CultureInfo.InvariantCulture) + " 字节）。");
                snapshot = Parse(File.ReadAllBytes(path));
                return true;
            }
            catch (Exception ex)
            {
                error = "读取抽取快照失败：" + ex.Message;
                return false;
            }
        }

        private static IDictionary<string, object> ParseRoot(byte[] bytes)
        {
            if (bytes.Length > MaxJsonBytes) throw new InvalidDataException("JSON 超过大小上限。");
            IDictionary<string, object> root;
            string error;
            if (!GbtJson.TryParsePackBytes(bytes, out root, out error)) throw new InvalidDataException(error);
            return root;
        }

        private static GbtDwgPackSnapshot Parse(byte[] bytes)
        {
            IDictionary<string, object> raw = ParseRoot(bytes);
            // Version first, so a future format is reported as such and not as an unknown key.
            object version;
            if (!raw.TryGetValue("snapshotVersion", out version) || !(version is long) || (long)version != SnapshotVersion)
                throw new InvalidDataException("snapshotVersion 缺失或不受支持（仅支持 1）。");
            var root = new Fields(raw, "快照", "snapshotVersion", "drawingName", "layers", "textStyles", "dimStyles", "blocks", "diagnostics");
            return new GbtDwgPackSnapshot
            {
                DrawingName = root.Str("drawingName"),
                Layers = root.List("layers", MaxLayers, ParseLayer),
                TextStyles = root.List("textStyles", MaxTextStyles, ParseTextStyle),
                DimStyles = root.List("dimStyles", MaxDimStyles, ParseDimStyle),
                Blocks = root.List("blocks", MaxBlocks, ParseBlock),
                Diagnostics = root.List("diagnostics", int.MaxValue, ParseDiagnostic), // bounded by MaxJsonBytes
            };
        }

        private static GbtDwgLayerRecord ParseLayer(object node, string ctx)
        {
            var f = new Fields(node, ctx, "name", "colorMethod", "aci", "linetype", "lineWeightHundredthsMm", "isPlottable", "isLocked",
                "isFrozen", "isOff", "isDependent", "isSystem", "supported", "unsupportedReason");
            var layer = new GbtDwgLayerRecord
            {
                Name = f.Str("name"), ColorMethod = f.Str("colorMethod"), Aci = f.IsNull("aci") ? (int?)null : f.Int("aci"),
                Linetype = f.Str("linetype"), LineWeightHundredthsMm = f.Int("lineWeightHundredthsMm"), IsPlottable = f.Bool("isPlottable"),
                IsLocked = f.Bool("isLocked"), IsFrozen = f.Bool("isFrozen"), IsOff = f.Bool("isOff"), IsDependent = f.Bool("isDependent"),
            };
            // The importer trusts these flags, so an edited file must not contradict its own raw values.
            layer.Classify();
            string reason = f.Str("unsupportedReason");
            if (f.Bool("isSystem") != layer.IsSystem || f.Bool("supported") != layer.Supported || (reason.Length == 0) != layer.Supported)
                throw new InvalidDataException(ctx + "“" + layer.Name + "”：isSystem / supported / unsupportedReason 与图层数据不一致。");
            layer.UnsupportedReason = reason;
            return layer;
        }

        private static GbtDwgTextStyleRecord ParseTextStyle(object node, string ctx)
        {
            var f = new Fields(node, ctx, "name", "fileName", "bigFontFileName", "textSize", "xScale", "obliquingAngle", "isShapeFile", "isDependent");
            return new GbtDwgTextStyleRecord
            {
                Name = f.Str("name"), FileName = f.Str("fileName"), BigFontFileName = f.Str("bigFontFileName"), TextSize = f.Num("textSize"),
                XScale = f.Num("xScale"), ObliquingAngle = f.Num("obliquingAngle"), IsShapeFile = f.Bool("isShapeFile"), IsDependent = f.Bool("isDependent"),
            };
        }

        private static GbtDwgDimStyleRecord ParseDimStyle(object node, string ctx)
        {
            var f = new Fields(node, ctx, "name", "dimscale", "dimtxt", "dimasz", "dimexe", "dimexo", "dimgap", "dimtsz", "dimdec", "dimtih",
                "dimtoh", "textStyleName", "isDependent");
            return new GbtDwgDimStyleRecord
            {
                Name = f.Str("name"), Dimscale = f.Num("dimscale"), Dimtxt = f.Num("dimtxt"), Dimasz = f.Num("dimasz"), Dimexe = f.Num("dimexe"),
                Dimexo = f.Num("dimexo"), Dimgap = f.Num("dimgap"), Dimtsz = f.Num("dimtsz"), Dimdec = f.Int("dimdec"), Dimtih = f.Bool("dimtih"),
                Dimtoh = f.Bool("dimtoh"), TextStyleName = f.Str("textStyleName"), IsDependent = f.Bool("isDependent"),
            };
        }

        private static GbtDwgBlockRecord ParseBlock(object node, string ctx)
        {
            var f = new Fields(node, ctx, "name", "attributes", "duplicateTags");
            return new GbtDwgBlockRecord
            {
                Name = f.Str("name"),
                Attributes = f.List("attributes", MaxAttributesPerBlock, ParseAttribute),
                DuplicateTags = f.List("duplicateTags", MaxAttributesPerBlock, delegate(object item, string itemCtx)
                {
                    var tag = item as string;
                    if (tag == null) throw new InvalidDataException(itemCtx + " 必须是字符串。");
                    return tag;
                }),
            };
        }

        private static GbtDwgAttrDefRecord ParseAttribute(object node, string ctx)
        {
            var f = new Fields(node, ctx, "tag", "prompt", "defaultValue", "isConstant", "isInvisible", "order");
            return new GbtDwgAttrDefRecord
            {
                Tag = f.Str("tag"), Prompt = f.Str("prompt"), DefaultValue = f.Str("defaultValue"),
                IsConstant = f.Bool("isConstant"), IsInvisible = f.Bool("isInvisible"), Order = f.Int("order"),
            };
        }

        private static GbtDwgDiagnostic ParseDiagnostic(object node, string ctx)
        {
            var f = new Fields(node, ctx, "code", "severity", "target", "message");
            string severity = f.Str("severity");
            if (severity != GbtDwgDiagnostic.Info && severity != GbtDwgDiagnostic.Warning && severity != GbtDwgDiagnostic.Error)
                throw new InvalidDataException(ctx + "：severity 必须是 error / warning / info。");
            return new GbtDwgDiagnostic { Code = f.Str("code"), Severity = severity, Target = f.Str("target"), Message = f.Str("message") };
        }

        /// <summary>Exact-key object reader: every listed key is required, any other key is rejected, no type coercion.</summary>
        private sealed class Fields
        {
            private readonly IDictionary<string, object> _map;
            private readonly string _ctx;

            public Fields(object node, string ctx, params string[] keys)
            {
                _ctx = ctx;
                _map = node as IDictionary<string, object>;
                if (_map == null) throw new InvalidDataException(ctx + " 必须是对象。");
                foreach (string key in keys)
                    if (!_map.ContainsKey(key)) throw new InvalidDataException(ctx + "：缺少必填字段 " + key + "。");
                foreach (string key in _map.Keys)
                    if (Array.IndexOf(keys, key) < 0) throw new InvalidDataException(ctx + "：未知字段 " + key + "。");
            }

            public bool IsNull(string key) { return _map[key] == null; }

            public string Str(string key)
            {
                var s = _map[key] as string;
                if (s == null) throw Bad(key, "字符串");
                return s;
            }

            public bool Bool(string key)
            {
                if (!(_map[key] is bool)) throw Bad(key, "布尔值");
                return (bool)_map[key];
            }

            public int Int(string key)
            {
                object v = _map[key];
                if (!(v is long) || (long)v < int.MinValue || (long)v > int.MaxValue) throw Bad(key, "32 位整数");
                return (int)(long)v;
            }

            public double Num(string key)
            {
                object v = _map[key];
                if (v is long) return (long)v;
                if (!(v is double) || double.IsNaN((double)v) || double.IsInfinity((double)v)) throw Bad(key, "有限数值");
                return (double)v;
            }

            public List<T> List<T>(string key, int max, Func<object, string, T> parse)
            {
                var items = _map[key] as List<object>;
                if (items == null) throw Bad(key, "数组");
                CheckCap(_ctx + " " + key, items.Count, max);
                var result = new List<T>(items.Count);
                for (int i = 0; i < items.Count; i++)
                    result.Add(parse(items[i], key + "[" + i.ToString(CultureInfo.InvariantCulture) + "]"));
                return result;
            }

            private InvalidDataException Bad(string key, string expected)
            {
                return new InvalidDataException(_ctx + "：" + key + " 必须是" + expected + "。");
            }
        }
    }
}
