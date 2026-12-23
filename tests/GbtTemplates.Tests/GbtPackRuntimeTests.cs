using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S1b: runtime selection, binding, background pending results and generation fencing.</summary>
    public sealed class GbtPackRuntimeTests
    {
        private const string PackId = GbtPackCacheTests.PackId;
        private static readonly TimeSpan Generous = TimeSpan.FromMinutes(1);

        private static string SelectionPath(GbtPackCache c) { return Path.Combine(c.CacheRoot, "selection.json"); }

        private static GbtPackRuntime Bound(GbtTempCacheDir dir, GbtPackFixture fx)
        {
            var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
            GbtPackSyncResult r = rt.BindAndSyncSource(fx.Root, Generous, CancellationToken.None);
            if (!r.Succeeded) Assert.Fail("Bind failed: " + r.Status + ": " + r.Error);
            return rt;
        }

        [Fact]
        public void NewRuntime_StartsWithBuiltin_WithoutTouchingDisk()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                Assert.True(rt.Current.IsBuiltin);
                Assert.False(rt.IsInitialized);
                rt.EnsureInitialized();
                rt.EnsureInitialized();
                Assert.True(rt.IsInitialized);
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(GbtStandardPack.BuiltinId, rt.ActivePackId);
                Assert.Equal(GbtPackSyncResult.SourceBuiltin, rt.ActiveSourceKind);
                Assert.Null(rt.LastError);
                Assert.False(Directory.Exists(dir.Root));

                Task completion;
                Assert.False(rt.StartBackgroundSyncIfConfigured(Generous, out completion));
                Assert.True(completion.IsCompleted);
            }
        }

        [Fact]
        public async Task BindAndSync_PersistsSelection_AndNewRuntimeRecoversOffline()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Equal(PackId, rt.ActivePackId);
                Assert.Equal(PackId, rt.BoundPackId);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                Assert.Equal(GbtPackSyncResult.SourceSynced, rt.ActiveSourceKind);
                Assert.Equal(GbtPackSyncStatus.Updated, rt.LastSyncResult.Status);

                fx.Dispose();
                var offline = new GbtPackRuntime(new GbtPackCache(dir.Root));
                offline.EnsureInitialized();
                Assert.Equal(PackId, offline.Current.Manifest.Id);
                Assert.Equal(GbtPackSyncResult.SourceCache, offline.ActiveSourceKind);
                Assert.Null(offline.LastError);

                GbtPackSyncResult r = await offline.SyncConfiguredAsync(Generous, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, r.Status);
                Assert.Equal(PackId, r.Pack.Manifest.Id);
                Assert.Equal(PackId, offline.Current.Manifest.Id);
                Assert.Equal(r.Error, offline.LastError);
            }
        }

        [Fact]
        public void CorruptSelection_UsesBuiltin_KeepsBytes_ReportsError()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var cache = new GbtPackCache(dir.Root);
                Directory.CreateDirectory(dir.Root);
                byte[] garbage = { (byte)'{', (byte)'x', 0xFF, (byte)'"' };
                File.WriteAllBytes(SelectionPath(cache), garbage);

                GbtPackSelection sel; string err;
                Assert.False(cache.TryLoadSelection(out sel, out err));
                Assert.True(sel.IsBuiltin);

                var rt = new GbtPackRuntime(cache);
                rt.EnsureInitialized();
                Assert.True(rt.Current.IsBuiltin);
                Assert.Contains("selection.json", rt.LastError);
                Assert.Equal(garbage, File.ReadAllBytes(SelectionPath(cache)));
            }
        }

        [Fact]
        public void SelectionOfMissingPack_FallsBackToBuiltin_WithError()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var cache = new GbtPackCache(dir.Root);
                string err;
                Assert.True(cache.TrySaveSelection(new GbtPackSelection(PackId, "", ""), out err), err);
                byte[] bytes = File.ReadAllBytes(SelectionPath(cache));

                var rt = new GbtPackRuntime(cache);
                rt.EnsureInitialized();
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(PackId, rt.ActivePackId);
                Assert.False(string.IsNullOrEmpty(rt.LastError));
                Assert.Equal(bytes, File.ReadAllBytes(SelectionPath(cache)));
            }
        }

        [Fact]
        public async Task BoundSource_SwitchedToAnotherPack_IsRejected_ActivePackKept()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                byte[] selection = File.ReadAllBytes(SelectionPath(rt.Cache));
                fx.SetManifestField("id", "\"other.pack\"");

                GbtPackSyncResult r = await rt.SyncConfiguredAsync(Generous, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.Equal(PackId, r.Pack.Manifest.Id);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Equal(PackId, rt.ActivePackId);
                Assert.Equal(selection, File.ReadAllBytes(SelectionPath(rt.Cache)));
                Assert.False(Directory.Exists(Path.Combine(dir.Root, "other.pack")));
            }
        }

        [Fact]
        public void FailedBind_LeavesCurrentAndSelectionUntouched()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var bad = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                byte[] selection = File.ReadAllBytes(SelectionPath(rt.Cache));
                bad.SetManifestField("id", "\"other.pack\"");
                bad.Tamper("checks.json");

                GbtPackSyncResult r = rt.BindAndSyncSource(bad.Root, Generous, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.Same(rt.Current, r.Pack);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);
                Assert.Equal(selection, File.ReadAllBytes(SelectionPath(rt.Cache)));
                Assert.Equal(r.Error, rt.LastError);
            }
        }

        [Fact]
        public async Task BindTimeout_ThenSwitchToBuiltin_LateWorkerPublishesNothing()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var release = new ManualResetEventSlim())
            {
                var cache = new GbtPackCache(dir.Root);
                var timeoutFires = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                cache.TimeoutDelayOverride = (t, c) => timeoutFires.Task;
                cache.SourceFileReaderOverride = (root, rel) =>
                {
                    if (rel == "layers.json") { timeoutFires.TrySetResult(true); release.Wait(); }
                    return File.ReadAllBytes(Path.Combine(root, rel));
                };
                var rt = new GbtPackRuntime(cache);

                GbtPackSyncResult r = rt.BindAndSyncSource(fx.Root, TimeSpan.FromSeconds(5), CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.TimedOut, r.Status);
                Assert.True(rt.Current.IsBuiltin);
                Task<GbtPackSyncResult> late = cache.LastWorkerTask;
                Assert.False(late.IsCompleted);

                string err;
                Assert.True(rt.TryActivateBuiltin(out err), err);
                release.Set();
                GbtPackSyncResult lateResult = await late;

                Assert.Equal(GbtPackSyncStatus.TimedOut, lateResult.Status);
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(GbtStandardPack.BuiltinId, rt.ActivePackId);
                Assert.Equal("", rt.BoundPackId);
                Assert.False(File.Exists(GbtPackCacheTests.PointerPath(cache)));
                Assert.Empty(GbtPackCacheTests.Snapshots(cache));

                GbtPackSelection sel;
                Assert.True(cache.TryLoadSelection(out sel, out err), err);
                Assert.True(sel.IsBuiltin);
                Assert.Equal("", sel.BoundPackId);
            }
        }

        [Fact]
        public async Task BackgroundSync_ParksUpdate_AppliedOnlyAtCommandBoundary()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                GbtStandardPack before = rt.Current;
                GbtPackCacheTests.BumpTo110(fx);

                Task completion;
                Assert.True(rt.StartBackgroundSyncIfConfigured(Generous, out completion));
                await completion;
                Assert.Same(before, rt.Current); // never mutated from the background
                Assert.True(rt.HasPendingResult);
                Assert.Equal(GbtPackSyncStatus.Updated, rt.LastSyncResult.Status);

                GbtPackSyncResult applied;
                Assert.True(rt.TryApplyPendingResult(out applied));
                Assert.Equal(new Version(1, 1, 0), rt.Current.Manifest.Version);
                Assert.Equal(3, rt.Current.GetCommonLayers()[0].Aci);
                Assert.Equal(GbtPackSyncResult.SourceSynced, rt.ActiveSourceKind);
                Assert.False(rt.TryApplyPendingResult(out applied));
                Assert.Null(applied);
            }
        }

        [Fact]
        public async Task BackgroundResult_IsDiscarded_AfterSwitchingToBuiltin()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                GbtPackCacheTests.BumpTo110(fx);

                Task completion;
                Assert.True(rt.StartBackgroundSyncIfConfigured(Generous, out completion));
                await completion;
                Assert.True(rt.HasPendingResult);

                string err;
                Assert.True(rt.TryActivateBuiltin(out err), err);
                GbtPackSyncResult applied;
                Assert.False(rt.TryApplyPendingResult(out applied));
                Assert.True(rt.Current.IsBuiltin);
                Assert.False(rt.StartBackgroundSyncIfConfigured(Generous, out completion)); // builtin active -> no sync
            }
        }

        [Fact]
        public async Task InFlightBackgroundSync_FencedBySwitch_PublishesNothing()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var atCommit = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                byte[] pointer = File.ReadAllBytes(GbtPackCacheTests.PointerPath(rt.Cache));
                GbtPackCacheTests.BumpTo110(fx);
                rt.Cache.BeforeCommitPointerHook = id => { atCommit.Set(); release.Wait(); };

                Task completion;
                Assert.True(rt.StartBackgroundSyncIfConfigured(Generous, out completion));
                Assert.True(atCommit.Wait(Generous));
                Assert.True(rt.IsSyncRunning);
                Assert.Equal(GbtPackSyncStatus.Busy, (await rt.SyncConfiguredAsync(Generous, CancellationToken.None)).Status);

                string err;
                Assert.True(rt.TryActivateBuiltin(out err), err);
                release.Set();
                await completion;

                GbtPackSyncResult applied;
                Assert.False(rt.HasPendingResult);
                Assert.False(rt.TryApplyPendingResult(out applied));
                Assert.True(rt.Current.IsBuiltin);
                Assert.Equal(pointer, File.ReadAllBytes(GbtPackCacheTests.PointerPath(rt.Cache)));
                Assert.Single(GbtPackCacheTests.Snapshots(rt.Cache));
            }
        }

        // ------------------------------------------------------------------ R1-03: cross-process convergence

        /// <summary>
        /// Runtime A (bound, v1.0.0 / ACI 6) and an initialized second runtime B over the SAME cache directory;
        /// then the source moves to v1.1.0 (ACI 3) and A publishes it, so B's cache sync can only say "Unchanged".
        /// </summary>
        private static GbtPackRuntime SecondRuntimeBehindPublishedUpdate(GbtTempCacheDir dir, GbtPackFixture fx)
        {
            fx.WriteJson("layers.json", GbtPackCacheTests.LayersWithAci("6"));
            GbtPackRuntime a = Bound(dir, fx);
            var b = new GbtPackRuntime(new GbtPackCache(dir.Root));
            b.EnsureInitialized();
            Assert.Equal(new Version(1, 0, 0), b.Current.Manifest.Version);
            Assert.Equal(6, b.Current.GetCommonLayers()[0].Aci);
            Assert.Equal(GbtPackSyncResult.SourceCache, b.ActiveSourceKind);

            GbtPackCacheTests.BumpTo110(fx);
            GbtPackSyncResult ra = a.SyncConfiguredAndApply(Generous, CancellationToken.None);
            Assert.Equal(GbtPackSyncStatus.Updated, ra.Status);
            Assert.Equal(new Version(1, 1, 0), a.Current.Manifest.Version);
            Assert.Equal(3, a.Current.GetCommonLayers()[0].Aci);
            Assert.Equal(new Version(1, 0, 0), b.Current.Manifest.Version); // untouched until B syncs
            return b;
        }

        [Fact]
        public void ForegroundSync_CacheUnchangedByOtherProcess_StillAdoptsNewSnapshot_R1_03()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime b = SecondRuntimeBehindPublishedUpdate(dir, fx);

                GbtPackSyncResult r = b.SyncConfiguredAndApply(Generous, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Updated, r.Status);
                Assert.Equal(0, r.CopiedFiles);
                Assert.Equal(new Version(1, 0, 0), r.PreviousVersion);
                Assert.Equal(new Version(1, 1, 0), r.NewVersion);
                Assert.Same(b.Current, r.Pack);
                Assert.Equal(new Version(1, 1, 0), b.Current.Manifest.Version);
                Assert.Equal(3, b.Current.GetCommonLayers()[0].Aci);
                Assert.Equal(GbtPackSyncResult.SourceSynced, b.ActiveSourceKind);
                Assert.Null(b.LastError);
                Assert.False(b.HasPendingResult);

                // Converged: the next sync is a genuine no-op.
                GbtPackSyncResult again = b.SyncConfiguredAndApply(Generous, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Unchanged, again.Status);
                Assert.Equal(0, again.CopiedFiles);
                Assert.Same(b.Current, again.Pack);
                Assert.Equal(3, b.Current.GetCommonLayers()[0].Aci);
                Assert.StartsWith("同步完成：已是当前版本（1.1.0）。", GbtPackCommands.SyncConfigured(b, Generous, CancellationToken.None));
            }
        }

        [Fact]
        public void ForegroundSync_CommandText_ReportsUpdateFromOtherProcess_R1_03()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime b = SecondRuntimeBehindPublishedUpdate(dir, fx);
                string text = GbtPackCommands.SyncConfigured(b, Generous, CancellationToken.None);
                Assert.StartsWith("同步完成：已更新到 1.1.0（原 1.0.0），复制 0 个文件", text);
                Assert.DoesNotContain("本次未生效", text);
                Assert.DoesNotContain("已是当前版本", text);
                Assert.Equal(3, b.Current.GetCommonLayers()[0].Aci);
            }
        }

        [Fact]
        public async Task BackgroundSync_CacheUnchangedByOtherProcess_ParksAndApplies_R1_03()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime b = SecondRuntimeBehindPublishedUpdate(dir, fx);
                GbtStandardPack before = b.Current;

                Task completion;
                Assert.True(b.StartBackgroundSyncIfConfigured(Generous, out completion));
                await completion;
                Assert.Same(before, b.Current); // never mutated from the background
                Assert.Equal(new Version(1, 0, 0), b.Current.Manifest.Version);
                Assert.True(b.HasPendingResult);
                Assert.Equal(GbtPackSyncStatus.Updated, b.LastSyncResult.Status);

                GbtPackSyncResult applied;
                Assert.True(b.TryApplyPendingResult(out applied));
                Assert.Equal(new Version(1, 1, 0), b.Current.Manifest.Version);
                Assert.Equal(3, b.Current.GetCommonLayers()[0].Aci);
                Assert.Equal(GbtPackSyncResult.SourceSynced, b.ActiveSourceKind);
                Assert.Equal(new Version(1, 0, 0), applied.PreviousVersion);
                Assert.False(b.TryApplyPendingResult(out applied));

                // Converged: another background sync parks nothing.
                Assert.True(b.StartBackgroundSyncIfConfigured(Generous, out completion));
                await completion;
                Assert.False(b.HasPendingResult);
                Assert.Equal(GbtPackSyncStatus.Unchanged, b.LastSyncResult.Status);
            }
        }

        [Fact]
        public async Task BackgroundSync_CacheUnchangedByOtherProcess_FencedBySwitch_R1_03()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                GbtPackRuntime b = SecondRuntimeBehindPublishedUpdate(dir, fx);

                Task completion;
                Assert.True(b.StartBackgroundSyncIfConfigured(Generous, out completion));
                await completion;
                Assert.True(b.HasPendingResult);

                string err;
                Assert.True(b.TryActivateBuiltin(out err), err);
                GbtPackSyncResult applied;
                Assert.False(b.TryApplyPendingResult(out applied));
                Assert.Null(applied);
                Assert.True(b.Current.IsBuiltin);
                Assert.Equal(GbtStandardPack.BuiltinId, b.ActivePackId);
            }
        }

        [Fact]
        public void ActivateCached_ValidatesFirst_AndForgetsBindingForOtherPacks()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var other = new GbtPackFixture())
            {
                GbtPackRuntime rt = Bound(dir, fx);
                string err;
                Assert.True(rt.TryActivateBuiltin(out err), err);
                Assert.Equal(PackId, rt.BoundPackId); // binding survives a temporary builtin switch

                Assert.True(rt.TryActivateCached(PackId, out err), err);
                Assert.Equal(PackId, rt.Current.Manifest.Id);
                Assert.Equal(GbtPackSyncResult.SourceCache, rt.ActiveSourceKind);
                Assert.Equal(fx.Root, rt.ConfiguredSourceRoot);

                Assert.False(rt.TryActivateCached("missing.pack", out err));
                Assert.False(string.IsNullOrEmpty(err));
                Assert.False(rt.TryActivateCached("..\\evil", out err));
                Assert.Equal(PackId, rt.Current.Manifest.Id);

                other.SetManifestField("id", "\"other.pack\"");
                Assert.True(rt.Cache.Sync(other.Root, null, CancellationToken.None).Succeeded);
                Assert.True(rt.TryActivateCached("other.pack", out err), err);
                Assert.Equal("other.pack", rt.Current.Manifest.Id);
                Assert.Equal("", rt.BoundPackId);
                Assert.Equal("", rt.ConfiguredSourceRoot);

                var reloaded = new GbtPackRuntime(new GbtPackCache(dir.Root));
                reloaded.EnsureInitialized();
                Assert.Equal("other.pack", reloaded.Current.Manifest.Id);
                Assert.Equal("", reloaded.BoundPackId);
            }
        }
    }
}
