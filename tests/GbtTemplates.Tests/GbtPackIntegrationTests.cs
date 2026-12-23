using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>
    /// V15-S1c: scoped active pack routing (GbtCatalog / GbtLayerCatalog / title block model) and the CAD-free
    /// GBTPACK / GBTPACKSYNC command logic. Every test uses its own temp cache; the user's pack cache and the
    /// process-wide default runtime are never touched (scopes are AsyncLocal and always disposed).
    /// </summary>
    public sealed class GbtPackIntegrationTests
    {
        private const string PackId = GbtPackCacheTests.PackId;
        private const string PackDesc = "某设计院机械建筑标准 [acme.std-pack] 1.0.0";
        private const string BuiltinDesc = "国标内置标准包 [builtin-gb] 1.5.0";
        private static readonly TimeSpan Generous = TimeSpan.FromMinutes(1);

        /// <summary>Same fixture pack, but with dimension.textHeightScale 2 so its dim preset differs from builtin-gb.</summary>
        internal static readonly string ScaledStyles = GbtPackFixture.J(
            "{'text':{'fontMode':'TTF','ttfFontFile':'仿宋_GB2312.ttf','shxFontFile':'gbenor.shx','bigFontFile':'gbcbig.shx'}," +
            "'dimension':{'textHeightScale':2,'arrowScale':1,'tickScale':0.5}}");

        internal static GbtStandardPack LoadPack(GbtPackFixture fx)
        {
            GbtStandardPack pack; string err;
            Assert.True(GbtPackLoader.TryLoad(fx.Root, GbtStandardPack.CurrentPluginVersion, out pack, out err), err);
            Assert.False(pack.IsBuiltin);
            return pack;
        }

        internal static GbtStandardPack LoadScaledPack()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("styles.json", ScaledStyles);
                return LoadPack(fx);
            }
        }

        private static GbtPackRuntime Bound(GbtTempCacheDir dir, GbtPackFixture fx)
        {
            var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
            GbtPackSyncResult r = rt.BindAndSyncSource(fx.Root, Generous, CancellationToken.None);
            if (!r.Succeeded) Assert.Fail("Bind failed: " + r.Status + ": " + r.Error);
            return rt;
        }

        private static List<string> LayerNames(List<GbtLayerSpec> layers)
        {
            var names = new List<string>();
            foreach (GbtLayerSpec l in layers) names.Add(l.Name);
            return names;
        }

        private static List<string> DisciplineNames(DisciplineSpec[] list)
        {
            var names = new List<string>();
            foreach (DisciplineSpec d in list) names.Add(d.Name);
            return names;
        }

        private static void AssertBuiltinViews()
        {
            Assert.True(GbtPackRuntime.EffectivePack.IsBuiltin);
            Assert.Equal(GbtLayerCatalog.GetBuiltinCommonLayers().Count, GbtLayerCatalog.GetCommonLayers().Count);
            Assert.Equal(GbtCatalog.GetBuiltinDisciplines().Length, GbtCatalog.GetActiveDisciplines().Length);
            Assert.Equal("MECH", GbtCatalog.GetDiscipline("机械").Code);
            Assert.Equal("MECH", GbtCatalog.GetDiscipline("不存在专业").Code);
        }

        // ------------------------------------------------------------------ scope routing

        [Fact]
        public void Scope_RoutesCatalogLookups_BuiltinExternalBuiltin()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack pack = LoadPack(fx);
                AssertBuiltinViews();

                using (GbtPackRuntime.UsePackScope(pack))
                {
                    Assert.Same(pack, GbtPackRuntime.EffectivePack);
                    Assert.Equal(new[] { "STD-粗实线", "STD-中心线" }, LayerNames(GbtLayerCatalog.GetCommonLayers()));
                    Assert.Equal(new[] { "STD-粗实线", "STD-中心线", "STD-墙体" }, LayerNames(GbtLayerCatalog.GetLayers("建筑")));
                    Assert.Equal(new[] { "机械", "建筑" }, DisciplineNames(GbtCatalog.GetActiveDisciplines()));
                    Assert.Equal("JZ", GbtCatalog.GetDiscipline("建筑").Code);

                    DisciplineSpec fallback = GbtCatalog.GetDiscipline("不存在专业");
                    Assert.Equal("机械", fallback.Name);
                    Assert.Equal("JX", fallback.Code);
                    Assert.Equal("机械字段1", fallback.Fields[0]);
                    // Stable per-pack instances (UI lists compare by reference).
                    Assert.Same(GbtCatalog.GetDiscipline("机械"), GbtCatalog.GetDiscipline("机械"));
                }

                AssertBuiltinViews();
            }
        }

        [Fact]
        public void Scope_NestedScopes_RestoreInOrder_DisposeIsIdempotent()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack a = LoadPack(fx);
                GbtStandardPack b = GbtStandardPack.CreateBuiltin();
                GbtStandardPack c = LoadScaledPack();
                GbtStandardPack outside = GbtPackRuntime.EffectivePack;

                using (GbtPackRuntime.UsePackScope(a))
                {
                    IDisposable inner = GbtPackRuntime.UsePackScope(b);
                    Assert.Same(b, GbtPackRuntime.EffectivePack);
                    inner.Dispose();
                    Assert.Same(a, GbtPackRuntime.EffectivePack);

                    using (GbtPackRuntime.UsePackScope(c))
                    {
                        inner.Dispose(); // second dispose of an already-closed scope must not restore anything
                        Assert.Same(c, GbtPackRuntime.EffectivePack);
                    }
                    Assert.Same(a, GbtPackRuntime.EffectivePack);
                }
                Assert.Same(outside, GbtPackRuntime.EffectivePack);
                Assert.ThrowsAny<ArgumentException>(() => GbtPackRuntime.UsePackScope(null));
            }
        }

        [Fact]
        public void Scope_ExceptionInsideScope_Unwinds()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack pack = LoadPack(fx);
                try
                {
                    using (GbtPackRuntime.UsePackScope(pack))
                    {
                        Assert.Same(pack, GbtPackRuntime.EffectivePack);
                        throw new InvalidOperationException("boom");
                    }
                }
                catch (InvalidOperationException) { }
                Assert.NotSame(pack, GbtPackRuntime.EffectivePack);
                AssertBuiltinViews();
            }
        }

        [Fact]
        public async Task Scope_IsAsyncLocal_ParallelFlowsAreIsolated()
        {
            using (var fx = new GbtPackFixture())
            using (var barrier = new Barrier(2))
            {
                GbtStandardPack external = LoadPack(fx);
                GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
                TimeSpan wait = TimeSpan.FromSeconds(30);

                Func<GbtStandardPack, int[]> flow = pack =>
                {
                    using (GbtPackRuntime.UsePackScope(pack))
                    {
                        Assert.True(barrier.SignalAndWait(wait)); // both scopes are open at the same time
                        int[] seen =
                        {
                            GbtCatalog.GetActiveDisciplines().Length,
                            GbtLayerCatalog.GetCommonLayers().Count,
                            ReferenceEquals(GbtPackRuntime.EffectivePack, pack) ? 1 : 0,
                        };
                        Assert.True(barrier.SignalAndWait(wait)); // neither scope closes before both have read
                        return seen;
                    }
                };

                Task<int[]> t1 = Task.Run(() => flow(external));
                Task<int[]> t2 = Task.Run(() => flow(builtin));
                int[][] results = await Task.WhenAll(t1, t2);

                Assert.Equal(new[] { 2, 2, 1 }, results[0]);
                Assert.Equal(new[] { GbtCatalog.GetBuiltinDisciplines().Length, GbtLayerCatalog.GetBuiltinCommonLayers().Count, 1 }, results[1]);
                AssertBuiltinViews();

                // A scope flows into work started inside it.
                using (GbtPackRuntime.UsePackScope(external))
                {
                    GbtStandardPack seenInTask = await Task.Run(() => GbtPackRuntime.EffectivePack);
                    Assert.Same(external, seenInTask);
                }
                AssertBuiltinViews();
            }
        }

        // ------------------------------------------------------------------ title block / dim preset under a pack

        [Fact]
        public void ResolveSlots_And_LoadDimPreset_FollowTheScopedPack()
        {
            GbtStandardPack pack = LoadScaledPack();
            GbtSettings s;
            using (GbtPackRuntime.UsePackScope(pack))
            {
                s = GbtSettings.CreateDefault();
                Assert.Equal("机械", s.Discipline);
                s.Fields["机械字段1"] = "ACME-用户值";

                List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
                Assert.Equal(GbtCatalog.FieldCount, slots.Count);
                for (int i = 0; i < slots.Count; i++)
                {
                    Assert.Equal(GbtTitleBlockModel.SlotTag(i), slots[i].Tag);
                    Assert.Equal("机械字段" + (i + 1), slots[i].Label);
                }
                Assert.Equal("ACME-用户值", slots[0].Value);
                Assert.StartsWith("GBT_TB_JX_A4_", GbtTitleBlockModel.GetTitleBlockName(s));

                DimPreset expected = pack.GetDimPreset(pack.GetDiscipline("机械"), GbtCatalog.GetPaper("A4"), 1);
                Assert.Equal(5.0, expected.TextHeight); // A4 2.5 × textFactor 1 × textHeightScale 2
                s.DimTextHeight = 3.5;
                GbtTitleBlockModel.LoadDimPreset(s);
                Assert.Equal(expected.TextHeight, s.DimTextHeight);
                Assert.Equal(expected.ArrowSize, s.DimArrowSize);
                Assert.Equal(expected.ExtendBeyond, s.DimExtendBeyond);
                Assert.Equal(expected.TextGap, s.DimTextGap);
                Assert.False(s.AlignDimTextWithDimensionLine);
            }

            // Same settings object under builtin-gb: builtin 机械 labels and the historical formula.
            DimPreset builtin = GbtCatalog.GetBuiltinDimPreset(GbtCatalog.GetDiscipline("机械"), GbtCatalog.GetPaper("A4"), 1);
            Assert.Equal(2.5, builtin.TextHeight);
            List<TitleBlockSlot> builtinSlots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal(GbtCatalog.GetBuiltinDisciplines()[0].Fields[0], builtinSlots[0].Label);
            foreach (TitleBlockSlot slot in builtinSlots)
            {
                Assert.DoesNotContain("机械字段", slot.Label);
                Assert.NotEqual("ACME-用户值", slot.Value);
            }
            Assert.StartsWith("GBT_TB_MECH_A4_", GbtTitleBlockModel.GetTitleBlockName(s));
            GbtTitleBlockModel.LoadDimPreset(s);
            Assert.Equal(builtin.TextHeight, s.DimTextHeight);
        }

        // ------------------------------------------------------------------ GBTPACK keyword parsing

        [Theory]
        [InlineData(null, (int)GbtPackActionTestValue.Status)]
        [InlineData("", (int)GbtPackActionTestValue.Status)]
        [InlineData("s", (int)GbtPackActionTestValue.Status)]
        [InlineData("状态", (int)GbtPackActionTestValue.Status)]
        [InlineData("L", (int)GbtPackActionTestValue.List)]
        [InlineData(" 列表 ", (int)GbtPackActionTestValue.List)]
        [InlineData("b", (int)GbtPackActionTestValue.Builtin)]
        [InlineData("内置", (int)GbtPackActionTestValue.Builtin)]
        [InlineData("C", (int)GbtPackActionTestValue.Cache)]
        [InlineData("缓存", (int)GbtPackActionTestValue.Cache)]
        [InlineData("p", (int)GbtPackActionTestValue.Path)]
        [InlineData("源目录", (int)GbtPackActionTestValue.Path)]
        public void TryParseAction_AcceptsLettersAndChineseNames(string keyword, int expected)
        {
            GbtPackAction action;
            Assert.True(GbtPackCommands.TryParseAction(keyword, out action));
            Assert.Equal(expected, (int)action);
        }

        [Theory]
        [InlineData("X")]
        [InlineData("同步")]
        [InlineData("SS")]
        public void TryParseAction_RejectsUnknownKeywords(string keyword)
        {
            GbtPackAction action;
            Assert.False(GbtPackCommands.TryParseAction(keyword, out action));
        }

        /// <summary>Public mirror of the internal GbtPackAction values (xUnit theory data must be public).</summary>
        public enum GbtPackActionTestValue { Status = 0, List = 1, Builtin = 2, Cache = 3, Path = 4 }

        [Fact]
        public void PackActionMirror_MatchesInternalEnum()
        {
            Assert.Equal((int)GbtPackAction.Status, (int)GbtPackActionTestValue.Status);
            Assert.Equal((int)GbtPackAction.List, (int)GbtPackActionTestValue.List);
            Assert.Equal((int)GbtPackAction.Builtin, (int)GbtPackActionTestValue.Builtin);
            Assert.Equal((int)GbtPackAction.Cache, (int)GbtPackActionTestValue.Cache);
            Assert.Equal((int)GbtPackAction.Path, (int)GbtPackActionTestValue.Path);
        }

        // ------------------------------------------------------------------ 状态(S) / 列表(L)

        [Fact]
        public void Status_FreshRuntime_IsBuiltin_AndWritesNothing()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.FormatStatus(rt);
                Assert.Equal(BuiltinDesc, GbtPackCommands.DescribePack(GbtStandardPack.CreateBuiltin()));
                Assert.Contains("当前规则包：" + BuiltinDesc, text);
                Assert.Contains("来源：内置", text);
                Assert.Contains("专业：" + GbtCatalog.GetBuiltinDisciplines().Length + " 个", text);
                Assert.Contains("缓存：" + dir.Root, text);
                Assert.Contains("源目录：未配置", text);
                Assert.Contains("最近同步：未配置外部源", text);
                Assert.DoesNotContain("提示：", text);
                Assert.False(Directory.Exists(dir.Root));
            }
        }

        [Fact]
        public void Status_BoundRuntime_ShowsSourceAndLastSync()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                string text = GbtPackCommands.FormatStatus(rt);
                Assert.Contains("当前规则包：" + PackDesc, text);
                Assert.Contains("来源：已同步", text);
                Assert.Contains("专业：2 个", text);
                Assert.Contains("源目录：" + fx.Root, text);
                Assert.Contains("最近同步：已更新到 1.0.0，复制 5 个文件，复用 0 个", text);

                // A new session over the same cache: offline-capable, nothing synced yet.
                var next = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string nextText = GbtPackCommands.FormatStatus(next);
                Assert.Contains("来源：本地缓存", nextText);
                Assert.Contains("最近同步：本次会话尚未同步", nextText);
            }
        }

        [Fact]
        public void List_EmptyCache_ShowsBuiltinOnly()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.FormatCachedList(rt);
                Assert.Contains("\n  * " + BuiltinDesc + "（内置）", text);
                Assert.Contains("（本地缓存中没有外部标准包）", text);
                Assert.Contains("（* 为当前使用的标准包）", text);
                Assert.False(Directory.Exists(dir.Root));
            }
        }

        [Fact]
        public void List_BoundPack_IsMarkedActive_WithSource()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                string text = GbtPackCommands.FormatCachedList(rt);
                Assert.Contains("\n    " + BuiltinDesc + "（内置）", text);
                Assert.Contains("\n  * " + PackDesc + "（源目录：" + fx.Root + "）", text);
                Assert.DoesNotContain("没有外部标准包", text);
            }
        }

        [Fact]
        public void List_CorruptEntry_IsMarkedUnavailable_AndLeftUntouched()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                Bound(dir, fx);
                string brokenDir = Path.Combine(dir.Root, "broken.pack");
                Directory.CreateDirectory(brokenDir);
                string pointer = Path.Combine(brokenDir, "current.json");
                byte[] garbage = { (byte)'{', (byte)'x', 0xFF, (byte)'"' };
                File.WriteAllBytes(pointer, garbage);

                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.FormatCachedList(rt);
                Assert.Contains("[broken.pack] 不可用：", text);
                Assert.Contains("\n  * " + PackDesc, text); // the healthy entry is still listed (and active)
                Assert.Equal(garbage, File.ReadAllBytes(pointer));
                Assert.Single(Directory.GetFileSystemEntries(brokenDir));
            }
        }

        // ------------------------------------------------------------------ 内置(B) / 缓存(C)

        [Fact]
        public void Builtin_ThenCached_KeepsBinding_AndNeverReportsUnboundSyncAsSuccess()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);

                Assert.Equal("已切换到内置标准包：" + BuiltinDesc + "。", GbtPackCommands.ActivateBuiltin(rt));
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                Assert.Contains("来源：内置", GbtPackCommands.FormatStatus(rt));

                // Source still configured, but builtin is active: nothing is synced, and it says so (single "。").
                string unbound = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("同步未成功：未同步，继续使用内置包：当前标准包未绑定源目录。\n", unbound);
                Assert.DoesNotContain("同步完成", unbound);
                Assert.DoesNotContain("。。", unbound);
                Assert.Contains("当前生效：" + BuiltinDesc + "（来源：内置）", unbound);

                Assert.Equal("已切换到缓存标准包：" + PackDesc + "。", GbtPackCommands.ActivateCached(rt, " " + PackId + " "));
                Assert.Equal(PackId, rt.ActivePackId);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                Assert.Equal(GbtPackSyncResult.SourceCache, rt.ActiveSourceKind);

                string resync = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：已是当前版本（1.0.0）。", resync);
            }
        }

        [Fact]
        public void Cache_EmptyMissingInvalidAndBuiltinIds()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));

                Assert.Equal("未输入标准包 id，未做任何更改。", GbtPackCommands.ActivateCached(rt, "  "));
                Assert.Equal("未输入标准包 id，未做任何更改。", GbtPackCommands.ActivateCached(rt, null));

                string missing = GbtPackCommands.ActivateCached(rt, "nope.pack");
                Assert.StartsWith("切换到缓存标准包“nope.pack”失败：", missing);
                Assert.EndsWith("当前仍使用：" + BuiltinDesc + "。", missing);
                Assert.DoesNotContain("。。", missing);
                Assert.True(rt.Current.IsBuiltin);

                string invalid = GbtPackCommands.ActivateCached(rt, "Bad..Id");
                Assert.Equal("切换到缓存标准包“Bad..Id”失败：标准包 id“Bad..Id”无效。当前仍使用：" + BuiltinDesc + "。", invalid);
                Assert.True(rt.Current.IsBuiltin);
                Assert.False(Directory.Exists(dir.Root));

                Assert.Equal("已切换到内置标准包：" + BuiltinDesc + "。", GbtPackCommands.ActivateCached(rt, GbtStandardPack.BuiltinId));
                Assert.True(rt.Current.IsBuiltin);
            }
        }

        // ------------------------------------------------------------------ 源目录(P)

        [Fact]
        public void Path_QuotedValidSource_BindsAndReportsUpdate()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.BindSource(rt, "  \"" + fx.Root + "\" ", Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：已更新到 1.0.0，复制 5 个文件，复用 0 个。\n", text);
                Assert.Contains("\n源目录：" + fx.Root + "\n", text);
                Assert.EndsWith("当前生效：" + PackDesc + "（来源：已同步）", text);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
            }
        }

        [Fact]
        public void Path_EmptyInput_ChangesNothing()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                Assert.Equal("未输入源目录，未做任何更改。", GbtPackCommands.BindSource(rt, "   ", Generous, CancellationToken.None));
                Assert.Equal("未输入源目录，未做任何更改。", GbtPackCommands.BindSource(rt, "\"\"", Generous, CancellationToken.None));
                Assert.True(rt.Current.IsBuiltin);
                Assert.False(Directory.Exists(dir.Root));
            }
        }

        [Fact]
        public void Path_InvalidSource_ReportsFailure_KeepsBuiltin()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                fx.Tamper("checks.json");
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.BindSource(rt, fx.Root, Generous, CancellationToken.None);
                Assert.StartsWith("同步未成功：源目录无效，未更新：", text);
                Assert.DoesNotContain("同步完成", text);
                Assert.DoesNotContain("。。", text);
                Assert.EndsWith("当前生效：" + BuiltinDesc + "（来源：内置）", text);
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal("", rt.ConfiguredSourceRoot ?? "");
            }
        }

        // ------------------------------------------------------------------ GBTPACKSYNC

        [Fact]
        public void Sync_NewVersion_ReportsUpdatedCounts_AndApplies()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                GbtPackCacheTests.BumpTo110(fx);

                string text = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：已更新到 1.1.0（原 1.0.0），复制 1 个文件，复用 4 个。\n", text);
                Assert.DoesNotContain("本次未生效", text);
                Assert.EndsWith("当前生效：某设计院机械建筑标准 [acme.std-pack] 1.1.0（来源：已同步）", text);
                Assert.Equal(new Version(1, 1, 0), rt.Current.Manifest.Version);
                Assert.Contains("最近同步：已更新到 1.1.0（原 1.0.0）", GbtPackCommands.FormatStatus(rt));
            }
        }

        [Fact]
        public void Sync_SameVersion_ReportsAlreadyCurrent()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                string text = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：已是当前版本（1.0.0）。\n", text);
                Assert.DoesNotContain("已更新", text);
                Assert.EndsWith("当前生效：" + PackDesc + "（来源：已同步）", text);
            }
        }

        [Fact]
        public void Sync_InvalidSource_FallsBackToCachedPack()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                Bound(dir, fx);
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root)); // new session: pack comes from the cache
                GbtPackCacheTests.BumpTo110(fx);
                fx.Tamper("layers.json");

                string text = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("同步未成功：源目录无效，未更新：", text);
                Assert.DoesNotContain("同步完成", text);
                Assert.DoesNotContain("。。", text);
                Assert.Contains("\n源目录：" + fx.Root + "\n", text);
                Assert.EndsWith("当前生效：" + PackDesc + "（来源：本地缓存）", text);
                Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version);
                Assert.Contains("提示：", GbtPackCommands.FormatStatus(rt));
            }
        }

        [Fact]
        public async Task Sync_TimedOut_ReportsFailure_AndKeepsCurrentPack()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var release = new ManualResetEventSlim())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                GbtPackCache cache = rt.Cache;
                GbtPackCacheTests.BumpTo110(fx);

                var timeoutFires = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                cache.TimeoutDelayOverride = (t, c) => timeoutFires.Task;
                cache.SourceFileReaderOverride = (root, rel) =>
                {
                    if (rel == "layers.json") { timeoutFires.TrySetResult(true); release.Wait(); }
                    return File.ReadAllBytes(Path.Combine(root, rel));
                };

                string text;
                try
                {
                    text = GbtPackCommands.SyncConfigured(rt, TimeSpan.FromSeconds(5), CancellationToken.None);
                }
                finally
                {
                    release.Set();
                }
                Assert.StartsWith("同步未成功：同步超时，未更新", text);
                Assert.DoesNotContain("同步完成", text);
                Assert.DoesNotContain("。。", text);
                Assert.EndsWith("当前生效：" + PackDesc + "（来源：已同步）", text);
                Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version);

                Task<GbtPackSyncResult> late = cache.LastWorkerTask;
                if (late != null) await late;
                Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version); // a late worker never publishes to Current
            }
        }

        [Fact]
        public void Sync_Unconfigured_SaysSoWithoutTouchingDisk()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string text = GbtPackCommands.SyncConfigured(rt, Generous, CancellationToken.None);
                Assert.StartsWith("未配置外部标准包源目录，未同步。", text);
                Assert.DoesNotContain("同步完成", text);
                Assert.DoesNotContain("源目录：", text);
                Assert.EndsWith("当前生效：" + BuiltinDesc + "（来源：内置）", text);
                Assert.False(Directory.Exists(dir.Root));
            }
        }

        // ------------------------------------------------------------------ R1-02: corrupt selection.json is never overwritten

        private static readonly byte[] CorruptSelectionBytes = { (byte)'{', (byte)'x', 0xFF, (byte)'"' };

        private static string SelectionFilePath(GbtPackCache c) { return Path.Combine(c.CacheRoot, "selection.json"); }

        /// <summary>Cache holding a valid synced acme pack (no selection written), then a corrupt selection.json.</summary>
        private static GbtPackRuntime CorruptSelectionRuntime(GbtTempCacheDir dir, GbtPackFixture fx)
        {
            var cache = new GbtPackCache(dir.Root);
            Assert.True(cache.Sync(fx.Root, null, CancellationToken.None).Succeeded);
            Assert.False(File.Exists(SelectionFilePath(cache)));
            File.WriteAllBytes(SelectionFilePath(cache), CorruptSelectionBytes);

            var rt = new GbtPackRuntime(cache);
            rt.EnsureInitialized();
            Assert.True(rt.Current.IsBuiltin);
            Assert.Equal(GbtPackSyncResult.SourceBuiltin, rt.ActiveSourceKind);
            Assert.False(string.IsNullOrEmpty(rt.LastError));
            Assert.Contains("selection.json", rt.LastError);
            return rt;
        }

        private static void AssertCorruptSelectionKept(GbtPackRuntime rt)
        {
            Assert.Equal(CorruptSelectionBytes, File.ReadAllBytes(SelectionFilePath(rt.Cache)));
            Assert.True(rt.Current.IsBuiltin);
            Assert.Equal(GbtStandardPack.BuiltinId, rt.ActivePackId);
            Assert.Equal(GbtPackSyncResult.SourceBuiltin, rt.ActiveSourceKind);
            Assert.Equal("", rt.ConfiguredSourceRoot ?? "");
            Assert.False(string.IsNullOrEmpty(rt.LastError));
            string status = GbtPackCommands.FormatStatus(rt);
            Assert.Contains("当前规则包：" + BuiltinDesc, status);
            Assert.Contains("来源：内置", status);
            Assert.Contains("提示：", status);
        }

        [Fact]
        public void CorruptSelection_CacheSave_RefusesToOverwrite_R1_02()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var cache = new GbtPackCache(dir.Root);
                Directory.CreateDirectory(dir.Root);
                File.WriteAllBytes(SelectionFilePath(cache), CorruptSelectionBytes);

                string err;
                Assert.False(cache.TrySaveSelection(GbtPackSelection.CreateBuiltin(), out err));
                Assert.StartsWith(GbtPackCache.SelectionCorruptRefusal, err);
                Assert.True(err.Length > GbtPackCache.SelectionCorruptRefusal.Length); // the parse error is appended
                Assert.Equal(CorruptSelectionBytes, File.ReadAllBytes(SelectionFilePath(cache)));
            }
        }

        [Fact]
        public void CorruptSelection_Builtin_IsRefused_AndChangesNothing_R1_02()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = CorruptSelectionRuntime(dir, fx);
                string text = GbtPackCommands.ActivateBuiltin(rt);
                Assert.StartsWith("切换到内置标准包失败：" + GbtPackCache.SelectionCorruptRefusal, text);
                Assert.EndsWith("当前仍使用：" + BuiltinDesc + "。", text);
                Assert.DoesNotContain("已切换", text);
                Assert.DoesNotContain("。。", text);
                AssertCorruptSelectionKept(rt);
            }
        }

        [Fact]
        public void CorruptSelection_Cached_IsRefused_AndChangesNothing_R1_02()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = CorruptSelectionRuntime(dir, fx);
                string text = GbtPackCommands.ActivateCached(rt, PackId);
                Assert.StartsWith("切换到缓存标准包“" + PackId + "”失败：" + GbtPackCache.SelectionCorruptRefusal, text);
                Assert.EndsWith("当前仍使用：" + BuiltinDesc + "。", text);
                Assert.DoesNotContain("已切换", text);
                Assert.DoesNotContain("。。", text);
                AssertCorruptSelectionKept(rt);
            }
        }

        [Fact]
        public void CorruptSelection_Path_IsRefused_PackNotActivated_R1_02()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = CorruptSelectionRuntime(dir, fx);
                string text = GbtPackCommands.BindSource(rt, fx.Root, Generous, CancellationToken.None);
                Assert.StartsWith("同步未成功：同步失败，未更新：" + GbtPackCache.SelectionCorruptRefusal, text);
                Assert.DoesNotContain("同步完成", text);
                Assert.DoesNotContain("。。", text);
                Assert.EndsWith("当前生效：" + BuiltinDesc + "（来源：内置）", text);
                Assert.Equal(GbtPackSyncStatus.Failed, rt.LastSyncResult.Status);
                Assert.StartsWith(GbtPackCache.SelectionCorruptRefusal, rt.LastError);
                AssertCorruptSelectionKept(rt);

                // Repairing the file by hand (removing it) makes the same commands work again.
                File.Delete(SelectionFilePath(rt.Cache));
                string retry = GbtPackCommands.BindSource(rt, fx.Root, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：", retry);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Null(rt.LastError);
            }
        }

        [Fact]
        public void ValidSelection_PathBuiltinCached_AllSucceed_R1_02_PositiveControl()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                string bind = GbtPackCommands.BindSource(rt, fx.Root, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：", bind);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                byte[] afterBind = File.ReadAllBytes(SelectionFilePath(rt.Cache));

                Assert.Equal("已切换到内置标准包：" + BuiltinDesc + "。", GbtPackCommands.ActivateBuiltin(rt));
                Assert.True(rt.Current.IsBuiltin);
                Assert.NotEqual(afterBind, File.ReadAllBytes(SelectionFilePath(rt.Cache)));

                Assert.Equal("已切换到缓存标准包：" + PackDesc + "。", GbtPackCommands.ActivateCached(rt, PackId));
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Null(rt.LastError);
                Assert.DoesNotContain("提示：", GbtPackCommands.FormatStatus(rt));

                GbtPackSelection sel; string err;
                Assert.True(rt.Cache.TryLoadSelection(out sel, out err), err);
                Assert.Equal(PackId, sel.ActivePackId);
            }
        }

        // ------------------------------------------------------------------ R1-04: CAD-illegal discipline names never activate

        [Fact]
        public void Path_IllegalDisciplineName_IsRejected_PreviousPackAndSelectionKept_R1_04()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                byte[] selection = File.ReadAllBytes(SelectionFilePath(rt.Cache));
                byte[] pointer = File.ReadAllBytes(GbtPackCacheTests.PointerPath(rt.Cache));

                foreach (string[] c in GbtPackLoaderTests.IllegalDisciplineNames)
                {
                    foreach (bool inManifest in new[] { true, false })
                    {
                        using (var bad = new GbtPackFixture())
                        {
                            bad.SetManifestField("version", "\"1.1.0\"");
                            GbtPackLoaderTests.WithExtraDiscipline(bad, c[0], inManifest);

                            string text = GbtPackCommands.BindSource(rt, bad.Root, Generous, CancellationToken.None);
                            Assert.StartsWith("同步未成功：", text);
                            Assert.Contains(c[1], text);
                            Assert.DoesNotContain("同步完成", text);
                            Assert.EndsWith("当前生效：" + PackDesc + "（来源：已同步）", text);

                            Assert.Equal(PackId, rt.Current.Manifest.Id);
                            Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version);
                            Assert.False(rt.Current.HasDiscipline(c[0]));
                            Assert.Equal(GbtPackSyncResult.SourceSynced, rt.ActiveSourceKind);
                            Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                            Assert.Equal(selection, File.ReadAllBytes(SelectionFilePath(rt.Cache)));
                            Assert.Equal(pointer, File.ReadAllBytes(GbtPackCacheTests.PointerPath(rt.Cache)));
                        }
                    }
                }

                // Default discipline that is CAD-illegal is rejected the same way.
                using (var bad = new GbtPackFixture())
                {
                    bad.SetManifestField("version", "\"1.1.0\"");
                    bad.SetManifestField("defaultDiscipline", "\"结构/土建\"");
                    string text = GbtPackCommands.BindSource(rt, bad.Root, Generous, CancellationToken.None);
                    Assert.StartsWith("同步未成功：", text);
                    Assert.Contains("defaultDiscipline", text);
                    Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version);
                    Assert.Equal(selection, File.ReadAllBytes(SelectionFilePath(rt.Cache)));
                    Assert.Equal(pointer, File.ReadAllBytes(GbtPackCacheTests.PointerPath(rt.Cache)));
                }
            }
        }

        [Fact]
        public void Path_IllegalDisciplineName_OnFreshRuntime_StaysBuiltin_R1_04()
        {
            using (var dir = new GbtTempCacheDir())
            using (var bad = new GbtPackFixture())
            {
                GbtPackLoaderTests.WithExtraDiscipline(bad, "结构/土建");
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                GbtPackSyncResult r = rt.BindAndSyncSource(bad.Root, Generous, CancellationToken.None);
                Assert.False(r.Succeeded);
                Assert.Contains("CAD 非法字符", r.Error);
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(GbtPackSyncResult.SourceBuiltin, rt.ActiveSourceKind);
                Assert.Equal("", rt.ConfiguredSourceRoot ?? "");
                Assert.False(File.Exists(SelectionFilePath(rt.Cache)));
            }
        }

        [Fact]
        public void Path_LegalExtraDisciplineNames_BindAndActivate_R1_04_PositiveControl()
        {
            foreach (string name in GbtPackLoaderTests.LegalExtraDisciplineNames)
            {
                using (var dir = new GbtTempCacheDir())
                using (var fx = new GbtPackFixture())
                {
                    GbtPackLoaderTests.WithExtraDiscipline(fx, name);
                    var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                    string text = GbtPackCommands.BindSource(rt, fx.Root, Generous, CancellationToken.None);
                    Assert.StartsWith("同步完成：", text);
                    Assert.Equal(PackId, rt.Current.Manifest.Id);
                    Assert.True(rt.Current.HasDiscipline(name), name);
                    Assert.Equal(GbtPackSyncResult.SourceSynced, rt.ActiveSourceKind);
                    Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                    Assert.Null(rt.LastError);
                }
            }
        }

        // ------------------------------------------------------------------ FormatSyncReport contract

        [Theory]
        [InlineData((int)GbtPackSyncStatus.TimedOut, "同步超时，未更新")]
        [InlineData((int)GbtPackSyncStatus.InvalidSource, "源目录无效，未更新")]
        [InlineData((int)GbtPackSyncStatus.Failed, "同步失败，未更新")]
        [InlineData((int)GbtPackSyncStatus.Busy, "已有同步任务在进行中")]
        [InlineData((int)GbtPackSyncStatus.UsingCached, "未同步，继续使用本地缓存")]
        [InlineData((int)GbtPackSyncStatus.UsingBuiltin, "未同步，继续使用内置包")]
        public void FormatSyncReport_NeverShowsFailureAsSuccess(int status, string outcome)
        {
            var r = new GbtPackSyncResult((GbtPackSyncStatus)status, GbtStandardPack.CreateBuiltin(),
                GbtPackSyncResult.SourceBuiltin, "原因说明。", 0, 0, null, null, null);
            Assert.False(r.Succeeded);
            string text = GbtPackCommands.FormatSyncReport(r, @"\\server\share\pack");
            Assert.StartsWith("同步未成功：" + outcome, text);
            Assert.DoesNotContain("同步完成", text);
            Assert.DoesNotContain("已是当前版本", text);
            Assert.DoesNotContain("。。", text);
            Assert.Contains("\n源目录：\\\\server\\share\\pack\n", text);
            Assert.EndsWith("当前生效：" + BuiltinDesc + "（来源：内置）", text);
        }

        [Fact]
        public void FormatSyncReport_UnchangedReadsAlreadyCurrent()
        {
            GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
            var r = new GbtPackSyncResult(GbtPackSyncStatus.Unchanged, builtin, GbtPackSyncResult.SourceSynced, null,
                0, 0, null, builtin.Manifest.Version, builtin.Manifest.Version);
            string text = GbtPackCommands.FormatSyncReport(r, "D:\\pack");
            Assert.StartsWith("同步完成：已是当前版本（1.5.0）。\n", text);
            Assert.DoesNotContain("已更新", text);
        }
    }
}
