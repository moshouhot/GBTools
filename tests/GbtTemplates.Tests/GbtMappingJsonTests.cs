using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S2a: titleblocks.json V1/V2 parsing and canonical standalone export (A10–A13).</summary>
    public class GbtMappingJsonTests
    {
        private static string J(string s) { return GbtPackFixture.J(s); }

        private static GbtStandardPack LoadOk(GbtPackFixture fx)
        {
            GbtStandardPack pack;
            string error;
            Assert.True(GbtPackLoader.TryLoad(fx.Root, null, out pack, out error), error);
            Assert.NotNull(pack);
            return pack;
        }

        private static void LoadFails(GbtPackFixture fx, string fragment)
        {
            GbtStandardPack pack;
            string error;
            Assert.False(GbtPackLoader.TryLoad(fx.Root, null, out pack, out error));
            Assert.Null(pack);
            Assert.Contains(fragment, error);
        }

        private static GbtMappingCatalog ParseOk(string json, GbtMappingParseContext ctx = null)
        {
            GbtMappingCatalog catalog;
            string error;
            Assert.True(GbtMappingJson.TryParse(json, ctx ?? GbtMappingParseContext.Standalone, out catalog, out error), error);
            return catalog;
        }

        private static List<string> Keys(GbtMappingRule rule)
        {
            var keys = new List<string>(rule.TagCandidates.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        private static GbtMappingRule ExportRule(string framePath = null)
        {
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "DrawingNo", new[] { "TH", "DWG_NO" } },
                { "Designer", new[] { "SJ" } },
                { "MaterialMark", new[] { "CL" } },
            };
            var match = new GbtBlockMatcher(new[] { "ACME-A3", "名称\"引号\\" }, new[] { "ACME-*" }, new[] { "TH" });
            return new GbtMappingRule("acme-a3", "机械", framePath, null, 10, match, map);
        }

        private static readonly GbtSemanticFieldDef[] ExportCustom =
        {
            new GbtSemanticFieldDef("MaterialMark", "材料标记", false),
            new GbtSemanticFieldDef("Unused", "未使用", false),
        };

        // ------------------------------------------------------------------ A10

        [Fact]
        public void A10_V1_LoadsThroughTryLoad()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/a3.dwg");
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'tb-a3','discipline':'机械','framePath':'frames/a3.dwg','note':'ignored'," +
                    "'mapping':{'图号':'TH','设计':' SJ ','材料':'CL','比例':' '}},{'id':'tb-a2','discipline':'建筑'}]}"));
                GbtStandardPack pack = LoadOk(fx);

                Assert.Equal(2, pack.MappingRules.Count);
                Assert.Equal(2, pack.TitleBlocks.Count);
                GbtMappingRule r = pack.MappingRules[0];
                Assert.Same(r, pack.TitleBlocks[0].Rule);
                Assert.True(r.IsLegacyV1);
                Assert.False(r.IsBuiltin);
                Assert.Null(r.Match);
                Assert.Equal(0, r.Priority);
                Assert.Equal("frames/a3.dwg", r.FramePath);
                Assert.True(pack.TitleBlocks[0].HasMapping);
                Assert.False(pack.TitleBlocks[1].HasMapping);
                Assert.Equal(new[] { "Designer", "DrawingNo", "材料" }, Keys(r).ToArray()); // 比例 ' ' skipped
                Assert.Equal("TH", r.TagCandidates["DrawingNo"][0]);
                Assert.Equal("SJ", r.TagCandidates["Designer"][0]);
                Assert.Empty(pack.CustomFields);
                Assert.Empty(pack.SymbolRefs);

                // A V1 item has no match: it never captures blocks by itself.
                var block = new GbtBlockSnapshot("tb-a3", "tb-a3", new[] { new GbtAttributeSample("TH", null, "1", true, true, false) });
                Assert.Equal(GbtMatchStatus.NoMatch, GbtAttributeMapping.Resolve(block, pack.MappingRules, "机械").Status);

                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'机械','mapping':{'图号':1}}]}"));
                LoadFails(fx, "mapping 的值必须是字符串");
                fx.WriteJson("titleblocks.json", J("{'items':[{'id':'a','discipline':'电气'}]}"));
                LoadFails(fx, "未知专业");
            }
        }

        // ------------------------------------------------------------------ A11

        [Fact]
        public void A11_V2_Positive()
        {
            var ctx = new GbtMappingParseContext(new[] { "机械" }, null, null);
            GbtMappingCatalog c = ParseOk(J("{'mappingVersion':2,'metadata':{'generator':'x'}," +
                "'customFields':[{'key':'MaterialMark','label':' 材料标记 '}]," +
                "'items':[{'id':'r1','discipline':'机械','priority':-1000,'match':{'exactNames':['TK-A3'],'patterns':['TK-*'],'allTags':['TH']}," +
                "'mapping':{'drawingno':['TH','DWG_NO'],'materialmark':['CL']}},{'id':'r2','match':{'allTags':['XH']}}],'symbols':[]}"), ctx);

            Assert.Equal(2, c.MappingVersion);
            Assert.Single(c.CustomFields);
            Assert.Equal("材料标记", c.CustomFields[0].Label);
            Assert.Equal(2, c.Rules.Count);
            GbtMappingRule r = c.Rules[0];
            Assert.False(r.IsLegacyV1);
            Assert.Equal(-1000, r.Priority);
            Assert.Equal(new[] { "DrawingNo", "MaterialMark" }, Keys(r).ToArray()); // canonical key casing
            Assert.Equal(new[] { "TH", "DWG_NO" }, new List<string>(r.TagCandidates["DrawingNo"]).ToArray());
            Assert.Equal("TK-A3", r.Match.ExactNames[0]);
            Assert.Equal("TH", r.Match.AllTags[0]);
            Assert.Null(c.Rules[1].Discipline);
            Assert.False(c.Rules[1].HasMapping);
            Assert.Empty(c.Symbols);
        }

        [Fact]
        public void A11_V2_LoadsFramesAndSymbols()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("frames/a3.dwg");
                fx.AddResource("symbols/s1.dwg");
                fx.AddResource("thumbnails/s1.png");
                fx.WriteJson("titleblocks.json", J("{'mappingVersion':2,'items':[{'id':'a3','discipline':'机械','framePath':'frames/a3.dwg'," +
                    "'mapping':{'DrawingNo':['TH']}}],'symbols':[{'id':'s1','name':'焊缝','symbolPath':'symbols/s1.dwg','thumbnailPath':'thumbnails/s1.png'}]}"));
                GbtStandardPack pack = LoadOk(fx);
                Assert.Single(pack.TitleBlocks);
                Assert.Equal("frames/a3.dwg", pack.TitleBlocks[0].FramePath);
                Assert.Null(pack.MappingRules[0].Match);
                Assert.Single(pack.SymbolRefs);
                Assert.Equal("symbols/s1.dwg", pack.SymbolRefs[0].SymbolPath);
                Assert.Equal("thumbnails/s1.png", pack.SymbolRefs[0].ThumbnailPath);

                fx.WriteJson("titleblocks.json", J("{'mappingVersion':2,'items':[],'symbols':[{'id':'s1','name':'x','symbolPath':'frames/a3.dwg'}]}"));
                LoadFails(fx, "必须位于 symbols/");
                fx.WriteJson("titleblocks.json", J("{'mappingVersion':2,'items':[{'id':'a','framePath':'symbols/s1.dwg'}]}"));
                LoadFails(fx, "必须位于 frames/");
                fx.WriteJson("titleblocks.json", J("{'mappingVersion':2,'items':[{'id':'a','framePath':'frames/b.dwg'}]}"));
                LoadFails(fx, "未在 manifest.json files 中声明");
                fx.WriteJson("titleblocks.json", J("{'mappingVersion':2,'items':[{'id':'a','discipline':'电气','match':{'patterns':['A*']}}]}"));
                LoadFails(fx, "未知专业");
            }
        }

        [Theory]
        [InlineData("{'mappingVersion':3,'items':[]}", "不支持的 mappingVersion")]
        [InlineData("{'mappingVersion':'2','items':[]}", "不支持的 mappingVersion")]
        [InlineData("{'mappingVersion':2.0,'items':[]}", "不支持的 mappingVersion")]
        [InlineData("{'mappingVersion':null,'items':[]}", "不支持的 mappingVersion")]
        [InlineData("{'MappingVersion':2,'items':[]}", "区分大小写")]
        [InlineData("{'mappingVersion':2}", "缺少必填字段 items")]
        [InlineData("{'mappingVersion':2,'items':[],'extra':1}", "不支持的属性“extra”")]
        [InlineData("{'mappingVersion':2,'metadata':{'v':1},'items':[]}", "metadata.v 必须是字符串")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'foo':1}]}", "不支持的属性“foo”")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a'}]}", "必须提供 match")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{}}]}", "至少需要一个")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':[]}}]}", "至少需要一个")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['**']}}]}", "不能只包含 '*'")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'regex':['A.*']}}]}", "不支持的属性“regex”")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'mapping':{'Foo':['X']}}]}", "未声明的字段“Foo”")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'mapping':{'DrawingNo':[]}}]}", "不能是空数组")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'mapping':{'DrawingNo':'TH'}}]}", "必须是字符串数组")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'mapping':{'DrawingNo':[' TH']}}]}", "无首尾空格")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']},'mapping':{'DrawingNo':['TH','th']}}]}", "重复")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','priority':1001,'match':{'patterns':['A*']}}]}", "priority 必须在")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','priority':1.5,'match':{'patterns':['A*']}}]}", "必须是整数")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','match':{'patterns':['A*']}},{'id':'A','match':{'patterns':['B*']}}]}", "重复")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'../x','match':{'patterns':['A*']}}]}", "无效")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','discipline':'电气','match':{'patterns':['A*']}}]}", "未知专业")]
        [InlineData("{'mappingVersion':2,'items':[{'id':'a','framePath':'frames/a.dwg'}]}", "独立映射规则不能引用文件")]
        [InlineData("{'mappingVersion':2,'customFields':[{'key':'1abc','label':'x'}],'items':[]}", "无效")]
        [InlineData("{'mappingVersion':2,'customFields':[{'key':'scale','label':'x'}],'items':[]}", "重复")]
        [InlineData("{'mappingVersion':2,'customFields':[{'key':'Abc','label':'x'},{'key':'ABC','label':'y'}],'items':[]}", "重复")]
        [InlineData("{'mappingVersion':2,'customFields':[{'key':'Abc','label':' '}],'items':[]}", "label 不能为空")]
        [InlineData("{'mappingVersion':2,'customFields':[{'key':'Abc','label':'x','hint':'y'}],'items':[]}", "不支持的属性“hint”")]
        [InlineData("{'mappingVersion':2,'items':[],'symbols':[{'id':'s1','name':'x'}]}", "缺少必填字段 symbolPath")]
        [InlineData("{'mappingVersion':2,'items':[],'symbols':[{'id':'s1','name':'x','symbolPath':'symbols/a.dwg'}]}", "独立映射规则不能引用文件")]
        public void A11_V2_Negative(string singleQuoted, string fragment)
        {
            var ctx = new GbtMappingParseContext(new[] { "机械" }, null, null);
            GbtMappingCatalog catalog;
            string error;
            Assert.False(GbtMappingJson.TryParse(J(singleQuoted), ctx, out catalog, out error));
            Assert.Null(catalog);
            Assert.Contains(fragment, error);
            Assert.StartsWith(GbtMappingJson.FileName, error);
        }

        // ------------------------------------------------------------------ A12

        [Fact]
        public void A12_ExportReparseLoadResolveRead()
        {
            string json, error;
            Assert.True(GbtMappingJson.TrySerializeStandaloneRule(ExportRule(), ExportCustom, out json, out error), error);
            string again;
            Assert.True(GbtMappingJson.TrySerializeStandaloneRule(ExportRule(), ExportCustom, out again, out error), error);
            Assert.Equal(json, again); // canonical, deterministic
            Assert.Contains("\"mappingVersion\": 2", json);
            Assert.Contains("\"generator\": \"GBTools 1.5.0\"", json);
            Assert.DoesNotContain("Unused", json); // only custom fields actually used
            Assert.True(json.IndexOf("\"DrawingNo\"", StringComparison.Ordinal) < json.IndexOf("\"Designer\"", StringComparison.Ordinal));

            GbtMappingRule parsed = ParseOk(json).Rules[0];
            Assert.Equal("acme-a3", parsed.Id);
            Assert.Equal("机械", parsed.Discipline);
            Assert.Equal(10, parsed.Priority);
            Assert.Equal("名称\"引号\\", parsed.Match.ExactNames[1]);
            Assert.Equal(new[] { "Designer", "DrawingNo", "MaterialMark" }, Keys(parsed).ToArray());

            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("titleblocks.json", json);
                GbtStandardPack pack = LoadOk(fx);
                Assert.Single(pack.CustomFields);
                Assert.Equal("MaterialMark", pack.CustomFields[0].Key);

                var block = new GbtBlockSnapshot("acme-a3", "acme-a3", new[]
                {
                    new GbtAttributeSample("TH", "图号", "图-01", true, true, false),
                    new GbtAttributeSample("SJ", "设计", "张三", true, true, false),
                    new GbtAttributeSample("CL", "材料", "Q235", true, true, false),
                });
                GbtMappingResult r = GbtAttributeMapping.Resolve(block, pack.MappingRules, "机械", pack.GetDisciplines());
                Assert.Equal(GbtMatchStatus.Matched, r.Status);
                Assert.Equal(GbtMatchKind.ExactName, r.MatchKind);
                Assert.Equal("acme-a3", r.MatchedRuleId);
                Dictionary<string, string> values = GbtAttributeMapping.ReadValues(block, r);
                Assert.Equal("图-01", values["DrawingNo"]);
                Assert.Equal("张三", values["Designer"]);
                Assert.Equal("Q235", values["MaterialMark"]);
                Assert.Equal(GbtMatchStatus.Matched, GbtAttributeMapping.Recommend(block, pack, "机械").Status);

                // Pattern tier on the same rule (exact names miss, pattern hits; allTags still enforced).
                var other = new GbtBlockSnapshot("ACME-A1", "ACME-A1", new[] { new GbtAttributeSample("TH", null, "x", true, true, false) });
                Assert.Equal(GbtMatchKind.Wildcard, GbtAttributeMapping.Resolve(other, pack.MappingRules, "机械").MatchKind);
            }
        }

        [Fact]
        public void A12_ExportRejectsUnexportableRules()
        {
            string json, error;
            var map = new Dictionary<string, string[]> { { "DrawingNo", new[] { "TH" } } };
            var match = new GbtBlockMatcher(null, new[] { "A*" }, null);

            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(null, null, out json, out error));
            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(new GbtMappingRule("a", null, null, null, 0, null, map), null, out json, out error));
            Assert.Contains("match", error);
            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(new GbtMappingRule("../a", null, null, null, 0, match, map), null, out json, out error));
            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(new GbtMappingRule("a", null, null, null, 2000, match, map), null, out json, out error));
            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(ExportRule(), null, out json, out error)); // MaterialMark undeclared
            Assert.Contains("MaterialMark", error);
            var legacy = new Dictionary<string, string[]> { { "材料", new[] { "CL" } } };
            Assert.False(GbtMappingJson.TrySerializeStandaloneRule(new GbtMappingRule("a", null, null, null, 0, match, legacy), null, out json, out error));
            Assert.Null(json);

            // A rule without mapping still exports (match only).
            Assert.True(GbtMappingJson.TrySerializeStandaloneRule(new GbtMappingRule("a", null, null, null, 0, match, null), null, out json, out error), error);
            Assert.Empty(ParseOk(json).Rules[0].TagCandidates);
        }

        // ------------------------------------------------------------------ A13

        [Fact]
        public void A13_ExportHasNoSampleValuesOrPaths()
        {
            string json, error;
            Assert.True(GbtMappingJson.TrySerializeStandaloneRule(ExportRule("frames/secret.dwg"), ExportCustom, out json, out error), error);
            Assert.DoesNotContain("frames/", json);
            Assert.DoesNotContain("framePath", json);
            Assert.DoesNotContain("thumbnailPath", json);
            Assert.DoesNotContain("sample", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("value", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("prompt", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("张三", json);
            ParseOk(json); // still a valid standalone rule (no file references)
        }
    }
}
