using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S4f: CAD-free restyle rules (plan, style back-off names, layer routing, result messages).</summary>
    public sealed class GbtRestylePlanTests : IDisposable
    {
        private static readonly GbtStandardPack Builtin = GbtStandardPack.CreateBuiltin();
        private const string NoDimLayerNotice = "标准包未定义“GBT-标注”图层，标注保留原图层。";
        private readonly string _dir;

        public GbtRestylePlanTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "GBTools_S4f_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private GbtStateStore Store() { return new GbtStateStore(_dir, 5000); }

        private static GbtSettings Custom(bool align)
        {
            return new GbtSettings
            {
                Discipline = "机械",
                Paper = "A3",
                Scale = 1,
                DimTextHeight = 9.9,
                DimArrowSize = 8,
                DimDecimals = 4,
                DimSuppressTrailingZeros = false,
                AlignDimTextWithDimensionLine = align,
                SetDimStyleCurrent = true,
                FontMode = "SHX",
                TtfFontFile = "simhei.ttf",
                ShxFontFile = "txt.shx",
                BigFontFile = "hztxt.shx",
            };
        }

        private static GbtRestylePlan Build(GbtStandardPack pack, GbtSettings source, string layer = null)
        {
            GbtRestylePlan plan;
            string error;
            Assert.True(GbtRestylePlan.TryBuild(pack, source, layer, out plan, out error), error);
            Assert.Null(error);
            return plan;
        }

        private static string Fail(GbtStandardPack pack, GbtSettings source, string layer = null)
        {
            GbtRestylePlan plan;
            string error;
            Assert.False(GbtRestylePlan.TryBuild(pack, source, layer, out plan, out error));
            Assert.Null(plan);
            return error;
        }

        private static GbtStandardPack LoadPackWithCommonLayers(params string[] names)
        {
            using (var fx = new GbtPackFixture())
            {
                var layers = new List<string>();
                foreach (string name in names) layers.Add(GbtPackFixture.Layer(name));
                fx.WriteJson("layers.json", "{\"common\":[" + string.Join(",", layers) + "],\"groups\":[]}");
                return GbtPackIntegrationTests.LoadPack(fx);
            }
        }

        // ---------------- settings resolution ----------------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Builtin_KeepsUserParameters_AndTargetsDimLayer(bool align)
        {
            GbtSettings source = Custom(align);
            GbtRestylePlan plan = Build(Builtin, source);

            Assert.True(plan.IsBuiltInPack);
            Assert.False(plan.RequireRuleMatch);
            Assert.Equal("GBT-机械-A3", plan.BaseStyleName);
            Assert.Equal(9.9, plan.Settings.DimTextHeight);
            Assert.Equal(8.0, plan.Settings.DimArrowSize);
            Assert.Equal(4, plan.Settings.DimDecimals);
            Assert.False(plan.Settings.DimSuppressTrailingZeros);
            Assert.Equal(align, plan.Settings.AlignDimTextWithDimensionLine);
            Assert.Equal("SHX", plan.Settings.FontMode);
            Assert.Equal("txt.shx", plan.Settings.ShxFontFile);
            Assert.False(plan.Settings.SetDimStyleCurrent);
            Assert.Equal(GbtRestylePlan.DimLayerName, plan.TargetLayer.Name);
            Assert.Empty(plan.Notices);
            Assert.True(source.SetDimStyleCurrent); // the source settings are never mutated
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ExternalPack_EnforcesPresetAndFonts_KeepsAlignmentChoice(bool align)
        {
            GbtStandardPack pack = GbtPackIntegrationTests.LoadScaledPack();
            DimPreset expected = pack.GetDimPreset(pack.GetDiscipline("机械"),
                GbtCatalog.GetBasePaper(GbtCatalog.GetPaper("A3")), 1);
            GbtSettings source = Custom(align);

            using (GbtPackRuntime.UsePackScope(Builtin))
            {
                GbtRestylePlan plan = Build(pack, source);

                Assert.Same(Builtin, GbtPackRuntime.EffectivePack); // the plan's pack scope is restored
                Assert.False(plan.IsBuiltInPack);
                Assert.True(plan.RequireRuleMatch);
                Assert.Equal(GbtPackCacheTests.PackId, plan.PackId);
                Assert.Equal(expected.TextHeight, plan.Settings.DimTextHeight);
                Assert.Equal(expected.ArrowSize, plan.Settings.DimArrowSize);
                Assert.Equal(expected.Decimals, plan.Settings.DimDecimals);
                Assert.Equal("TTF", plan.Settings.FontMode);
                Assert.Equal("仿宋_GB2312.ttf", plan.Settings.TtfFontFile);
                Assert.Equal("gbenor.shx", plan.Settings.ShxFontFile);
                Assert.Equal("gbcbig.shx", plan.Settings.BigFontFile);
                Assert.False(plan.Settings.DimSuppressTrailingZeros);
                Assert.Equal(align, plan.Settings.AlignDimTextWithDimensionLine);
                Assert.Equal(!align, GbtValidation.ResolveDimTextHorizontal(plan.Settings.AlignDimTextWithDimensionLine));
                Assert.Equal(9.9, source.DimTextHeight);
            }
        }

        // ---------------- fail closed ----------------

        [Fact]
        public void UnsupportedDiscipline_ExternalPack_FailsFromRawState()
        {
            using (GbtPackRuntime.UsePackScope(Builtin))
            {
                GbtStoreResult committed = Store().CommitAction(GbtAction.ApplyDimStyle,
                    new GbtSettings { Discipline = "化工", Paper = "A3" });
                Assert.True(committed.Success, committed.Error);
            }
            GbtStandardPack pack = GbtPackIntegrationTests.LoadScaledPack();
            using (GbtPackRuntime.UsePackScope(pack))
            {
                GbtSettings raw;
                string error;
                Assert.True(Store().TryLoadLastAppliedDimStyleRaw(out raw, out error), error);
                Assert.Equal("化工", raw.Discipline);
                Assert.Contains("不支持专业“化工”", Fail(pack, raw));
            }
        }

        [Fact]
        public void UnknownDiscipline_IsRejected_BeforeNormalizeCanReplaceIt()
        {
            File.WriteAllText(Store().SettingsPath,
                "{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"SettingsVersion\":2,\"Discipline\":\"不存在专业\",\"Paper\":\"A3\"}}",
                new UTF8Encoding(false));
            using (GbtPackRuntime.UsePackScope(Builtin))
            {
                GbtSettings raw, normalized;
                string error;
                Assert.True(Store().TryLoadLastAppliedDimStyle(out normalized, out error), error);
                Assert.Equal("机械", normalized.Discipline);
                Assert.True(Store().TryLoadLastAppliedDimStyleRaw(out raw, out error), error);
                Assert.Equal("不存在专业", raw.Discipline);
                Assert.Contains("不支持专业“不存在专业”", Fail(Builtin, raw));
            }
        }

        [Fact]
        public void NoAppliedDimStyle_IsRejected_EvenWithUiSettings()
        {
            using (GbtPackRuntime.UsePackScope(Builtin))
            {
                GbtStoreResult committed = Store().CommitAction(GbtAction.InsertFrame, new GbtSettings());
                Assert.True(committed.Success, committed.Error);

                GbtSettings raw, normalized;
                string rawError, normalizedError;
                Assert.False(Store().TryLoadLastAppliedDimStyleRaw(out raw, out rawError));
                Assert.False(Store().TryLoadLastAppliedDimStyle(out normalized, out normalizedError));
                Assert.Null(raw);
                Assert.Equal(normalizedError, rawError);
            }
        }

        // ---------------- layer routing ----------------

        [Fact]
        public void EnterpriseLayerNames_AreNeverGuessed()
        {
            GbtRestylePlan plan = Build(LoadPackWithCommonLayers("企业-尺寸", "DIM-01"), Custom(false));
            Assert.Null(plan.TargetLayer);
            Assert.Equal(NoDimLayerNotice, Assert.Single(plan.Notices));
        }

        [Fact]
        public void ExternalPack_ExactDimLayer_IsUsed()
        {
            GbtRestylePlan plan = Build(LoadPackWithCommonLayers("DIM-01", "GBT-标注"), Custom(false));
            Assert.Equal("GBT-标注", plan.TargetLayer.Name);
            Assert.Empty(plan.Notices);
        }

        [Fact]
        public void ExplicitLayer_ResolvesFromCatalog()
        {
            GbtRestylePlan plan = Build(LoadPackWithCommonLayers("企业-尺寸", "DIM-01"), Custom(false), " dim-01 ");
            Assert.Equal("DIM-01", plan.TargetLayer.Name);
            Assert.Empty(plan.Notices);
        }

        [Theory]
        [InlineData("NOPE")]
        [InlineData("尺寸")]
        [InlineData("GBT-建筑-墙体")] // another discipline's add-on layer
        public void ExplicitUnknownLayer_Fails(string layer)
        {
            Assert.Contains("没有图层“" + layer + "”", Fail(Builtin, Custom(false), layer));
        }

        // ---------------- style back-off ----------------

        [Fact]
        public void BackoffName_IsDeterministicPerAttempt()
        {
            Assert.Equal("GBT-机械-A3-acme.std-pack", GbtRestylePlan.BuildBackoffStyleName("GBT-机械-A3", "acme.std-pack", 1));
            Assert.Equal("GBT-机械-A3-acme.std-pack", GbtRestylePlan.BuildBackoffStyleName("GBT-机械-A3", "acme.std-pack", 1));
            Assert.Equal("GBT-机械-A3-acme.std-pack-2", GbtRestylePlan.BuildBackoffStyleName("GBT-机械-A3", "acme.std-pack", 2));
            Assert.Equal("GBT-机械-A3-acme.std-pack-3", GbtRestylePlan.BuildBackoffStyleName("GBT-机械-A3", "acme.std-pack", 3));
        }

        [Fact]
        public void BackoffName_SanitizesAndBoundsLength()
        {
            Assert.Equal("A_B-a_b_c_d_e_f_g_h_i_j_k_l_m_n_o",
                GbtRestylePlan.BuildBackoffStyleName("A|B", "a<b>c/d\\e\"f:g;h?i*j|k,l=m`n\to", 1));
            Assert.Equal("S-pack", GbtRestylePlan.BuildBackoffStyleName("S", "", 1));
            Assert.Equal("S-pack", GbtRestylePlan.BuildBackoffStyleName("S", null, 1));

            string name = GbtRestylePlan.BuildBackoffStyleName(new string('x', 300), new string('p', 100), 12);
            Assert.Equal(255, name.Length);
            Assert.EndsWith("x-" + new string('p', 64) + "-12", name);
        }

        [Fact]
        public void BackoffName_RejectsAttemptBelowOne()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GbtRestylePlan.BuildBackoffStyleName("S", "p", 0));
        }

        // ---------------- result messages ----------------

        [Fact]
        public void Message_NothingChanged_HasNoSuffix()
        {
            var result = new GbtRestyleResult(Build(LoadPackWithCommonLayers("DIM-01"), Custom(false)));
            Assert.Equal("当前图纸中没有标注，未修改图纸。", GbtValidation.FormatRestyleMessage(true, result));

            result.SkippedLockedCount = 3;
            Assert.Equal("所选标注均位于锁定图层，未修改图纸。", GbtValidation.FormatRestyleMessage(false, result));
        }

        [Fact]
        public void Message_Changed_ReportsMigrationAndRuleSource()
        {
            var result = new GbtRestyleResult(Build(Builtin, Custom(false)));
            result.StyleName = "GBT-机械-A3";
            result.ChangedCount = 4;
            result.LayerMigratedCount = 3;

            Assert.Equal("已把 4 个标注改为 GBT-机械-A3 样式（未覆盖已有样式定义，当前样式未改变）。" +
                         "其中 3 个标注已迁移到图层“GBT-标注”。规则来源：国标内置标准包（机械）。",
                GbtValidation.FormatRestyleMessage(false, result));
        }

        [Fact]
        public void Message_Backoff_ReportsPlanAndRunNotices()
        {
            var result = new GbtRestyleResult(Build(LoadPackWithCommonLayers("DIM-01"), Custom(false)));
            string applied = GbtRestylePlan.BuildBackoffStyleName("GBT-机械-A3", result.PackId, 1);
            string notice = GbtRestylePlan.BuildBackoffNotice("GBT-机械-A3", applied);
            Assert.Equal("已有样式“GBT-机械-A3”与当前标准包规则不一致，已保留原样式，改用“" + applied + "”。", notice);

            result.StyleName = applied;
            result.StyleConflictBackedOff = true;
            result.ChangedCount = 2;
            result.AddNotice(notice);
            result.AddNotice(null);
            result.AddNotice("");

            Assert.Equal(new[] { NoDimLayerNotice, notice }, result.Notices);
            string message = GbtValidation.FormatRestyleMessage(true, result);
            Assert.Contains(NoDimLayerNotice + notice + "规则来源：" + result.PackName + "（机械）。", message);
            Assert.DoesNotContain("已迁移到图层", message);
        }

        [Fact]
        public void Message_TargetLayerUnavailable_IsReported()
        {
            var result = new GbtRestyleResult(Build(Builtin, Custom(false)));
            result.StyleName = "GBT-机械-A3";
            result.ChangedCount = 1;
            result.MarkTargetLayerUnavailable();

            Assert.True(result.SkippedTargetLayerUnavailable);
            string message = GbtValidation.FormatRestyleMessage(false, result);
            Assert.Contains("目标图层“GBT-标注”已锁定、冻结或关闭，标注保留原图层。", message);
            Assert.DoesNotContain("已迁移到图层", message);
        }
    }
}
