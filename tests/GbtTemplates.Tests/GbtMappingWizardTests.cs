using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S2c: pure-BCL tests for GBTMAP wizard core and GBTRESOURCE semantic helpers.</summary>
    public sealed class GbtMappingWizardTests
    {
        private static GbtBlockSnapshot SampleLegacyBlock(string effectiveName = "YB_TITLE_A3", string actualName = null)
        {
            return new GbtBlockSnapshot(effectiveName, actualName ?? effectiveName, new[]
            {
                new GbtAttributeSample("PROJ", "工程名称", "绝密工程-2026-SECRET", true, true, false),
                new GbtAttributeSample("DWG_NO", "图号", "SECRET-A-001", true, true, false),
                new GbtAttributeSample("DWG_TITLE", "图名", "主机底座装配图", true, true, false),
                new GbtAttributeSample("CUSTOM_TAG", "材料", "Q345B", true, true, false),
                new GbtAttributeSample("CONST_REV", "版本", "REV0", true, false, true),
            });
        }

        [Fact]
        public void ManualOverrideAndUnbind_ExportsCanonicalJson_RoundTripsWithoutLeakingSampleValues()
        {
            GbtBlockSnapshot snap = SampleLegacyBlock("YB_TITLE_A3", "*U42");
            var customFields = new[] { new GbtSemanticFieldDef("Material", "材料标记", false) };

            // Manual override: bind DrawingNo -> DWG_NO, ProjectName -> PROJ, Material -> CUSTOM_TAG; leave DrawingTitle unbound ("")
            var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ProjectName", "PROJ" },
                { "DrawingNo", "DWG_NO" },
                { "DrawingTitle", "" }, // unbound: must be omitted
                { "Material", "CUSTOM_TAG" },
            };

            GbtMappingRule rule; string json, err;
            Assert.True(GbtMappingWizardCore.TryBuildAndSerializeRule(
                snap, "yb-title-a3", "机械", 120, bindings, customFields, out rule, out json, out err), err);

            // Uses dynamic effective name, NOT anonymous *U42
            Assert.Contains("YB_TITLE_A3", rule.Match.ExactNames);
            Assert.DoesNotContain("*U42", json);

            // Unbound DrawingTitle omitted; sample business values never leaked
            Assert.DoesNotContain("DrawingTitle", json);
            Assert.DoesNotContain("绝密工程-2026-SECRET", json);
            Assert.DoesNotContain("SECRET-A-001", json);
            Assert.DoesNotContain("主机底座装配图", json);
            Assert.DoesNotContain("Q345B", json);

            // Re-parse through shared strict parser and match the same snapshot
            GbtMappingCatalog catalog;
            Assert.True(GbtMappingJson.TryParse(json, GbtMappingParseContext.Standalone, out catalog, out err), err);
            Assert.Single(catalog.Rules);
            GbtMappingResult resolved = GbtAttributeMapping.Resolve(snap, catalog.Rules, "机械");
            Assert.Equal(GbtMatchStatus.Matched, resolved.Status);
            Assert.Equal("yb-title-a3", resolved.MatchedRuleId);

            Dictionary<string, string> read = GbtAttributeMapping.ReadValues(snap, resolved);
            Assert.Equal("绝密工程-2026-SECRET", read["ProjectName"]);
            Assert.Equal("SECRET-A-001", read["DrawingNo"]);
            Assert.Equal("Q345B", read["Material"]);
            Assert.False(read.ContainsKey("DrawingTitle"));
        }

        [Fact]
        public void DuplicateManualTagBinding_FailsClosedWithDiagnostic()
        {
            GbtBlockSnapshot snap = SampleLegacyBlock();
            var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "DrawingNo", "DWG_NO" },
                { "DrawingTitle", "dwg_no" },
            };

            GbtMappingRule rule; string json, err;
            Assert.False(GbtMappingWizardCore.TryBuildAndSerializeRule(
                snap, "dup-test", "机械", 100, bindings, null, out rule, out json, out err));
            Assert.Null(rule);
            Assert.Null(json);
            Assert.Contains("重复绑定", err);
        }

        [Fact]
        public void AnonymousOnlyBlock_FallsBackToAllTagsSelector()
        {
            GbtBlockSnapshot anon = SampleLegacyBlock("*U99", "*U99");
            var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "DrawingNo", "DWG_NO" },
                { "DrawingTitle", "DWG_TITLE" },
            };

            GbtMappingRule rule; string json, err;
            Assert.True(GbtMappingWizardCore.TryBuildAndSerializeRule(
                anon, GbtMappingWizardCore.SuggestRuleId(anon.EffectiveName), null, 50, bindings, null, out rule, out json, out err), err);
            Assert.Empty(rule.Match.ExactNames);
            Assert.Equal(2, rule.Match.AllTags.Count);
            Assert.DoesNotContain("*U99", json);

            GbtMappingCatalog catalog;
            Assert.True(GbtMappingJson.TryParse(json, GbtMappingParseContext.Standalone, out catalog, out err), err);
            GbtMappingResult resolved = GbtAttributeMapping.Resolve(anon, catalog.Rules, null);
            Assert.Equal(GbtMatchStatus.Matched, resolved.Status);
            Assert.Equal(GbtMatchKind.CharacteristicTags, resolved.MatchKind);
        }

        [Fact]
        public void InvalidInputs_FailClosed()
        {
            GbtBlockSnapshot snap = SampleLegacyBlock();
            var valid = new Dictionary<string, string> { { "DrawingNo", "DWG_NO" } };
            GbtMappingRule rule; string json, err;

            // Empty bindings
            Assert.False(GbtMappingWizardCore.TryBuildAndSerializeRule(
                snap, "empty-bind", "机械", 100, new Dictionary<string, string>(), null, out rule, out json, out err));
            Assert.Contains("至少映射一个", err);

            // Unsafe rule id
            Assert.False(GbtMappingWizardCore.TryBuildAndSerializeRule(
                snap, "../evil", "机械", 100, valid, null, out rule, out json, out err));
            Assert.Contains("无效", err);

            // Out-of-range priority
            Assert.False(GbtMappingWizardCore.TryBuildAndSerializeRule(
                snap, "bad-prio", "机械", 9999, valid, null, out rule, out json, out err));
            Assert.Contains("优先级", err);
        }

        [Fact]
        public void SuggestRuleId_ProducesSafeIds()
        {
            Assert.Equal("yb-title-a3", GbtMappingWizardCore.SuggestRuleId("YB_TITLE_A3"));
            Assert.Equal("legacy-titleblock", GbtMappingWizardCore.SuggestRuleId("纯中文图签"));
            Assert.Equal("legacy-titleblock", GbtMappingWizardCore.SuggestRuleId(""));
            Assert.True(GbtMappingJson.IsSafeId(GbtMappingWizardCore.SuggestRuleId("A..B//C")));
        }

        [Fact]
        public void ProtectedCacheGuard_BlocksExportIntoSnapshotOrCache()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "gbt-wiz-guard-" + Guid.NewGuid().ToString("N"));
            string cacheRoot = Path.Combine(baseDir, "packs");
            string snapRoot = Path.Combine(cacheRoot, "acme.pack", "snapshots", "v1.0.0-abc");
            string userOut = Path.Combine(baseDir, "exports", "my-rule.json");

            Assert.True(GbtMappingWizardCore.IsPathInsideProtectedCache(Path.Combine(snapRoot, "titleblocks.json"), snapRoot, cacheRoot));
            Assert.True(GbtMappingWizardCore.IsPathInsideProtectedCache(Path.Combine(cacheRoot, "selection.json"), snapRoot, cacheRoot));
            Assert.True(GbtMappingWizardCore.IsPathInsideProtectedCache("", snapRoot, cacheRoot));
            Assert.False(GbtMappingWizardCore.IsPathInsideProtectedCache(userOut, snapRoot, cacheRoot));
        }

        [Fact]
        public void BuildSemanticValuesFromSettings_MapsKnownTitleFieldsAndScale()
        {
            GbtSettings s = GbtSettings.CreateDefault();
            s.Discipline = "机械";
            s.Paper = "A3";
            s.Scale = 50;
            s.Fields["图样代号"] = "JX-2026-08";
            s.Fields["图样名称"] = "减速箱壳体";
            s.Fields["设计"] = "   "; // blank must be omitted

            Dictionary<string, string> vals = GbtMappingWizardCore.BuildSemanticValuesFromSettings(s, GbtStandardPack.CreateBuiltin());
            Assert.Equal("机械", vals["Discipline"]);
            Assert.Equal("A3", vals["PaperSize"]);
            Assert.Equal("1:50", vals["Scale"]);
            Assert.Equal("JX-2026-08", vals["DrawingNo"]);
            Assert.Equal("减速箱壳体", vals["DrawingTitle"]);
            Assert.False(vals.ContainsKey("Designer"));
        }
    }
}
