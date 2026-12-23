using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S3f: the DWG extraction snapshot V1 contract shared by GBTEXPORTPACK and Pack Studio.</summary>
    public class GbtDwgPackSnapshotTests
    {
        private sealed class TempDir : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "gbt-snapshot-" + Guid.NewGuid().ToString("N"));
            public TempDir() { Directory.CreateDirectory(Root); }
            public string Out { get { return Path.Combine(Root, "导出"); } }
            public string Main { get { return Path.Combine(Out, GbtDwgPackSnapshot.SnapshotFileName); } }
            public string Report { get { return Path.Combine(Out, GbtDwgPackSnapshot.ReportFileName); } }
            public void Dispose() { Directory.Delete(Root, true); }
        }

        private static GbtDwgLayerRecord Layer(string name)
        {
            var layer = new GbtDwgLayerRecord
            {
                Name = name, ColorMethod = "ByAci", Aci = 7, Linetype = "Continuous", LineWeightHundredthsMm = 50, IsPlottable = true,
            };
            layer.Classify();
            return layer;
        }

        private static GbtDwgPackSnapshot Sample()
        {
            var s = new GbtDwgPackSnapshot { DrawingName = "院标 \"样图\".dwg" };
            s.Layers.Add(Layer("STD-粗实线"));
            var trueColor = new GbtDwgLayerRecord
            {
                Name = "真彩色", ColorMethod = "ByColor", Aci = null, Linetype = "PHANTOM", LineWeightHundredthsMm = -3,
                IsLocked = true, IsFrozen = true, IsOff = true,
            };
            trueColor.Classify();
            s.Layers.Add(trueColor);
            s.TextStyles.Add(new GbtDwgTextStyleRecord
            {
                Name = "工程字", FileName = "simplex.shx", BigFontFileName = "gbcbig.shx",
                TextSize = 3.5, XScale = 0.7, ObliquingAngle = 0.2617993877991494,
            });
            s.DimStyles.Add(new GbtDwgDimStyleRecord
            {
                Name = "院标-100", Dimscale = 100, Dimtxt = 3.5, Dimasz = 2.5, Dimexe = 2, Dimexo = 0.625, Dimgap = 0.1,
                Dimtsz = 1.5, Dimdec = 2, Dimtih = true, Dimtoh = false, TextStyleName = "工程字",
            });
            var block = new GbtDwgBlockRecord { Name = "A3标题栏" };
            block.Attributes.Add(new GbtDwgAttrDefRecord { Tag = "图名", Prompt = "输入图名\t:", DefaultValue = "C:\\图\\\"a\"", Order = 0 });
            block.Attributes.Add(new GbtDwgAttrDefRecord { Tag = "NO", Prompt = "", DefaultValue = "1", IsConstant = true, Order = 1 });
            block.Attributes.Add(new GbtDwgAttrDefRecord { Tag = "no", Prompt = "", DefaultValue = "", IsInvisible = true, Order = 2 });
            block.DuplicateTags.Add("NO");
            s.Blocks.Add(block);
            s.AddDiagnostic("LAYER_UNSUPPORTED", GbtDwgDiagnostic.Warning, "真彩色", "颜色不是 ACI");
            s.AddDiagnostic("BLOCK_CONSTANT_ATTRIBUTE", GbtDwgDiagnostic.Info, "A3标题栏", "常量属性");
            return s;
        }

        private static void WriteSample(TempDir t)
        {
            string error;
            Assert.True(GbtDwgPackSnapshot.TryWrite(t.Out, Sample(), out error), error);
        }

        /// <summary>Writes the sample, replaces the first occurrence of <paramref name="from"/>, expects the load to fail.</summary>
        private static void AssertEditRejected(string from, string to, string expected)
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                string json = File.ReadAllText(t.Main, Encoding.UTF8);
                int at = json.IndexOf(from, StringComparison.Ordinal);
                Assert.True(at >= 0, "sample does not contain: " + from);
                File.WriteAllText(t.Main, json.Substring(0, at) + to + json.Substring(at + from.Length), new UTF8Encoding(false));
                AssertLoadFails(t.Out, expected);
            }
        }

        private static void AssertLoadFails(string directory, string expected)
        {
            GbtDwgPackSnapshot loaded;
            string error;
            Assert.False(GbtDwgPackSnapshot.TryLoadSnapshot(directory, out loaded, out error));
            Assert.Null(loaded);
            Assert.StartsWith("读取抽取快照失败：", error);
            Assert.Contains(expected, error);
        }

        private static void AssertWriteFails(string directory, GbtDwgPackSnapshot snapshot, string expected)
        {
            string error;
            Assert.False(GbtDwgPackSnapshot.TryWrite(directory, snapshot, out error));
            Assert.StartsWith("写入抽取快照失败：", error);
            Assert.Contains(expected, error);
        }

        // ------------------------------------------------------------------ round trip

        [Fact]
        public void RoundTrip_PreservesEveryRecordType()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                GbtDwgPackSnapshot s;
                string error;
                Assert.True(GbtDwgPackSnapshot.TryLoadSnapshot(t.Out, out s, out error), error);

                // The serialized form carries every field, so equal bytes mean equal content.
                Assert.Equal(GbtDwgPackSnapshot.Serialize(Sample()), GbtDwgPackSnapshot.Serialize(s));

                Assert.Equal("院标 \"样图\".dwg", s.DrawingName);
                Assert.Equal(2, s.Layers.Count);
                Assert.Equal(1, s.SupportedLayerCount);
                Assert.Equal("STD-粗实线", s.Layers[0].Name);
                Assert.Equal(7, s.Layers[0].Aci);
                Assert.True(s.Layers[0].Supported);
                Assert.Equal("", s.Layers[0].UnsupportedReason);
                Assert.False(s.Layers[1].Aci.HasValue);
                Assert.Equal(-3, s.Layers[1].LineWeightHundredthsMm);
                Assert.True(s.Layers[1].IsLocked && s.Layers[1].IsFrozen && s.Layers[1].IsOff);
                Assert.False(s.Layers[1].IsPlottable);

                GbtDwgTextStyleRecord text = Assert.Single(s.TextStyles);
                Assert.Equal("gbcbig.shx", text.BigFontFileName);
                Assert.Equal(0.2617993877991494, text.ObliquingAngle);

                GbtDwgDimStyleRecord dim = Assert.Single(s.DimStyles);
                Assert.Equal(100.0, dim.Dimscale);
                Assert.Equal(0.1, dim.Dimgap);
                Assert.Equal(2, dim.Dimdec);
                Assert.True(dim.Dimtih);
                Assert.False(dim.Dimtoh);
                Assert.Equal("工程字", dim.TextStyleName);

                GbtDwgBlockRecord block = Assert.Single(s.Blocks);
                Assert.Equal(3, block.Attributes.Count);
                Assert.Equal("输入图名\t:", block.Attributes[0].Prompt);
                Assert.Equal("C:\\图\\\"a\"", block.Attributes[0].DefaultValue);
                Assert.True(block.Attributes[1].IsConstant);
                Assert.True(block.Attributes[2].IsInvisible);
                Assert.Equal(2, block.Attributes[2].Order);
                Assert.Equal("NO", Assert.Single(block.DuplicateTags));

                Assert.Equal(2, s.Diagnostics.Count);
                Assert.Equal("LAYER_UNSUPPORTED", s.Diagnostics[0].Code);
                Assert.Equal(GbtDwgDiagnostic.Warning, s.Diagnostics[0].Severity);
                Assert.Equal("真彩色", s.Diagnostics[0].Target);
            }
        }

        [Fact]
        public void Write_IsDeterministicUtf8WithoutBom_AndLeavesOnlyTheTwoFiles()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                byte[] bytes = File.ReadAllBytes(t.Main);
                Assert.Equal((byte)'{', bytes[0]);
                Assert.Equal((byte)'\n', bytes[bytes.Length - 1]);
                Assert.DoesNotContain((byte)'\r', bytes);
                Assert.Equal(GbtDwgPackSnapshot.Serialize(Sample()), bytes);
                Assert.Equal(2, Directory.GetFileSystemEntries(t.Out).Length);
                Assert.True(File.Exists(t.Report));
            }
        }

        [Fact]
        public void Report_HasCountsUnsupportedItemsAndDiagnostics()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                IDictionary<string, object> report;
                string error;
                Assert.True(GbtJson.TryParsePackBytes(File.ReadAllBytes(t.Report), out report, out error), error);
                var counts = (IDictionary<string, object>)report["counts"];
                Assert.Equal(2L, counts["layers"]);
                Assert.Equal(1L, counts["supportedLayers"]);
                Assert.Equal(3L, counts["attributes"]);
                var layer = (IDictionary<string, object>)Assert.Single((List<object>)report["unsupportedLayers"]);
                Assert.Equal("真彩色", layer["name"]);
                var block = (IDictionary<string, object>)Assert.Single((List<object>)report["unsupportedBlocks"]);
                Assert.Equal("A3标题栏", block["name"]);
                Assert.Equal(2, ((List<object>)report["diagnostics"]).Count);
            }
        }

        [Fact]
        public void EmptySnapshot_RoundTrips()
        {
            using (var t = new TempDir())
            {
                string error;
                Assert.True(GbtDwgPackSnapshot.TryWrite(t.Out, new GbtDwgPackSnapshot(), out error), error);
                GbtDwgPackSnapshot s;
                Assert.True(GbtDwgPackSnapshot.TryLoadSnapshot(t.Out, out s, out error), error);
                Assert.Empty(s.Layers);
                Assert.Empty(s.Blocks);
            }
        }

        // ------------------------------------------------------------------ layer classification

        [Theory]
        [InlineData("STD-中心线", "ByAci", 1, "center", 25, false, true, false)]
        [InlineData("STD-虚线", "ByAci", 255, "DASHED", 211, false, true, false)]
        [InlineData("0", "ByAci", 7, "Continuous", 25, false, false, true)]
        [InlineData("DEFPOINTS", "ByAci", 7, "Continuous", 25, false, false, true)]
        [InlineData("a", "ByColor", null, "Continuous", 25, false, false, false)]
        [InlineData("a", "ByAci", 0, "Continuous", 25, false, false, false)]
        [InlineData("a", "ByAci", 256, "Continuous", 25, false, false, false)]
        [InlineData("a", "ByAci", 7, "PHANTOM", 25, false, false, false)]
        [InlineData("a", "ByAci", 7, "Continuous", 26, false, false, false)]
        [InlineData("a", "ByAci", 7, "Continuous", -3, false, false, false)]
        [InlineData("x|a", "ByAci", 7, "Continuous", 25, true, false, false)]
        public void Classify_AppliesPackLayerLimits(string name, string method, int? aci, string linetype, int weight, bool dependent,
            bool supported, bool system)
        {
            var layer = new GbtDwgLayerRecord
            {
                Name = name, ColorMethod = method, Aci = aci, Linetype = linetype, LineWeightHundredthsMm = weight, IsDependent = dependent,
            };
            layer.Classify();
            Assert.Equal(supported, layer.Supported);
            Assert.Equal(system, layer.IsSystem);
            Assert.Equal(supported, layer.UnsupportedReason.Length == 0);
        }

        // ------------------------------------------------------------------ write: fail closed

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void EmptyPath_IsRejected(string path)
        {
            AssertWriteFails(path, Sample(), "目录不能为空");
            AssertLoadFails(path, "目录不能为空");
        }

        [Fact]
        public void Write_AcceptsExistingEmptyDirectory()
        {
            using (var t = new TempDir())
            {
                Directory.CreateDirectory(t.Out);
                WriteSample(t);
                Assert.True(File.Exists(t.Main));
            }
        }

        [Fact]
        public void Write_RejectsNonEmptyDirectory_AndKeepsItsContent()
        {
            using (var t = new TempDir())
            {
                Directory.CreateDirectory(t.Out);
                string keep = Path.Combine(t.Out, "keep.txt");
                File.WriteAllText(keep, "x");
                AssertWriteFails(t.Out, Sample(), "输出目录不为空");
                Assert.Equal(keep, Assert.Single(Directory.GetFileSystemEntries(t.Out)));
                Assert.Equal("x", File.ReadAllText(keep));
            }
        }

        [Fact]
        public void Write_RejectsSecondExportIntoTheSameDirectory()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                byte[] before = File.ReadAllBytes(t.Main);
                AssertWriteFails(t.Out, new GbtDwgPackSnapshot(), "输出目录不为空");
                Assert.Equal(before, File.ReadAllBytes(t.Main));
            }
        }

        [Fact]
        public void Write_RejectsExistingFileAtTarget()
        {
            using (var t = new TempDir())
            {
                File.WriteAllText(t.Out, "x");
                AssertWriteFails(t.Out, Sample(), "输出路径已存在同名文件");
                Assert.Equal("x", File.ReadAllText(t.Out));
            }
        }

        [Fact]
        public void Write_RejectsNullSnapshot()
        {
            using (var t = new TempDir())
            {
                AssertWriteFails(t.Out, null, "抽取快照为空或不完整");
                Assert.False(Directory.Exists(t.Out));
            }
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Write_RejectsNonFiniteNumbers(double value)
        {
            using (var t = new TempDir())
            {
                GbtDwgPackSnapshot text = Sample();
                text.TextStyles[0].XScale = value;
                AssertWriteFails(t.Out, text, "非有限数值");
                GbtDwgPackSnapshot dim = Sample();
                dim.DimStyles[0].Dimscale = value;
                AssertWriteFails(t.Out, dim, "非有限数值");
                Assert.False(Directory.Exists(t.Out));
            }
        }

        [Fact]
        public void Write_RejectsEveryExceededCap_WithoutTruncating()
        {
            var layers = new GbtDwgPackSnapshot();
            for (int i = 0; i <= GbtDwgPackSnapshot.MaxLayers; i++) layers.Layers.Add(Layer("L" + i));
            var textStyles = new GbtDwgPackSnapshot();
            for (int i = 0; i <= GbtDwgPackSnapshot.MaxTextStyles; i++) textStyles.TextStyles.Add(new GbtDwgTextStyleRecord { Name = "T" + i });
            var dimStyles = new GbtDwgPackSnapshot();
            for (int i = 0; i <= GbtDwgPackSnapshot.MaxDimStyles; i++) dimStyles.DimStyles.Add(new GbtDwgDimStyleRecord { Name = "D" + i });
            var blocks = new GbtDwgPackSnapshot();
            for (int i = 0; i <= GbtDwgPackSnapshot.MaxBlocks; i++) blocks.Blocks.Add(new GbtDwgBlockRecord { Name = "B" + i });
            var attributes = new GbtDwgPackSnapshot();
            attributes.Blocks.Add(new GbtDwgBlockRecord { Name = "B" });
            for (int i = 0; i <= GbtDwgPackSnapshot.MaxAttributesPerBlock; i++)
                attributes.Blocks[0].Attributes.Add(new GbtDwgAttrDefRecord { Tag = "A" + i, Order = i });

            using (var t = new TempDir())
            {
                foreach (GbtDwgPackSnapshot s in new[] { layers, textStyles, dimStyles, blocks, attributes })
                    AssertWriteFails(t.Out, s, "数量超过上限");
                Assert.False(Directory.Exists(t.Out));

                layers.Layers.RemoveAt(0); // exactly at the cap is allowed
                string error;
                Assert.True(GbtDwgPackSnapshot.TryWrite(t.Out, layers, out error), error);
            }
        }

        // ------------------------------------------------------------------ load: fail closed

        [Fact]
        public void Load_RejectsMissingDirectoryAndMissingFile()
        {
            using (var t = new TempDir())
            {
                AssertLoadFails(t.Out, "快照目录不存在");
                Directory.CreateDirectory(t.Out);
                AssertLoadFails(t.Out, "缺少文件：");
            }
        }

        [Fact]
        public void Load_RejectsOversizedFile()
        {
            using (var t = new TempDir())
            {
                Directory.CreateDirectory(t.Out);
                using (var stream = new FileStream(t.Main, FileMode.CreateNew)) stream.SetLength(GbtDwgPackSnapshot.MaxJsonBytes + 1L);
                AssertLoadFails(t.Out, "超过大小上限");
            }
        }

        [Fact]
        public void Load_RejectsInvalidUtf8()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                byte[] bytes = File.ReadAllBytes(t.Main);
                bytes[Array.IndexOf(bytes, (byte)'d')] = 0xFF; // the "d" of drawingName
                File.WriteAllBytes(t.Main, bytes);
                AssertLoadFails(t.Out, "UTF-8");
            }
        }

        [Fact]
        public void Load_RejectsTruncatedJson()
        {
            using (var t = new TempDir())
            {
                WriteSample(t);
                byte[] bytes = File.ReadAllBytes(t.Main);
                Array.Resize(ref bytes, bytes.Length - 3);
                File.WriteAllBytes(t.Main, bytes);
                AssertLoadFails(t.Out, "");
            }
        }

        [Fact]
        public void Load_RejectsArrayOverCap()
        {
            using (var t = new TempDir())
            {
                string error;
                Assert.True(GbtDwgPackSnapshot.TryWrite(t.Out, new GbtDwgPackSnapshot(), out error), error);
                string json = File.ReadAllText(t.Main, Encoding.UTF8);
                string items = string.Join(",", new int[GbtDwgPackSnapshot.MaxTextStyles + 1]);
                string edited = json.Replace("\"textStyles\": []", "\"textStyles\": [" + items + "]");
                Assert.NotEqual(json, edited);
                File.WriteAllText(t.Main, edited, new UTF8Encoding(false));
                AssertLoadFails(t.Out, "数量超过上限");
            }
        }

        [Theory]
        [InlineData("\"snapshotVersion\": 1", "\"snapshotVersion\": 2", "snapshotVersion 缺失或不受支持")]
        [InlineData("\"snapshotVersion\": 1", "\"snapshotVersion\": \"1\"", "snapshotVersion 缺失或不受支持")]
        [InlineData("\"snapshotVersion\": 1,", "", "snapshotVersion 缺失或不受支持")]
        [InlineData("\"snapshotVersion\": 1,", "\"snapshotVersion\": 1, \"snapshotVersion\": 1,", "重复的属性名")]
        [InlineData("\"snapshotVersion\": 1,", "\"snapshotVersion\": 1, \"extra\": 0,", "未知字段 extra")]
        [InlineData("\"aci\": 7,", "\"aci\": 7, \"extra\": 0,", "未知字段 extra")]
        [InlineData("\"aci\": 7,", "", "缺少必填字段 aci")]
        [InlineData("\"textStyles\":", "\"textStylesX\":", "缺少必填字段 textStyles")]
        [InlineData("\"duplicateTags\":", "\"DuplicateTags\":", "字段")]
        public void Load_RejectsWrongVersionAndKeys(string from, string to, string expected)
        {
            AssertEditRejected(from, to, expected);
        }

        [Theory]
        [InlineData("\"aci\": 7", "\"aci\": \"7\"", "32 位整数")]
        [InlineData("\"aci\": 7", "\"aci\": 7.5", "32 位整数")]
        [InlineData("\"dimdec\": 2", "\"dimdec\": 4294967296", "32 位整数")]
        [InlineData("\"isPlottable\": true", "\"isPlottable\": 1", "布尔值")]
        [InlineData("\"linetype\": \"Continuous\"", "\"linetype\": null", "字符串")]
        [InlineData("\"xScale\": 0.7", "\"xScale\": \"0.7\"", "有限数值")]
        [InlineData("\"xScale\": 0.7", "\"xScale\": NaN", "")]
        [InlineData("\"xScale\": 0.7", "\"xScale\": Infinity", "")]
        [InlineData("\"xScale\": 0.7", "\"xScale\": 1e999", "")]
        [InlineData("\"severity\": \"warning\"", "\"severity\": \"fatal\"", "severity 必须是")]
        [InlineData("\"supported\": true", "\"supported\": false", "与图层数据不一致")]
        [InlineData("\"aci\": 7", "\"aci\": 300", "与图层数据不一致")]
        public void Load_RejectsInvalidValues(string from, string to, string expected)
        {
            AssertEditRejected(from, to, expected);
        }
    }
}
