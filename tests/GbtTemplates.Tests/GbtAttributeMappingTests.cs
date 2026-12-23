using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S2a: 3-layer attribute mapping engine (A01–A09, A14).</summary>
    public class GbtAttributeMappingTests
    {
        private static GbtAttributeSample A(string tag, string value = "", string prompt = null, bool constant = false)
        {
            return new GbtAttributeSample(tag, prompt, value, true, !constant, constant);
        }

        private static GbtBlockSnapshot B(string name, params GbtAttributeSample[] attributes)
        {
            return new GbtBlockSnapshot(name, name, attributes);
        }

        private static GbtBlockMatcher M(string[] exact = null, string[] patterns = null, string[] allTags = null)
        {
            return new GbtBlockMatcher(exact, patterns, allTags);
        }

        /// <summary>keyTags: "Key=TAG1|TAG2" pairs.</summary>
        private static GbtMappingRule Rule(string id, int priority, GbtBlockMatcher match, string discipline, params string[] keyTags)
        {
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string kt in keyTags)
            {
                int eq = kt.IndexOf('=');
                map[kt.Substring(0, eq)] = kt.Substring(eq + 1).Split('|');
            }
            return new GbtMappingRule(id, discipline, null, null, priority, match, map);
        }

        private static GbtBlockSnapshot NativeBlock(string name, int slots = 12)
        {
            var attrs = new List<GbtAttributeSample>();
            for (int i = 0; i < slots; i++) attrs.Add(A(GbtTitleBlockModel.SlotTag(i), "v" + (i + 1)));
            return new GbtBlockSnapshot(name, name, attrs);
        }

        // ------------------------------------------------------------------ A01

        [Fact]
        public void A01_StandardKeysAndCustomFields()
        {
            Assert.Equal(17, GbtSemanticFields.StandardKeys.Length);
            Assert.Equal(17, GbtSemanticFields.StandardLabels.Length);
            IReadOnlyList<GbtSemanticFieldDef> std = GbtSemanticFields.Standard;
            Assert.Equal(17, std.Count);
            Assert.Equal("ProjectName", std[0].Key);
            Assert.Equal("SheetTotal", std[16].Key);
            foreach (GbtSemanticFieldDef f in std) Assert.True(f.IsStandard);
            Assert.Equal(17, new HashSet<string>(GbtSemanticFields.StandardKeys, StringComparer.OrdinalIgnoreCase).Count);

            var all = GbtSemanticFields.WithCustom(new[]
            {
                new GbtSemanticFieldDef("MaterialMark", "材料标记", false),
                new GbtSemanticFieldDef("scale", "重复的标准键", false), // standard keys are never custom
            });
            Assert.Equal(18, all.Count);
            Assert.Equal("MaterialMark", all[17].Key);
            Assert.False(all[17].IsStandard);

            Assert.True(GbtSemanticFields.IsValidCustomKey("Material_Mark2"));
            Assert.False(GbtSemanticFields.IsValidCustomKey("2Material"));
            Assert.False(GbtSemanticFields.IsValidCustomKey("材料"));
            Assert.False(GbtSemanticFields.IsValidCustomKey("a-b"));
            Assert.False(GbtSemanticFields.IsValidCustomKey(new string('a', 65)));
            Assert.True(GbtSemanticFields.IsValidCustomKey(new string('a', 64)));

            string key;
            Assert.True(GbtSemanticFields.TryNormalizeLabelToKey(" 图 号：", out key));
            Assert.Equal("DrawingNo", key);
            Assert.True(GbtSemanticFields.TryNormalizeLabelToKey("图样代号:", out key));
            Assert.Equal("DrawingNo", key);
            Assert.True(GbtSemanticFields.TryNormalizeLabelToKey("批准", out key));
            Assert.Equal("Approver", key);
            Assert.True(GbtSemanticFields.TryNormalizeLabelToKey("drawingno", out key));
            Assert.Equal("DrawingNo", key);
            Assert.False(GbtSemanticFields.TryNormalizeLabelToKey("材料标记", out key));
            Assert.False(GbtSemanticFields.TryNormalizeLabelToKey("：", out key));

            List<string> ordered = GbtSemanticFields.OrderKeys(new[] { "zeta", "Scale", "Alpha", "ProjectName" });
            Assert.Equal(new[] { "ProjectName", "Scale", "Alpha", "zeta" }, ordered.ToArray());
        }

        // ------------------------------------------------------------------ A02

        [Fact]
        public void A02_NameMatching()
        {
            var rules = new[]
            {
                Rule("exact", 0, M(exact: new[] { "TK-A3" }), null, "DrawingNo=TH"),
                Rule("pack-native", 0, M(patterns: new[] { "GBT_TB_ACME*" }), null, "DrawingNo=TH"),
            };

            GbtMappingResult r = GbtAttributeMapping.Resolve(B("tk-a3", A("TH", "1")), rules, null);
            Assert.Equal(GbtMatchStatus.Matched, r.Status);
            Assert.Equal(GbtMatchKind.ExactName, r.MatchKind);
            Assert.Equal("exact", r.MatchedRuleId);

            // ActualName (anonymous dynamic block) also counts.
            r = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("*U12", "TK-A3", new[] { A("TH") }), rules, null);
            Assert.Equal("exact", r.MatchedRuleId);

            r = GbtAttributeMapping.Resolve(B("gbt_tb_acme_x", A("TH")), rules, null);
            Assert.Equal(GbtMatchKind.Wildcard, r.MatchKind);
            Assert.Equal("pack-native", r.MatchedRuleId);

            foreach (string name in new[] { "公司图签A3", "XX标题栏", "my_titleblock", "acme_tb_a1" })
            {
                r = GbtAttributeMapping.Resolve(B(name, A("TH", "1")), new GbtMappingRule[0], null);
                Assert.Equal(GbtMatchStatus.Matched, r.Status);
                Assert.Equal(GbtMatchKind.Wildcard, r.MatchKind);
                Assert.Equal(GbtAttributeMapping.BuiltinRuleId, r.MatchedRuleId);
                Assert.Equal("TH", r.Find("DrawingNo").Tag);
            }

            r = GbtAttributeMapping.Resolve(B("PLAIN", A("TH")), new GbtMappingRule[0], null);
            Assert.Equal(GbtMatchStatus.NoMatch, r.Status);
            Assert.Empty(r.Bindings);
            Assert.NotEmpty(r.Diagnostics);

            Assert.True(GbtAttributeMapping.WildcardMatch("a*c", "ABBC"));
            Assert.True(GbtAttributeMapping.WildcardMatch("*图签*", "图签"));
            Assert.False(GbtAttributeMapping.WildcardMatch("a*c", "abcd"));
            Assert.False(GbtAttributeMapping.WildcardMatch("a.c", "abc")); // no regex semantics
            Assert.True(GbtAttributeMapping.WildcardMatch("a.c", "A.C"));
            Assert.False(GbtAttributeMapping.WildcardMatch("TK?", "TK1"));
        }

        // ------------------------------------------------------------------ A03

        [Fact]
        public void A03_AllTags()
        {
            var rules = new[] { Rule("tk", 0, M(patterns: new[] { "TK*" }, allTags: new[] { "TH", "TM" }), null, "DrawingNo=TH") };

            GbtMappingResult full = GbtAttributeMapping.Resolve(B("TK1", A("th"), A("TM"), A("X")), rules, null);
            Assert.Equal(GbtMatchStatus.Matched, full.Status);
            Assert.Equal("tk", full.MatchedRuleId);

            Assert.Equal(GbtMatchStatus.NoMatch, GbtAttributeMapping.Resolve(B("TK1", A("TH")), rules, null).Status);
            Assert.Equal(GbtMatchStatus.NoMatch, GbtAttributeMapping.Resolve(B("TK1", A("A"), A("B")), rules, null).Status);

            // Tags-only rule = characteristic tier.
            var chars = new[] { Rule("chars", 0, M(allTags: new[] { "XH", "YH" }), null, "DrawingNo=XH") };
            GbtMappingResult c = GbtAttributeMapping.Resolve(B("随便", A("XH", "7"), A("YH")), chars, null);
            Assert.Equal(GbtMatchKind.CharacteristicTags, c.MatchKind);
            Assert.Equal("XH", c.Find("DrawingNo").Tag);
            Assert.Equal(GbtMatchStatus.NoMatch, GbtAttributeMapping.Resolve(B("随便", A("XH")), chars, null).Status);
        }

        // ------------------------------------------------------------------ A04

        [Fact]
        public void A04_TierPriorityAndAmbiguity()
        {
            GbtBlockSnapshot block = B("TK-A3", A("TH"), A("DWG_NO"));
            var tiers = new[]
            {
                Rule("pattern", 999, M(patterns: new[] { "TK*" }), null, "DrawingNo=DWG_NO"),
                Rule("exact", -5, M(exact: new[] { "TK-A3" }), null, "DrawingNo=TH"),
                Rule("chars", 999, M(allTags: new[] { "TH" }), null, "Designer=TH"),
            };
            Assert.Equal("exact", GbtAttributeMapping.Resolve(block, tiers, null).MatchedRuleId);

            var prio = new[]
            {
                Rule("low", 1, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH"),
                Rule("high", 2, M(patterns: new[] { "TK*" }), null, "DrawingNo=DWG_NO"),
            };
            GbtMappingResult r = GbtAttributeMapping.Resolve(block, prio, null);
            Assert.Equal("high", r.MatchedRuleId);
            Assert.Equal("DWG_NO", r.Find("DrawingNo").Tag);

            // A matching discipline beats priority; a foreign discipline loses to a neutral rule.
            var disc = new[]
            {
                Rule("arch", 50, M(patterns: new[] { "TK*" }), "建筑", "DrawingNo=DWG_NO"),
                Rule("mech", 0, M(patterns: new[] { "TK*" }), "机械", "DrawingNo=TH"),
                Rule("any", 10, M(patterns: new[] { "TK*" }), null, "Designer=TH"),
            };
            Assert.Equal("mech", GbtAttributeMapping.Resolve(block, disc, "机械").MatchedRuleId);
            Assert.Equal("arch", GbtAttributeMapping.Resolve(block, disc, "建筑").MatchedRuleId);
            Assert.Equal("any", GbtAttributeMapping.Resolve(block, new[] { disc[0], disc[2] }, "机械").MatchedRuleId);

            var tie = new[]
            {
                Rule("b", 3, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH"),
                Rule("a", 3, M(patterns: new[] { "TK*" }), null, "DrawingNo=DWG_NO"),
            };
            GbtMappingResult amb = GbtAttributeMapping.Resolve(block, tie, null);
            Assert.Equal(GbtMatchStatus.Ambiguous, amb.Status);
            Assert.Null(amb.MatchedRuleId);
            Assert.Empty(amb.Bindings);
            Assert.NotEmpty(amb.Diagnostics);
            Dictionary<string, string> writes;
            string error;
            Assert.False(GbtAttributeMapping.TryBuildWrites(block, amb, new Dictionary<string, string> { { "DrawingNo", "1" } }, out writes, out error));
            Assert.Null(writes);

            // Same effective bindings on a tie are not ambiguous: lowest ordinal id wins.
            var same = new[]
            {
                Rule("b", 3, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH"),
                Rule("a", 3, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH|MISSING"),
            };
            GbtMappingResult s = GbtAttributeMapping.Resolve(block, same, null);
            Assert.Equal(GbtMatchStatus.Matched, s.Status);
            Assert.Equal("a", s.MatchedRuleId);

            // Pack pattern beats native; native beats the built-in legacy "*TB_*" pattern.
            GbtBlockSnapshot native = NativeBlock("GBT_TB_MECH_A3_T5_GEN_v3");
            Assert.Equal(GbtMatchKind.NativeGbTools, GbtAttributeMapping.Resolve(native, new GbtMappingRule[0], null).MatchKind);
            var over = new[] { Rule("override", 0, M(patterns: new[] { "GBT_TB_MECH_*" }), null, "DrawingNo=F01") };
            GbtMappingResult o = GbtAttributeMapping.Resolve(native, over, null);
            Assert.Equal("override", o.MatchedRuleId);
            Assert.Equal("F01", o.Find("DrawingNo").Tag);
        }

        // ------------------------------------------------------------------ A05

        [Fact]
        public void A05_CandidateSelectionAndDuplicateTags()
        {
            var rules = new[] { Rule("tk", 0, M(patterns: new[] { "TK*" }), null, "DrawingNo=DWG_NO|TH", "Designer=SJ") };

            Assert.Equal("TH", GbtAttributeMapping.Resolve(B("TK", A("TH")), rules, null).Find("DrawingNo").Tag);
            Assert.Equal("DWG_NO", GbtAttributeMapping.Resolve(B("TK", A("TH"), A("dwg_no")), rules, null).Find("DrawingNo").Tag.ToUpperInvariant());
            Assert.Null(GbtAttributeMapping.Resolve(B("TK", A("X")), rules, null).Find("DrawingNo"));

            GbtBlockSnapshot dup = B("TK", A("TH", "first"), A("TH", "second"), A("SJ", "张三"));
            GbtMappingResult r = GbtAttributeMapping.Resolve(dup, rules, null);
            Assert.Equal(GbtMatchStatus.Matched, r.Status);
            Assert.True(r.Find("DrawingNo").IsDuplicateTag);
            Assert.False(r.Find("Designer").IsDuplicateTag);
            Assert.Equal("first", GbtAttributeMapping.ReadValues(dup, r)["DrawingNo"]);
            Assert.Contains(r.Diagnostics, d => d.Contains("TH"));

            Dictionary<string, string> writes;
            string error;
            Assert.False(GbtAttributeMapping.TryBuildWrites(dup, r, new Dictionary<string, string> { { "DrawingNo", "x" } }, out writes, out error));
            Assert.Contains("重复", error);
            Assert.True(GbtAttributeMapping.TryBuildWrites(dup, r, new Dictionary<string, string> { { "Designer", "李四" } }, out writes, out error));
            Assert.Equal("李四", writes["SJ"]);

            // Recommendations fill unbound keys from Prompt / tag aliases but are never written.
            GbtBlockSnapshot rec = B("TK", A("TH", "1"), A("X1", "2", "图名："), A("JD", "3"));
            GbtMappingResult rr = GbtAttributeMapping.Recommend(rec, null, null);
            Assert.Equal(GbtMatchStatus.NoMatch, rr.Status);
            Assert.Equal(GbtAttributeMapping.SourcePrompt, rr.Find("DrawingTitle").Source);
            Assert.Equal("X1", rr.Find("DrawingTitle").Tag);
            Assert.Equal("JD", rr.Find("Checker").Tag);
            Assert.Equal("TH", rr.Find("DrawingNo").Tag);

            GbtMappingResult matched = GbtAttributeMapping.Recommend(B("公司图签", A("TH", "1"), A("X1", "2", "图名")), null, null);
            Assert.Equal(GbtMatchStatus.Matched, matched.Status);
            Assert.Equal(GbtAttributeMapping.SourceRule, matched.Find("DrawingNo").Source);
            Assert.Equal(GbtAttributeMapping.SourcePrompt, matched.Find("DrawingTitle").Source);
            Assert.True(GbtAttributeMapping.TryBuildWrites(B("公司图签", A("TH", "1"), A("X1", "2", "图名")), matched,
                new Dictionary<string, string> { { "DrawingNo", "N" }, { "DrawingTitle", "T" } }, out writes, out error));
            Assert.Single(writes);
            Assert.Equal("N", writes["TH"]);
        }

        // ------------------------------------------------------------------ A06

        [Fact]
        public void A06_TagConflictBlocksWrites()
        {
            var rules = new[] { Rule("tk", 0, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH", "DrawingTitle=X|TH") };
            GbtBlockSnapshot block = B("TK", A("TH", "1"));
            GbtMappingResult r = GbtAttributeMapping.Resolve(block, rules, null);
            Assert.Equal(GbtMatchStatus.Matched, r.Status);
            Assert.True(r.HasTagConflict);
            Assert.Contains(r.Diagnostics, d => d.Contains("同时绑定"));

            Dictionary<string, string> writes;
            string error;
            Assert.False(GbtAttributeMapping.TryBuildWrites(block, r, new Dictionary<string, string> { { "DrawingNo", "2" } }, out writes, out error));
            Assert.Contains("冲突", error);
        }

        // ------------------------------------------------------------------ A07 / A08

        [Fact]
        public void A07_NativeGenericLayout()
        {
            GbtBlockSnapshot mech = NativeBlock("GBT_TB_MECH_A3_T5_GEN_v3");
            GbtMappingResult r = GbtAttributeMapping.Resolve(mech, null, "机械");
            Assert.Equal(GbtMatchStatus.Matched, r.Status);
            Assert.Equal(GbtMatchKind.NativeGbTools, r.MatchKind);
            Assert.Equal("native:MECH:GEN", r.MatchedRuleId);
            Assert.Equal("F03", r.Find("DrawingNo").Tag);
            Assert.Equal("F01", r.Find("ProjectName").Tag);
            Assert.Equal(GbtAttributeMapping.SourceNative, r.Find("DrawingNo").Source);
            Assert.DoesNotContain(r.Bindings, b => b.Tag == "F04"); // 材料标记 is not a semantic field
            Assert.Equal("v3", GbtAttributeMapping.ReadValues(mech, r)["DrawingNo"]);

            GbtMappingResult arch = GbtAttributeMapping.Resolve(NativeBlock("GBT_TB_ARCH_A2_T5_GEN_v3_2"), null, null);
            Assert.Equal("native:ARCH:GEN", arch.MatchedRuleId);
            Assert.Equal("F04", arch.Find("DrawingNo").Tag);

            // Underscores in the paper key, case-insensitive prefix.
            Assert.Equal("native:MECH:GEN", GbtAttributeMapping.Resolve(NativeBlock("gbt_tb_MECH_A3_EXT_T5_GEN_v3"), null, null).MatchedRuleId);

            // Unknown code: native syntax but no discipline -> NoMatch (never captured by the legacy "*TB_*" pattern).
            GbtMappingResult unknown = GbtAttributeMapping.Resolve(NativeBlock("GBT_TB_ZZZ_A3_T5_GEN_v3"), null, null);
            Assert.Equal(GbtMatchStatus.NoMatch, unknown.Status);
            Assert.NotEmpty(unknown.Diagnostics);

            // Pack disciplines are consulted for native codes.
            var pack = new DisciplineSpec { Name = "企业", Code = "ZZZ", Fields = new[] { "图号", "设计" } };
            GbtMappingResult custom = GbtAttributeMapping.Resolve(NativeBlock("GBT_TB_ZZZ_A3_T5_GEN_v3"), null, null, new[] { pack });
            Assert.Equal("native:ZZZ:GEN", custom.MatchedRuleId);
            Assert.Equal("F01", custom.Find("DrawingNo").Tag);

            DisciplineSpec d;
            string layout;
            Assert.False(GbtAttributeMapping.TryParseNativeName("GBT_TB_MECH_A3_GEN_v3", GbtCatalog.GetBuiltinDisciplines(), out d, out layout));
            Assert.False(GbtAttributeMapping.TryParseNativeName("GBT_TB_MECH_A3_T5_XXX_v3", GbtCatalog.GetBuiltinDisciplines(), out d, out layout));
            Assert.True(GbtAttributeMapping.TryParseNativeName("GBT_TB_MECH_A3_T5_GB4_v3", GbtCatalog.GetBuiltinDisciplines(), out d, out layout));
            Assert.Equal("MECH", d.Code);
            Assert.Equal(GbtTitleBlockModel.LayoutGb4, layout);
        }

        [Fact]
        public void A08_NativeGb4Layout()
        {
            GbtMappingResult r = GbtAttributeMapping.Resolve(NativeBlock("GBT_TB_MECH_A1_T7_GB4_v3", 10), null, "机械");
            Assert.Equal("native:MECH:GB4", r.MatchedRuleId);
            Assert.Equal("F01", r.Find("Designer").Tag);
            Assert.Equal("F04", r.Find("Approver").Tag);
            Assert.Equal("F08", r.Find("DrawingNo").Tag);
            Assert.Equal("F09", r.Find("Scale").Tag);
            Assert.False(r.HasTagConflict);
        }

        // ------------------------------------------------------------------ A09

        [Fact]
        public void A09_AllBuiltinDisciplinesMatchEditableLabels()
        {
            DisciplineSpec[] all = GbtCatalog.GetBuiltinDisciplines();
            Assert.Equal(30, all.Length);
            foreach (DisciplineSpec d in all)
            {
                foreach (string layout in new[] { GbtTitleBlockModel.LayoutGeneric, GbtTitleBlockModel.LayoutGb4 })
                {
                    string token = layout == GbtTitleBlockModel.LayoutGb4 ? "GB4" : "GEN";
                    GbtMappingResult r = GbtAttributeMapping.Resolve(NativeBlock("GBT_TB_" + d.Code + "_A3_T5_" + token + "_v3"), null, d.Name);
                    Assert.Equal(GbtMatchStatus.Matched, r.Status);
                    Assert.Equal("native:" + d.Code + ":" + token, r.MatchedRuleId);
                    Assert.False(r.HasTagConflict);

                    List<string> labels = GbtTitleBlockModel.GetEditableFieldLabels(d, layout);
                    var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < labels.Count; i++)
                    {
                        string key;
                        if (GbtSemanticFields.TryNormalizeLabelToKey(labels[i], out key) && !expected.ContainsKey(key))
                            expected[key] = GbtTitleBlockModel.SlotTag(i);
                    }
                    Assert.Equal(expected.Count, r.Bindings.Count);
                    foreach (KeyValuePair<string, string> kv in expected)
                        Assert.Equal(kv.Value, r.Find(kv.Key).Tag);

                    if (token == "GB4")
                    {
                        Assert.Equal("F08", r.Find("DrawingNo").Tag);
                        Assert.DoesNotContain(r.Bindings, b => b.Tag == "F04" && b.SemanticKey == "DrawingNo");
                    }
                }
            }
        }

        // ------------------------------------------------------------------ A14

        [Fact]
        public void A14_EmptyVersusOmittedVersusConstant()
        {
            var rules = new[] { Rule("tk", 0, M(patterns: new[] { "TK*" }), null, "DrawingNo=TH", "Designer=SJ", "Company=DW", "Date=RQ") };
            GbtBlockSnapshot block = B("TK", A("TH", ""), A("DW", "某院", constant: true), new GbtAttributeSample("RQ", null, null, true, true, false));
            GbtMappingResult r = GbtAttributeMapping.Resolve(block, rules, null);

            Dictionary<string, string> values = GbtAttributeMapping.ReadValues(block, r);
            Assert.True(values.ContainsKey("DrawingNo"));
            Assert.Equal("", values["DrawingNo"]);
            Assert.Equal("", values["Date"]);       // null value reads as ""
            Assert.False(values.ContainsKey("Designer")); // tag absent -> key absent, never ""
            Assert.Equal("某院", values["Company"]);
            Assert.True(r.Find("Company").IsConstant);

            Dictionary<string, string> writes;
            string error;
            Assert.True(GbtAttributeMapping.TryBuildWrites(block, r,
                new Dictionary<string, string> { { "DrawingNo", "" }, { "Date", null }, { "Designer", "张三" } }, out writes, out error));
            Assert.Equal(2, writes.Count);
            Assert.Equal("", writes["TH"]);   // explicit "" clears the attribute
            Assert.Equal("", writes["RQ"]);   // null is written as ""
            Assert.False(writes.ContainsKey("SJ")); // unbound key is skipped

            Assert.True(GbtAttributeMapping.TryBuildWrites(block, r, new Dictionary<string, string>(), out writes, out error));
            Assert.Empty(writes); // omitted keys are never touched

            Assert.False(GbtAttributeMapping.TryBuildWrites(block, r, new Dictionary<string, string> { { "Company", "x" } }, out writes, out error));
            Assert.Contains("常量", error);
        }
    }
}
