using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S1a: fail-closed standard pack loading via the public TryReadManifest / TryLoad entry points.</summary>
    public sealed class GbtPackLoaderTests
    {
        private static string J(string s) { return GbtPackFixture.J(s); }

        private static GbtStandardPack LoadOk(GbtPackFixture fx, Version plugin = null)
        {
            GbtStandardPack pack;
            string error;
            bool ok = GbtPackLoader.TryLoad(fx.Root, plugin, out pack, out error);
            Assert.True(ok, "TryLoad failed: " + error);
            Assert.Null(error);
            Assert.NotNull(pack);
            return pack;
        }

        private static void LoadFails(GbtPackFixture fx, string expectedFragment, Version plugin = null)
        {
            GbtStandardPack pack;
            string error;
            bool ok = GbtPackLoader.TryLoad(fx.Root, plugin, out pack, out error);
            Assert.False(ok, "TryLoad unexpectedly succeeded; expected: " + expectedFragment);
            Assert.Null(pack);
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Contains(expectedFragment, error);
        }

        private static void ManifestFails(GbtPackFixture fx, string expectedFragment, Version plugin = null)
        {
            GbtPackManifest manifest;
            string error;
            Assert.False(GbtPackLoader.TryReadManifest(fx.Root, plugin, out manifest, out error));
            Assert.Null(manifest);
            Assert.Contains(expectedFragment, error);
            LoadFails(fx, expectedFragment, plugin);
        }

        // ------------------------------------------------------------------ positive

        [Fact]
        public void ValidPack_LoadsWithChineseNamesAndCustomLayers()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack p = LoadOk(fx);
                Assert.False(p.IsBuiltin);
                Assert.Equal("acme.std-pack", p.Manifest.Id);
                Assert.Equal("某设计院机械建筑标准", p.Manifest.Name);
                Assert.Equal(new Version(1, 0, 0), p.Manifest.Version);
                Assert.Equal(new[] { "机械", "建筑" }, p.GetDisciplines().Select(d => d.Name).ToArray());
                Assert.Equal("JZ", p.GetDiscipline("建筑").Code);
                Assert.Equal("机械", p.GetDiscipline("不存在的专业").Name);
                Assert.Equal(12, p.GetDiscipline("机械").Fields.Length);
                Assert.Equal("机械字段1", p.GetDiscipline("机械").Fields[0]);

                List<GbtLayerSpec> common = p.GetCommonLayers();
                Assert.Equal(new[] { "STD-粗实线", "STD-中心线" }, common.Select(l => l.Name).ToArray());
                Assert.Equal(GbtLayerCatalog.Center, common[1].Linetype); // canonicalised from "center"
                Assert.Equal(2, p.GetLayers("机械").Count);
                List<GbtLayerSpec> jz = p.GetLayers("建筑");
                Assert.Equal(3, jz.Count);
                Assert.Equal("STD-墙体", jz[2].Name);
                Assert.Equal(70, jz[2].LineWeightHundredthsMm);
                Assert.Equal(new[] { "建筑" }, p.GetDisciplinesWithAddOns());

                Assert.Equal(GbtValidation.FontModeTtf, p.TextStyle.FontMode);
                Assert.Equal("仿宋_GB2312.ttf", p.TextStyle.TtfFontFile);
                Assert.False(p.DimStyle.AlignDimTextWithDimensionLine);
                Assert.Single(p.CheckRules);
                Assert.Equal("warning", p.CheckRules[0].Severity);
                Assert.Empty(p.TitleBlocks);

                // No discipline restricts papers/scales -> full catalog lists.
                Assert.Equal(GbtCatalog.Papers.Length, p.SupportedPapers.Length);
                Assert.Equal(GbtCatalog.FramePapers.Length, p.SupportedFramePapers.Length);
                Assert.Equal(GbtCatalog.RecommendedScales, p.RecommendedScales);
            }
        }

        [Fact]
        public void ValidPack_DimOverridesApplied()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack p = LoadOk(fx);
                PaperSpec a3 = GbtCatalog.GetPaper("A3");
                DisciplineSpec jz = p.GetDiscipline("建筑");
                DimPreset builtin = GbtCatalog.GetDimPreset(jz, a3, 100);
                DimPreset packed = p.GetDimPreset(jz, a3, 100);
                Assert.Equal(builtin.TextHeight, packed.TextHeight);
                Assert.Equal(Math.Round(packed.TextHeight * 1.0, 1), packed.ArrowSize);
                Assert.Equal(Math.Round(packed.TextHeight * 0.5, 1), packed.TickSize);
                Assert.Equal(builtin.ExtendBeyond, packed.ExtendBeyond);
            }
        }

        [Fact]
        public void ShxStyle_Loads()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("styles.json", J("{'text':{'fontMode':'SHX','ttfFontFile':'simfang.ttf','shxFontFile':'gbenor.shx','bigFontFile':''}}"));
                GbtStandardPack p = LoadOk(fx);
                Assert.Equal(GbtValidation.FontModeShx, p.TextStyle.FontMode);
                Assert.Equal("", p.TextStyle.BigFontFile);
                Assert.Null(p.DimStyle.ArrowScale);

                GbtSettings s = GbtSettings.CreateDefault();
                p.ApplyTextDefaults(s);
                Assert.Equal("SHX", s.FontMode);
                Assert.Equal("gbenor.shx", s.ShxFontFile);
            }
        }

        [Fact]
        public void FramesAndThumbnails_Resolve()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/A3横式.dwg");
                fx.AddResource("thumbnails/A3横式.png");
                fx.AddResource("symbols/粗糙度.DWG");
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a3-h','discipline':'机械','framePath':'frames/A3横式.dwg'," +
                    "'thumbnailPath':'thumbnails/A3横式.png','mapping':{'图号':'DRAWING_NO'}}]}"));
                GbtStandardPack p = LoadOk(fx);
                Assert.Single(p.TitleBlocks);
                Assert.Equal("frames/A3横式.dwg", p.TitleBlocks[0].FramePath);
                Assert.Equal("thumbnails/A3横式.png", p.TitleBlocks[0].ThumbnailPath);
                Assert.True(p.TitleBlocks[0].HasMapping);
                Assert.Equal(8, p.Manifest.Files.Count);
            }
        }

        [Fact]
        public void BomOnManifestAndCoreFile_Accepted()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("layers.json", GbtPackFixture.DefaultLayers, bom: true);
                fx.ManifestBom = true;
                fx.WriteManifest();
                LoadOk(fx);
            }
        }

        [Fact]
        public void DoubleBom_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("checks.json", "\uFEFF" + GbtPackFixture.DefaultChecks, bom: true);
                LoadFails(fx, "checks.json");
            }
        }

        [Fact]
        public void UppercaseHashes_NormalisedToLowercase()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.UppercaseHashes = true;
                fx.WriteManifest();
                GbtStandardPack p = LoadOk(fx);
                Assert.All(p.Manifest.Files, f => Assert.Equal(f.Sha256.ToLowerInvariant(), f.Sha256));
            }
        }

        [Fact]
        public void TryReadManifest_ReturnsValidatedManifest()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtPackManifest m;
                string error;
                Assert.True(GbtPackLoader.TryReadManifest(fx.Root, null, out m, out error), error);
                Assert.Equal(1, m.SchemaVersion);
                Assert.Equal("机械", m.DefaultDiscipline);
                Assert.Equal(new Version(1, 5, 0), m.MinPluginVersion);
                Assert.Equal(GbtPackFixture.CoreFiles, m.Files.Select(f => f.Path).ToArray());
                Assert.Equal(fx.Hash("layers.json"), m.Files[1].Sha256);
            }
        }

        [Fact]
        public void RecommendedScalesAndPapers_PackLevelUnion()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" +
                    GbtPackFixture.Discipline("机械", "JX", ",'papers':['A3','A4'],'recommendedScales':[5,1,2.5]") + "," +
                    GbtPackFixture.Discipline("建筑", "JZ", ",'framePapers':['A1+1/4'],'recommendedScales':[100,5]") + "]}");
                GbtStandardPack p = LoadOk(fx);
                Assert.Equal(new[] { "A4", "A3" }, p.SupportedPapers.Select(x => x.Name).ToArray()); // catalog order
                Assert.Equal(new[] { "A1+1/4" }, p.SupportedFramePapers.Select(x => x.Name).ToArray());
                Assert.Equal(new double[] { 1, 2.5, 5, 100 }, p.RecommendedScales);
            }
        }

        // ------------------------------------------------------------------ manifest negatives

        [Theory]
        [InlineData("2")]
        [InlineData("\"1\"")]
        [InlineData("1.0")]
        [InlineData("true")]
        public void SchemaVersion_MustBeInteger1(string raw)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("schemaVersion", raw);
                ManifestFails(fx, "schemaVersion");
            }
        }

        [Fact]
        public void SchemaVersion_Missing_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("schemaVersion", null);
                ManifestFails(fx, "schemaVersion");
            }
        }

        [Fact]
        public void BuiltinId_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("id", "\"builtin-gb\"");
                ManifestFails(fx, "保留 id");
            }
        }

        [Theory]
        [InlineData("con")]
        [InlineData("nul")]
        [InlineData("com1")]
        [InlineData("lpt9.pack")]
        [InlineData("Acme")]
        [InlineData("-acme")]
        [InlineData("acme..std")]
        [InlineData("acme/std")]
        [InlineData("")]
        public void InvalidId_Rejected(string id)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("id", GbtPackFixture.Quote(id));
                ManifestFails(fx, "id");
            }
        }

        [Fact]
        public void Name_BlankOrTooLong_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("name", "\"   \"");
                ManifestFails(fx, "name");
                fx.SetManifestField("name", GbtPackFixture.Quote(new string('名', 129)));
                ManifestFails(fx, "name");
            }
        }

        [Theory]
        [InlineData("1.0")]
        [InlineData("1.0.0.0")]
        [InlineData("01.0.0")]
        [InlineData("1.0.x")]
        [InlineData("v1.0.0")]
        public void Version_MustBeStrictThreePart(string v)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("version", GbtPackFixture.Quote(v));
                ManifestFails(fx, "version");
            }
        }

        [Fact]
        public void MinPluginVersion_TooHigh_Rejected_ButAcceptedByNewerPlugin()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("minPluginVersion", "\"1.6.0\"");
                ManifestFails(fx, "需要插件版本");
                LoadOk(fx, new Version(1, 6, 0));
            }
        }

        [Fact]
        public void Disciplines_Problems_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("disciplines", "[]");
                ManifestFails(fx, "disciplines");

                fx.SetManifestField("disciplines", "[\"机械\",\"建筑\",\"机械\"]");
                ManifestFails(fx, "重复");

                fx.SetManifestField("disciplines", "[\"机械\",\"建筑\"]");
                fx.SetManifestField("defaultDiscipline", "\"电气\"");
                ManifestFails(fx, "defaultDiscipline");
            }
        }

        [Fact]
        public void Disciplines_MustMatchDisciplinesJson()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("disciplines", "[\"机械\"]");
                LoadFails(fx, "不一致");
            }
        }

        [Fact]
        public void MissingCoreFile_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.Declared.Remove("checks.json");
                fx.WriteManifest();
                ManifestFails(fx, "缺少核心文件 checks.json");
            }
        }

        [Fact]
        public void DeclaredFileMissingOnDisk_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.Declared.Add("frames/missing.dwg");
                fx.WriteManifest();
                LoadFails(fx, "缺少文件");
            }
        }

        [Fact]
        public void DuplicatePathDifferingInCase_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/a.dwg");
                fx.AddResource("frames/A.DWG", declare: false);
                fx.Declared.Add("frames/A.DWG");
                fx.WriteManifest();
                ManifestFails(fx, "重复");
            }
        }

        [Fact]
        public void ManifestListingItself_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.Declared.Add("manifest.json");
                fx.WriteManifest();
                ManifestFails(fx, "manifest.json 本身");
            }
        }

        [Theory]
        [InlineData("frames/a.txt")]
        [InlineData("docs/a.dwg")]
        [InlineData("Frames/a.dwg")]
        [InlineData("a.png")]
        public void DisallowedExtraFile_Rejected(string path)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource(path);
                ManifestFails(fx, "不允许的文件");
            }
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
        public void BadSha256Format_Rejected(string sha)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.HashOverrides["layers.json"] = sha;
                fx.WriteManifest();
                ManifestFails(fx, "sha256");
            }
        }

        [Fact]
        public void TooManyFiles_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                for (int i = 0; i < GbtPackLoader.MaxFiles; i++) fx.Declared.Add("symbols/s" + i + ".dwg");
                fx.WriteManifest();
                ManifestFails(fx, "files 超过");
            }
        }

        [Fact]
        public void MissingDirectory_Rejected()
        {
            GbtStandardPack pack;
            string error;
            Assert.False(GbtPackLoader.TryLoad(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gbtpack-none-" + Guid.NewGuid().ToString("N")), null, out pack, out error));
            Assert.Null(pack);
            Assert.Contains("不存在", error);
            Assert.False(GbtPackLoader.TryLoad(null, null, out pack, out error));
            Assert.False(string.IsNullOrEmpty(error));
        }

        // ------------------------------------------------------------------ integrity

        [Fact]
        public void TamperedFile_Rejected_ThenFixedHashPasses()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.Tamper("styles.json");
                LoadFails(fx, "SHA-256 校验失败");
                fx.WriteManifest();
                LoadOk(fx);
            }
        }

        [Fact]
        public void TamperedResource_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("thumbnails/x.png");
                fx.Tamper("thumbnails/x.png");
                LoadFails(fx, "thumbnails/x.png");
            }
        }

        [Fact]
        public void IntegrityCheckedBeforeParsing()
        {
            using (var fx = new GbtPackFixture())
            {
                // An unparsable resource-free core file that is also tampered must report the hash, not the JSON error.
                fx.WriteJson("checks.json", "{ not json");
                fx.Tamper("checks.json");
                LoadFails(fx, "SHA-256 校验失败");
            }
        }

        // ------------------------------------------------------------------ JSON strictness

        [Fact]
        public void DuplicateKey_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("checks.json", J("{'items':[{'id':'a','severity':'info','enabled':true,'enabled':false}]}"));
                LoadFails(fx, "重复的属性名");
            }
        }

        [Fact]
        public void DuplicateKeyDifferingInCase_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.SetManifestField("Name", "\"x\"");
                ManifestFails(fx, "重复的属性名");
            }
        }

        [Theory]
        [InlineData("'decimals':'2'", "decimals")]
        [InlineData("'decimals':1.5", "decimals")]
        [InlineData("'useSlashTicks':'true'", "useSlashTicks")]
        [InlineData("'useSlashTicks':1", "useSlashTicks")]
        [InlineData("'textFactor':'10'", "textFactor")]
        [InlineData("'decimals':5", "decimals")]
        [InlineData("'textFactor':0", "textFactor")]
        [InlineData("'textFactor':10.5", "textFactor")]
        public void DisciplineFieldTypes_NoCoercion(string replacement, string fragment)
        {
            using (var fx = new GbtPackFixture())
            {
                string key = replacement.Substring(1, replacement.IndexOf('\'', 1) - 1);
                string original = key == "decimals" ? "'decimals':2" : key == "textFactor" ? "'textFactor':1" : "'useSlashTicks':false";
                string jx = GbtPackFixture.Discipline("机械", "JX").Replace(J(original), J(replacement));
                Assert.Contains(J(replacement), jx);
                fx.WriteJson("disciplines.json", "{\"items\":[" + jx + "," + GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                LoadFails(fx, fragment);
            }
        }

        [Fact]
        public void LayerAciAsString_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "'10'") + "]}");
                LoadFails(fx, "aci");
            }
        }

        [Fact]
        public void DisciplineProblems_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "JX") + "," + GbtPackFixture.Discipline("建筑", "JX") + "]}");
                LoadFails(fx, "重复");

                fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "J X") + "," + GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                LoadFails(fx, "code");

                fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "JX", ",'papers':['B5']") + "," + GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                LoadFails(fx, "未知图幅");

                fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "JX", ",'recommendedScales':[-1]") + "," + GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                LoadFails(fx, "recommendedScales");

                string eleven = GbtPackFixture.Discipline("机械", "JX").Replace(",\"机械字段12\"", "");
                fx.WriteJson("disciplines.json", "{\"items\":[" + eleven + "," + GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                LoadFails(fx, "12");
            }
        }

        // ------------------------------------------------------------------ layers

        [Theory]
        [InlineData("STD/A", "非法字符")]
        [InlineData("STD:A", "非法字符")]
        [InlineData("0", "系统图层")]
        [InlineData("defpoints", "系统图层")]
        [InlineData("GBT-图框", "保留图层")]
        [InlineData("gbt-标题栏", "保留图层")]
        [InlineData(" STD-A", "首尾空白")]
        public void InvalidLayerName_Rejected(string name, string fragment)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer(name) + "]}");
                LoadFails(fx, fragment);
            }
        }

        [Fact]
        public void LayerPropertyProblems_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "7", "'HIDDEN'") + "]}");
                LoadFails(fx, "不支持的线型");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "7", "'Continuous'", "33") + "]}");
                LoadFails(fx, "不是标准线宽");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "0") + "]}");
                LoadFails(fx, "aci");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "256") + "]}");
                LoadFails(fx, "aci");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A", "7", "'Continuous'", "25", "'yes'") + "]}");
                LoadFails(fx, "isPlottable");

                fx.WriteJson("layers.json", "{\"common\":[]}");
                LoadFails(fx, "common 不能为空");
            }
        }

        [Fact]
        public void DuplicateLayers_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A") + "," + GbtPackFixture.Layer("std-a") + "]}");
                LoadFails(fx, "重复");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A") + "],\"groups\":[{\"discipline\":\"建筑\",\"layers\":[" +
                    GbtPackFixture.Layer("STD-A") + "]}]}");
                LoadFails(fx, "重复");

                fx.WriteJson("layers.json", "{\"common\":[" + GbtPackFixture.Layer("STD-A") + "],\"groups\":[{\"discipline\":\"电气\",\"layers\":[" +
                    GbtPackFixture.Layer("STD-B") + "]}]}");
                LoadFails(fx, "未知专业");
            }
        }

        // ------------------------------------------------------------------ styles

        [Theory]
        [InlineData("{'text':{'fontMode':'ttf','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "fontMode")]
        [InlineData("{'text':{'fontMode':'TrueType','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "fontMode")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'fonts/simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "ttfFontFile")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'C:\\\\Windows\\\\Fonts\\\\simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "ttfFontFile")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':' simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "ttfFontFile")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'simfang.shx','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}}", "ttfFontFile")]
        [InlineData("{'text':{'fontMode':'SHX','ttfFontFile':'simfang.ttf','shxFontFile':'..\\\\simplex.shx','bigFontFile':'gbcbig.shx'}}", "shxFontFile")]
        [InlineData("{'text':{'fontMode':'SHX','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.ttf'}}", "bigFontFile")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'},'dimension':{'alignDimTextWithDimensionLine':true}}", "DIMTIH=1/DIMTOH=1")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'},'dimension':{'arrowScale':0}}", "arrowScale")]
        [InlineData("{'text':{'fontMode':'TTF','ttfFontFile':'simfang.ttf','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'},'dimension':{'tickScale':'0.7'}}", "tickScale")]
        public void InvalidStyles_Rejected(string singleQuotedJson, string fragment)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("styles.json", J(singleQuotedJson));
                LoadFails(fx, fragment);
            }
        }

        [Fact]
        public void AlignFalse_Accepted()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("styles.json", J("{'text':{'fontMode':'TTF','ttfFontFile':'simfang.ttc','shxFontFile':'simplex.shx','bigFontFile':'gbcbig.shx'}," +
                    "'dimension':{'alignDimTextWithDimensionLine':false,'decimals':1}}"));
                GbtStandardPack p = LoadOk(fx);
                Assert.Equal(1, p.DimStyle.Decimals);
                Assert.Equal(1, p.GetDimPreset(p.GetDiscipline("机械"), GbtCatalog.GetPaper("A4"), 1).Decimals);
            }
        }

        // ------------------------------------------------------------------ titleblocks / checks

        [Fact]
        public void TitleBlockAndCheckProblems_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'电气'}]}"));
                LoadFails(fx, "未知专业");

                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'机械'},{'id':'A','discipline':'机械'}]}"));
                LoadFails(fx, "重复");

                fx.WriteJson("titleblocks.json", J("{'items':[]}"));
                fx.WriteJson("checks.json", J("{'items':[{'id':'a','severity':'fatal','enabled':true}]}"));
                LoadFails(fx, "severity");

                fx.WriteJson("checks.json", J("{'items':[{'id':'a','severity':'error','enabled':'true'}]}"));
                LoadFails(fx, "enabled");

                fx.WriteJson("checks.json", J("{'items':[{'id':' ','severity':'error','enabled':true}]}"));
                LoadFails(fx, "id");

                fx.WriteJson("checks.json", J("{'items':[]}"));
                LoadOk(fx);
            }
        }

        // ------------------------------------------------------------------ paths

        [Theory]
        [InlineData("../secret.json", "'..'")]
        [InlineData("frames/../../secret.dwg", "'..'")]
        [InlineData("./frames/a.dwg", "'.'")]
        [InlineData("C:\\\\secret\\\\a.dwg", "'/'")]
        [InlineData("C:/secret/a.dwg", "':'")]
        [InlineData("frames\\\\a.dwg", "'/'")]
        [InlineData("/frames/a.dwg", "绝对路径")]
        [InlineData("//server/share/a.dwg", "绝对路径")]
        [InlineData("frames//a.dwg", "空路径段")]
        [InlineData("frames/a.dwg.", "结尾")]
        [InlineData("frames /a.dwg", "结尾")]
        [InlineData("frames/con.dwg", "设备名")]
        public void UnsafeManifestPath_Rejected(string jsonPath, string fragment)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteManifest();
                string files = "[" + string.Join(",", GbtPackFixture.CoreFiles.Select(c =>
                    "{\"path\":\"" + c + "\",\"sha256\":\"" + fx.Hash(c) + "\"}")) +
                    ",{\"path\":\"" + jsonPath + "\",\"sha256\":\"" + new string('a', 64) + "\"}]";
                fx.SetManifestField("files", files);
                ManifestFails(fx, fragment);
            }
        }

        [Theory]
        [InlineData("../secret.dwg", "'..'")]
        [InlineData("C:\\\\frames\\\\a.dwg", "'/'")]
        [InlineData("frames\\\\a.dwg", "'/'")]
        [InlineData("frames/a.png", ".dwg")]
        public void UnsafeFramePath_Rejected(string jsonPath, string fragment)
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/a.dwg");
                fx.AddResource("frames/a.png");
                fx.WriteJson("titleblocks.json", "{\"items\":[{\"id\":\"a\",\"discipline\":\"机械\",\"framePath\":\"" + jsonPath + "\"}]}");
                LoadFails(fx, fragment);
            }
        }

        [Fact]
        public void UndeclaredFramePath_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/a.dwg", declare: false);
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'机械','framePath':'frames/a.dwg'}]}"));
                LoadFails(fx, "未在 manifest.json files 中声明");

                fx.Declared.Add("frames/a.dwg");
                fx.WriteManifest();
                LoadOk(fx);
            }
        }

        [Fact]
        public void UndeclaredThumbnail_Rejected()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("thumbnails/a.png", declare: false);
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'机械','thumbnailPath':'thumbnails/a.png'}]}"));
                LoadFails(fx, "未在 manifest.json files 中声明");
            }
        }

        // ------------------------------------------------------------------ R1-04: discipline names must be CAD-safe

        /// <summary>Bad discipline names and the error fragment each must produce.</summary>
        internal static readonly string[][] IllegalDisciplineNames =
        {
            new[] { "结构/土建", "CAD 非法字符" },
            new[] { "结构:一", "CAD 非法字符" },
            new[] { "结构*号", "CAD 非法字符" },
            new[] { "结构\\A", "CAD 非法字符" },
            new[] { "结构<A>", "CAD 非法字符" },
            new[] { "结构\"A", "CAD 非法字符" },
            new[] { "结构;A", "CAD 非法字符" },
            new[] { "结构?A", "CAD 非法字符" },
            new[] { "结构|A", "CAD 非法字符" },
            new[] { "结构,A", "CAD 非法字符" },
            new[] { "结构=A", "CAD 非法字符" },
            new[] { "结构`A", "CAD 非法字符" },
            new[] { "结构\u0001A", "控制字符" },
            new[] { "结构\tA", "控制字符" },
            new[] { new string('结', GbtPackLoader.MaxDisciplineNameLength + 1), "超过 128 个字符" },
        };

        internal static readonly string[] LegalExtraDisciplineNames = { "院标结构", "给排水", "暖通空调" };

        /// <summary>JSON string literal with every character the JSON grammar requires escaped (incl. control chars).</summary>
        internal static string JsonQuote(string s)
        {
            var sb = new System.Text.StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        internal static string DisciplineItem(string name, string code)
        {
            return "{\"name\":" + JsonQuote(name) + ",\"code\":\"" + code + "\",\"fields\":" + GbtPackFixture.Fields("F") +
                   ",\"decimals\":2,\"textFactor\":1,\"useSlashTicks\":false}";
        }

        /// <summary>Adds <paramref name="name"/> as a third discipline to disciplines.json and (optionally) manifest.disciplines.</summary>
        internal static void WithExtraDiscipline(GbtPackFixture fx, string name, bool inManifest = true)
        {
            fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "JX") + "," +
                GbtPackFixture.Discipline("建筑", "JZ") + "," + DisciplineItem(name, "YB") + "]}");
            if (inManifest) fx.SetManifestField("disciplines", "[\"机械\",\"建筑\"," + JsonQuote(name) + "]");
        }

        [Fact]
        public void DisciplineName_IllegalInManifestAndDisciplinesJson_Rejected_R1_04()
        {
            foreach (string[] c in IllegalDisciplineNames)
            {
                using (var fx = new GbtPackFixture())
                {
                    // Consistent manifest + disciplines.json: the manifest itself is rejected.
                    WithExtraDiscipline(fx, c[0]);
                    ManifestFails(fx, c[1]);
                }
                using (var fx = new GbtPackFixture())
                {
                    // disciplines.json only: rejected by name validation, not by the manifest consistency check.
                    WithExtraDiscipline(fx, c[0], inManifest: false);
                    LoadFails(fx, c[1]);
                    LoadFails(fx, "disciplines.json");
                }
            }
        }

        [Fact]
        public void DefaultDiscipline_Illegal_Rejected_R1_04()
        {
            foreach (string[] c in IllegalDisciplineNames)
            {
                using (var fx = new GbtPackFixture())
                {
                    fx.SetManifestField("defaultDiscipline", JsonQuote(c[0]));
                    ManifestFails(fx, "defaultDiscipline");
                    ManifestFails(fx, c[1]);
                }
            }
        }

        [Fact]
        public void DisciplineName_CaseInsensitiveDuplicates_Rejected_R1_04()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" + DisciplineItem("Arch", "A1") + "," + DisciplineItem("ARCH", "A2") + "]}");
                fx.SetManifestField("disciplines", "[\"Arch\",\"ARCH\"]");
                fx.SetManifestField("defaultDiscipline", "\"Arch\"");
                ManifestFails(fx, "重复");

                fx.SetManifestField("disciplines", "[\"Arch\"]");
                LoadFails(fx, "重复"); // disciplines.json alone
            }
        }

        [Fact]
        public void DisciplineName_LegalNames_Load_R1_04()
        {
            foreach (string name in LegalExtraDisciplineNames)
            {
                using (var fx = new GbtPackFixture())
                {
                    WithExtraDiscipline(fx, name);
                    GbtStandardPack p = LoadOk(fx);
                    Assert.True(p.HasDiscipline(name));
                }
            }

            using (var fx = new GbtPackFixture())
            {
                string longest = new string('结', GbtPackLoader.MaxDisciplineNameLength);
                WithExtraDiscipline(fx, longest);
                Assert.True(LoadOk(fx).HasDiscipline(longest)); // boundary: exactly 128 characters
            }
        }

        [Fact]
        public void DisciplineName_AllBuiltinNames_PassValidation_AndLoad_R1_04()
        {
            DisciplineSpec[] builtin = GbtCatalog.GetBuiltinDisciplines();
            Assert.NotEmpty(builtin);
            var names = new List<string>();
            var items = new List<string>();
            for (int i = 0; i < builtin.Length; i++)
            {
                string error;
                Assert.True(GbtPackLoader.IsValidDisciplineName(builtin[i].Name, out error), builtin[i].Name + "：" + error);
                names.Add(JsonQuote(builtin[i].Name));
                items.Add(DisciplineItem(builtin[i].Name, "B" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            foreach (string addOn in GbtLayerCatalog.GetBuiltinDisciplinesWithAddOns())
            {
                string error;
                Assert.True(GbtPackLoader.IsValidDisciplineName(addOn, out error), addOn + "：" + error);
            }
            Assert.Contains(builtin, d => d.Name == "机械");
            Assert.Contains(builtin, d => d.Name == "建筑");

            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" + string.Join(",", items) + "]}");
                fx.SetManifestField("disciplines", "[" + string.Join(",", names) + "]");
                GbtStandardPack p = LoadOk(fx);
                foreach (DisciplineSpec d in builtin) Assert.True(p.HasDiscipline(d.Name), d.Name);
            }
        }
    }
}
