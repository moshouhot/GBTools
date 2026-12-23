using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>Temp cache root for V15-S1b tests (deleted on dispose).</summary>
    internal sealed class GbtTempCacheDir : IDisposable
    {
        public GbtTempCacheDir() { Root = Path.Combine(Path.GetTempPath(), "gbtcache-" + Guid.NewGuid().ToString("N")); }

        public string Root { get; private set; }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>V15-S1b: versioned local pack cache — incremental sync, atomic publish, fencing and fault recovery.</summary>
    public sealed class GbtPackCacheTests
    {
        internal const string PackId = "acme.std-pack";

        internal static string LayersWithAci(string aci)
        {
            return "{\"common\":[" + GbtPackFixture.Layer("STD-粗实线", aci, "'Continuous'", "50") + "," +
                GbtPackFixture.Layer("STD-中心线", "1", "'center'", "25") + "],\"groups\":[{\"discipline\":\"建筑\",\"layers\":[" +
                GbtPackFixture.Layer("STD-墙体", "7", "'Continuous'", "70") + "]}]}";
        }

        /// <summary>Source v1.1.0 that differs from v1.0.0 only in layers.json (first layer ACI 3).</summary>
        internal static void BumpTo110(GbtPackFixture fx)
        {
            fx.WriteJson("layers.json", LayersWithAci("3"));
            fx.SetManifestField("version", "\"1.1.0\"");
        }

        internal static string PackDir(GbtPackCache c, string id = PackId) { return Path.Combine(c.CacheRoot, id); }
        internal static string PointerPath(GbtPackCache c, string id = PackId) { return Path.Combine(PackDir(c, id), "current.json"); }

        internal static string[] Snapshots(GbtPackCache c, string id = PackId)
        {
            string dir = Path.Combine(PackDir(c, id), "snapshots");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0];
        }

        internal static string[] StagingRuns(GbtPackCache c, string id = PackId)
        {
            string dir = Path.Combine(PackDir(c, id), "staging");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0];
        }

        internal static void AppendByte(string path)
        {
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write)) fs.WriteByte((byte)' ');
        }

        internal static GbtPackSyncResult SyncOk(GbtPackCache c, GbtPackFixture fx, GbtPackSyncStatus expected = GbtPackSyncStatus.Updated)
        {
            GbtPackSyncResult r = c.Sync(fx.Root, null, CancellationToken.None);
            if (r.Status != expected) Assert.Fail("Expected " + expected + " but got " + r.Status + ": " + r.Error);
            Assert.True(r.Succeeded);
            Assert.Null(r.Error);
            return r;
        }

        private static GbtStandardPack LoadCurrentOk(GbtPackCache c, out string snapshotId)
        {
            GbtStandardPack pack; bool fellBack; string err;
            Assert.True(c.TryLoadCurrent(PackId, out pack, out snapshotId, out fellBack, out err), err);
            Assert.False(fellBack);
            return pack;
        }

        // ------------------------------------------------------------------ happy paths

        [Fact]
        public void FirstSync_CreatesSnapshot_AndNewInstanceLoadsOfflineAfterSourceDeleted()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult r = SyncOk(cache, fx);
                Assert.Equal(GbtPackSyncResult.SourceSynced, r.EffectiveSource);
                Assert.Equal(5, r.CopiedFiles);
                Assert.Equal(0, r.ReusedFiles);
                Assert.Null(r.PreviousVersion);
                Assert.Equal(new Version(1, 0, 0), r.NewVersion);
                Assert.StartsWith("v1.0.0-", r.SnapshotId);
                Assert.True(GbtPackCache.IsSafeSnapshotId(r.SnapshotId));
                Assert.Equal(PackId, r.Pack.Manifest.Id);
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
                Assert.Contains("\"currentSnapshotId\":\"" + r.SnapshotId + "\"", File.ReadAllText(PointerPath(cache)));

                fx.Dispose();
                Assert.False(Directory.Exists(fx.Root));

                var offline = new GbtPackCache(dir.Root);
                string sid;
                GbtStandardPack p = LoadCurrentOk(offline, out sid);
                Assert.Equal(r.SnapshotId, sid);
                Assert.Equal(7, p.GetCommonLayers()[0].Aci);
                GbtPackManifest listed = Assert.Single(offline.ListCached());
                Assert.Equal(PackId, listed.Id);
            }
        }

        [Fact]
        public void SecondSync_SameSource_IsUnchanged_AndDoesNotRewritePointer()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult first = SyncOk(cache, fx);
                byte[] before = File.ReadAllBytes(PointerPath(cache));
                DateTime stamp = File.GetLastWriteTimeUtc(PointerPath(cache));

                GbtPackSyncResult second = SyncOk(new GbtPackCache(dir.Root), fx, GbtPackSyncStatus.Unchanged);
                Assert.Equal(0, second.CopiedFiles);
                Assert.Equal(0, second.ReusedFiles);
                Assert.Equal(first.SnapshotId, second.SnapshotId);
                Assert.Equal(before, File.ReadAllBytes(PointerPath(cache)));
                Assert.Equal(stamp, File.GetLastWriteTimeUtc(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
            }
        }

        [Fact]
        public void VersionBump_CopiesOnlyChangedFile_ReusesTheRest()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                BumpTo110(fx);

                GbtPackSyncResult v2 = SyncOk(cache, fx);
                Assert.Equal(1, v2.CopiedFiles);
                Assert.Equal(4, v2.ReusedFiles);
                Assert.Equal(new Version(1, 0, 0), v2.PreviousVersion);
                Assert.Equal(new Version(1, 1, 0), v2.NewVersion);
                Assert.NotEqual(v1.SnapshotId, v2.SnapshotId);
                Assert.Equal(3, v2.Pack.GetCommonLayers()[0].Aci);
                Assert.Equal(2, Snapshots(cache).Length);

                string pointer = File.ReadAllText(PointerPath(cache));
                Assert.Contains("\"previousSnapshotId\":\"" + v1.SnapshotId + "\"", pointer);
                Assert.Contains("\"version\":\"1.1.0\"", pointer);

                string sid;
                GbtStandardPack p = LoadCurrentOk(new GbtPackCache(dir.Root), out sid);
                Assert.Equal(v2.SnapshotId, sid);
                Assert.Equal(new Version(1, 1, 0), p.Manifest.Version);
                Assert.Equal(3, p.GetCommonLayers()[0].Aci);
            }
        }

        [Fact]
        public void SelectionRoundTrip_EscapesUncPathAndQuotes()
        {
            using (var dir = new GbtTempCacheDir())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSelection sel; string err;
                Assert.True(cache.TryLoadSelection(out sel, out err)); // missing file -> builtin default
                Assert.True(sel.IsBuiltin);
                Assert.Null(err);

                string unc = @"\\server\share\标准包 ""v1""";
                Assert.True(cache.TrySaveSelection(new GbtPackSelection(PackId, unc, PackId), out err), err);
                Assert.False(File.Exists(Path.Combine(dir.Root, "selection.json.tmp")));
                Assert.True(cache.TryLoadSelection(out sel, out err), err);
                Assert.Equal(PackId, sel.ActivePackId);
                Assert.Equal(unc, sel.SourceRoot);
                Assert.Equal(PackId, sel.BoundPackId);

                Assert.True(cache.TrySaveSelection(GbtPackSelection.CreateBuiltin(), out err), err); // File.Replace path
                Assert.True(cache.TryLoadSelection(out sel, out err), err);
                Assert.True(sel.IsBuiltin);
            }
        }

        // ------------------------------------------------------------------ rejected sources

        [Fact]
        public void SameVersionDifferentContent_IsRejected_PreviousStatePreserved()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));
                fx.WriteJson("layers.json", LayersWithAci("3")); // still 1.0.0

                GbtPackSyncResult r = cache.Sync(fx.Root, null, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.False(r.Succeeded);
                Assert.Contains("递增", r.Error);
                Assert.Equal(GbtPackSyncResult.SourceCache, r.EffectiveSource);
                Assert.Equal(v1.SnapshotId, r.SnapshotId);
                Assert.Equal(7, r.Pack.GetCommonLayers()[0].Aci);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
            }
        }

        [Fact]
        public void Downgrade_IsRejected()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                BumpTo110(fx);
                SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));
                fx.SetManifestField("version", "\"1.0.0\"");

                GbtPackSyncResult r = cache.Sync(fx.Root, null, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.Contains("不降级", r.Error);
                Assert.Equal(new Version(1, 1, 0), r.Pack.Manifest.Version);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
            }
        }

        [Fact]
        public void TamperedSourceFile_IsRejected_CacheUnchanged()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));
                BumpTo110(fx);
                fx.Tamper("layers.json"); // changed file no longer matches its manifest hash

                GbtPackSyncResult r = cache.Sync(fx.Root, null, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.Contains("layers.json", r.Error);
                Assert.Equal(new Version(1, 0, 0), r.Pack.Manifest.Version);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
            }
        }

        [Fact]
        public void TamperedSource_WithEmptyCache_FallsBackToBuiltin_NothingPublished()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                fx.Tamper("styles.json");
                GbtPackSyncResult r = cache.Sync(fx.Root, null, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.True(r.Pack.IsBuiltin);
                Assert.Equal(GbtPackSyncResult.SourceBuiltin, r.EffectiveSource);
                Assert.False(File.Exists(PointerPath(cache)));
                Assert.Empty(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
            }
        }

        [Fact]
        public void BoundPackId_Mismatch_IsRejected()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                SyncOk(cache, fx);
                fx.SetManifestField("id", "\"other.pack\"");

                GbtPackSyncResult r = cache.Sync(fx.Root, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.InvalidSource, r.Status);
                Assert.Contains("other.pack", r.Error);
                Assert.Equal(PackId, r.Pack.Manifest.Id);
                Assert.False(Directory.Exists(PackDir(cache, "other.pack")));
            }
        }

        [Fact]
        public void UnreachableSource_KeepsCache_OrFallsBackToBuiltin()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                string missing = Path.Combine(Path.GetTempPath(), "gbtpack-missing-" + Guid.NewGuid().ToString("N"));

                var empty = new GbtPackCache(dir.Root);
                GbtPackSyncResult none = empty.Sync(missing, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, none.Status);
                Assert.True(none.Pack.IsBuiltin);
                Assert.Equal(GbtPackSyncResult.SourceBuiltin, none.EffectiveSource);

                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));

                GbtPackSyncResult r = cache.Sync(missing, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, r.Status);
                Assert.Equal(GbtPackSyncResult.SourceCache, r.EffectiveSource);
                Assert.Equal(v1.SnapshotId, r.SnapshotId);

                // Network drop in the middle of reading a changed file.
                BumpTo110(fx);
                cache.SourceFileReaderOverride = (root, rel) =>
                {
                    if (rel == "layers.json") throw new IOException("网络路径不可用");
                    return File.ReadAllBytes(Path.Combine(root, rel));
                };
                GbtPackSyncResult drop = cache.Sync(fx.Root, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, drop.Status);
                Assert.Contains("网络路径不可用", drop.Error);
                Assert.Equal(new Version(1, 0, 0), drop.Pack.Manifest.Version);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));
            }
        }

        // ------------------------------------------------------------------ local corruption

        [Fact]
        public void CorruptCurrentSnapshot_FallsBackToPrevious_ThenBuiltin_WithoutOverwriting()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                BumpTo110(fx);
                GbtPackSyncResult v2 = SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));

                AppendByte(Path.Combine(PackDir(cache), "snapshots", v2.SnapshotId, "layers.json"));
                GbtStandardPack pack; string sid, err; bool fellBack;
                Assert.True(cache.TryLoadCurrent(PackId, out pack, out sid, out fellBack, out err));
                Assert.True(fellBack);
                Assert.Equal(v1.SnapshotId, sid);
                Assert.Equal(new Version(1, 0, 0), pack.Manifest.Version);
                Assert.Equal(7, pack.GetCommonLayers()[0].Aci);
                Assert.Contains(v2.SnapshotId, err);

                AppendByte(Path.Combine(PackDir(cache), "snapshots", v1.SnapshotId, "checks.json"));
                Assert.False(cache.TryLoadCurrent(PackId, out pack, out sid, out fellBack, out err));
                Assert.Null(pack);
                Assert.False(string.IsNullOrEmpty(err));
                Assert.Empty(cache.ListCached());
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Equal(2, Snapshots(cache).Length);
            }
        }

        [Fact]
        public void CorruptCurrentSnapshot_IsRepairedBySync_ReusingVerifiedPrevious()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                BumpTo110(fx);
                GbtPackSyncResult v2 = SyncOk(cache, fx);
                AppendByte(Path.Combine(PackDir(cache), "snapshots", v2.SnapshotId, "layers.json"));

                GbtPackSyncResult repaired = SyncOk(cache, fx);
                Assert.NotEqual(v2.SnapshotId, repaired.SnapshotId);
                Assert.Equal(1, repaired.CopiedFiles);
                Assert.Equal(4, repaired.ReusedFiles);
                Assert.Contains("\"previousSnapshotId\":\"" + v1.SnapshotId + "\"", File.ReadAllText(PointerPath(cache)));

                string sid;
                GbtStandardPack p = LoadCurrentOk(cache, out sid);
                Assert.Equal(repaired.SnapshotId, sid);
                Assert.Equal(3, p.GetCommonLayers()[0].Aci);
            }
        }

        [Fact]
        public void UnsafeOrCorruptPointer_IsReported_NeverOverwritten()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                string evil = File.ReadAllText(PointerPath(cache)).Replace(v1.SnapshotId, @"..\\..\\evil");
                File.WriteAllText(PointerPath(cache), evil);
                byte[] bytes = File.ReadAllBytes(PointerPath(cache));

                GbtStandardPack pack; string sid, err; bool fellBack;
                Assert.False(cache.TryLoadCurrent(PackId, out pack, out sid, out fellBack, out err));
                Assert.Contains("current.json", err);

                BumpTo110(fx);
                GbtPackSyncResult r = cache.Sync(fx.Root, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, r.Status);
                Assert.True(r.Pack.IsBuiltin);
                Assert.Equal(bytes, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
            }
        }

        // ------------------------------------------------------------------ commit failures & concurrency

        [Fact]
        public void PointerCommitFailure_KeepsOldPointer_AndRemovesOwnSnapshot()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));
                BumpTo110(fx);

                cache.BeforeCommitPointerHook = id => { throw new IOException("模拟指针写入失败"); };
                GbtPackSyncResult r = cache.Sync(fx.Root, PackId, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Failed, r.Status);
                Assert.Contains("模拟指针写入失败", r.Error);
                Assert.Equal(v1.SnapshotId, r.SnapshotId);
                Assert.Equal(new Version(1, 0, 0), r.Pack.Manifest.Version);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));

                // Real replace failure: pointer locked by another handle.
                FileStream locker = null;
                cache.BeforeCommitPointerHook = id => { locker = new FileStream(PointerPath(cache), FileMode.Open, FileAccess.Read, FileShare.None); };
                try
                {
                    GbtPackSyncResult locked = cache.Sync(fx.Root, PackId, CancellationToken.None);
                    Assert.Equal(GbtPackSyncStatus.Failed, locked.Status);
                }
                finally { if (locker != null) locker.Dispose(); }
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.False(File.Exists(PointerPath(cache) + ".tmp"));
                Assert.Single(Snapshots(cache));

                cache.BeforeCommitPointerHook = null;
                Assert.Equal(new Version(1, 1, 0), SyncOk(cache, fx).NewVersion);
            }
        }

        [Fact]
        public void ConcurrentPublish_FromAnotherInstance_DuringCommit_KeepsOnePointer()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var a = new GbtPackCache(dir.Root);
                var b = new GbtPackCache(dir.Root);
                GbtPackSyncResult rb = null;
                // Runs inside A's (re-entrant, same-thread) publish mutex, after A staged its snapshot.
                a.BeforeCommitPointerHook = id => { a.BeforeCommitPointerHook = null; rb = b.Sync(fx.Root, null, CancellationToken.None); };

                GbtPackSyncResult ra = a.Sync(fx.Root, null, CancellationToken.None);
                Assert.NotNull(rb);
                Assert.Equal(GbtPackSyncStatus.Updated, rb.Status);
                Assert.Equal(GbtPackSyncStatus.Unchanged, ra.Status);
                Assert.Equal(rb.SnapshotId, ra.SnapshotId);
                Assert.Single(Snapshots(a)); // A's orphan candidate was removed

                string sid;
                LoadCurrentOk(new GbtPackCache(dir.Root), out sid);
                Assert.Equal(rb.SnapshotId, sid);
            }
        }

        [Fact]
        public async Task ParallelSyncs_FromTwoInstances_EndWithValidPointer()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var a = new GbtPackCache(dir.Root);
                var b = new GbtPackCache(dir.Root);
                GbtPackSyncResult[] rs = await Task.WhenAll(
                    Task.Run(() => a.Sync(fx.Root, null, CancellationToken.None)),
                    Task.Run(() => b.Sync(fx.Root, null, CancellationToken.None)));
                foreach (GbtPackSyncResult r in rs) Assert.True(r.Succeeded, r.Status + ": " + r.Error);
                Assert.Equal(rs[0].SnapshotId, rs[1].SnapshotId);
                Assert.Single(Snapshots(a));
                string sid;
                LoadCurrentOk(new GbtPackCache(dir.Root), out sid);
                Assert.Equal(rs[0].SnapshotId, sid);
            }
        }

        // ------------------------------------------------------------------ timeout fencing

        [Fact]
        public async Task Timeout_LateWorkerPublishesNothing_AndSourceStaysSingleFlight()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            using (var reading = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                var cache = new GbtPackCache(dir.Root);
                var timeoutFires = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                cache.TimeoutDelayOverride = (t, c) => timeoutFires.Task;
                cache.SourceFileReaderOverride = (root, rel) =>
                {
                    if (rel == "layers.json") { reading.Set(); timeoutFires.TrySetResult(true); release.Wait(); }
                    return File.ReadAllBytes(Path.Combine(root, rel));
                };

                GbtPackSyncResult r = await cache.SyncAsync(fx.Root, null, TimeSpan.FromSeconds(5), CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.TimedOut, r.Status);
                Assert.True(r.Pack.IsBuiltin);
                Task<GbtPackSyncResult> late = cache.LastWorkerTask;
                Assert.True(reading.IsSet);
                Assert.False(late.IsCompleted);

                GbtPackSyncResult busy = cache.Sync(fx.Root, null, CancellationToken.None);
                Assert.Equal(GbtPackSyncStatus.Busy, busy.Status);

                release.Set();
                GbtPackSyncResult lateResult = await late;
                Assert.Equal(GbtPackSyncStatus.TimedOut, lateResult.Status);
                Assert.False(File.Exists(PointerPath(cache)));
                Assert.Empty(Snapshots(cache));
                Assert.Empty(StagingRuns(cache));

                cache.SourceFileReaderOverride = null;
                SyncOk(cache, fx); // the source is free again
            }
        }

        [Fact]
        public async Task SealedGate_AtCommit_BlocksPointerPublish()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = SyncOk(cache, fx);
                byte[] pointer = File.ReadAllBytes(PointerPath(cache));
                BumpTo110(fx);

                var gate = new GbtPackCommitGate();
                cache.BeforeCommitPointerHook = id => Assert.True(gate.TrySealTimeout()); // timeout wins the race at the fence
                GbtPackSyncResult r = await cache.SyncAsync(fx.Root, PackId, Timeout.InfiniteTimeSpan, CancellationToken.None, gate);
                Assert.Equal(GbtPackSyncStatus.TimedOut, r.Status);
                Assert.Equal(v1.SnapshotId, r.SnapshotId);
                Assert.Equal(pointer, File.ReadAllBytes(PointerPath(cache)));
                Assert.Single(Snapshots(cache));
                Assert.False(gate.TryEnterCommit());
            }
        }

        [Fact]
        public void CommitGate_SealAndCommit_AreMutuallyExclusive()
        {
            var sealedFirst = new GbtPackCommitGate();
            Assert.True(sealedFirst.TrySealTimeout());
            Assert.True(sealedFirst.IsSealed);
            Assert.False(sealedFirst.TryEnterCommit());

            var committedFirst = new GbtPackCommitGate();
            Assert.True(committedFirst.TryEnterCommit());
            Assert.False(committedFirst.TrySealTimeout());
            Assert.False(committedFirst.IsSealed);
        }
    }
}
