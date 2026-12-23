using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S2b: final snapshot root binding, local resource catalog and fail-closed resource/thumbnail reads (B01-B13).</summary>
    public sealed class GbtPackResourceTests
    {
        private const string PackId = GbtPackCacheTests.PackId;
        private static readonly TimeSpan Generous = TimeSpan.FromMinutes(1);

        /// <summary>Valid 1x1 transparent PNG (67 bytes).</summary>
        internal static readonly byte[] ValidPngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

        private static string J(string s) { return GbtPackFixture.J(s); }

        private static GbtPackFixture CreatePackWithResources()
        {
            var fx = new GbtPackFixture();
            fx.AddResource("frames/机械A3.dwg", Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A3"));
            fx.AddResource("frames/通用A2.DWG", Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A2"));
            fx.AddResource("symbols/院标焊缝.dwg", Encoding.ASCII.GetBytes("FAKE-DWG-SYM-WELD"));
            fx.AddResource("symbols/粗糙度.DWG", Encoding.ASCII.GetBytes("FAKE-DWG-SYM-ROUGH"));
            fx.AddResource("thumbnails/机械A3.png", ValidPngBytes);
            fx.AddResource("thumbnails/院标焊缝.PNG", ValidPngBytes);
            fx.WriteJson("titleblocks.json", J("{" +
                "'mappingVersion':2," +
                "'items':[" +
                    "{'id':'mech-a3','discipline':'机械','framePath':'frames/机械A3.dwg','thumbnailPath':'thumbnails/机械A3.png','priority':100," +
                    "'match':{'exactNames':['YB_MECH_A3']},'mapping':{'DrawingNo':['DWG_NO','图号']}}," +
                    "{'id':'arch-a3','discipline':'建筑','framePath':'frames/机械A3.dwg','thumbnailPath':'thumbnails/机械A3.png','priority':90," +
                    "'match':{'exactNames':['YB_ARCH_A3']},'mapping':{'DrawingNo':['ARCH_NO']}}" +
                "]," +
                "'symbols':[{'id':'yb-weld','name':'院标焊接符号','symbolPath':'symbols/院标焊缝.dwg','thumbnailPath':'thumbnails/院标焊缝.PNG'}]" +
            "}"));
            return fx;
        }

        // B01: builtin-gb has SnapshotRoot == null and empty Frames/Symbols/Thumbnails.
        [Fact]
        public void B01_BuiltinPack_HasNullSnapshotAndEmptyResources()
        {
            GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
            Assert.True(builtin.IsBuiltin);
            Assert.Null(builtin.SnapshotRoot);
            Assert.Empty(builtin.Frames);
            Assert.Empty(builtin.Symbols);
            Assert.Empty(builtin.Thumbnails);
            Assert.Throws<InvalidOperationException>(() => builtin.WithSnapshotRoot(Path.GetTempPath()));

            var fake = new GbtPackResourceRef(GbtResourceKind.Frame, "f1", "f1", null, "frames/a.dwg", null, null);
            string full, err;
            Assert.False(GbtPackResources.TryResolveResource(builtin, fake, GbtResourceKind.Frame, out full, out err));
            Assert.Null(full);
            Assert.Contains("内置", err);
        }

        // B02: Standalone symbols/粗糙度.DWG declared only in manifest.files is enumerated cleanly.
        [Fact]
        public void B02_ManifestOnlySymbol_IsEnumerated()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.AddResource("symbols/粗糙度.DWG", Encoding.ASCII.GetBytes("SYM-DATA"));
                GbtStandardPack loaded; string err;
                Assert.True(GbtPackLoader.TryLoad(fx.Root, null, out loaded, out err), err);
                GbtPackResourceRef sym = Assert.Single(loaded.Symbols);
                Assert.Equal(GbtResourceKind.Symbol, sym.Kind);
                Assert.Equal("symbols/粗糙度.DWG", sym.Id);
                Assert.Equal("粗糙度", sym.Name);
                Assert.Equal("symbols/粗糙度.DWG", sym.RelativePath);
                Assert.Null(sym.ThumbnailPath);
                Assert.Null(sym.Rule);
            }
        }

        // B03: Metadata-backed frames, symbols, thumbnails correlate cleanly (Chinese paths, uppercase ext, multi-discipline shared framePath).
        [Fact]
        public void B03_MetadataAndStandaloneResources_CorrelateWithMultiDiscipline()
        {
            using (var fx = CreatePackWithResources())
            {
                GbtStandardPack loaded; string err;
                Assert.True(GbtPackLoader.TryLoad(fx.Root, null, out loaded, out err), err);

                // Two discipline-specific entries share frames/机械A3.dwg + one manifest-only frames/通用A2.DWG.
                Assert.Equal(3, loaded.Frames.Count);
                Assert.Equal("mech-a3", loaded.Frames[0].Id);
                Assert.Equal("机械", loaded.Frames[0].Discipline);
                Assert.Equal("thumbnails/机械A3.png", loaded.Frames[0].ThumbnailPath);
                Assert.NotNull(loaded.Frames[0].Rule);

                Assert.Equal("arch-a3", loaded.Frames[1].Id);
                Assert.Equal("建筑", loaded.Frames[1].Discipline);
                Assert.Equal("frames/机械A3.dwg", loaded.Frames[1].RelativePath);
                Assert.NotNull(loaded.Frames[1].Rule);

                Assert.Equal("frames/通用A2.DWG", loaded.Frames[2].Id);
                Assert.Equal("通用A2", loaded.Frames[2].Name);
                Assert.Null(loaded.Frames[2].Discipline);
                Assert.Null(loaded.Frames[2].Rule);

                Assert.Equal(2, loaded.Symbols.Count);
                Assert.Equal("yb-weld", loaded.Symbols[0].Id);
                Assert.Equal("院标焊接符号", loaded.Symbols[0].Name);
                Assert.Equal("thumbnails/院标焊缝.PNG", loaded.Symbols[0].ThumbnailPath);
                Assert.Equal("symbols/粗糙度.DWG", loaded.Symbols[1].Id);
                Assert.Equal("粗糙度", loaded.Symbols[1].Name);

                Assert.Equal(2, loaded.Thumbnails.Count);
                Assert.Contains(loaded.Thumbnails, t => t.RelativePath == "thumbnails/机械A3.png");
                Assert.Contains(loaded.Thumbnails, t => t.RelativePath == "thumbnails/院标焊缝.PNG");
            }
        }

        // B04: Direct TryLoad(source) has SnapshotRoot == null and refuses resource reads; synced cached pack resolves cleanly.
        [Fact]
        public void B04_DirectLoadRefusesResourceRead_SyncedCacheResolves()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                GbtStandardPack direct; string err;
                Assert.True(GbtPackLoader.TryLoad(fx.Root, null, out direct, out err), err);
                Assert.Null(direct.SnapshotRoot);

                string full;
                Assert.False(GbtPackResources.TryResolveResource(direct, direct.Frames[0], GbtResourceKind.Frame, out full, out err));
                Assert.Null(full);
                Assert.Contains("缓存快照", err);

                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult synced = GbtPackCacheTests.SyncOk(cache, fx);
                Assert.False(string.IsNullOrEmpty(synced.Pack.SnapshotRoot));
                Assert.True(GbtPackResources.TryResolveResource(synced.Pack, synced.Pack.Frames[0], GbtResourceKind.Frame, out full, out err), err);
                Assert.StartsWith(synced.Pack.SnapshotRoot, full, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A3"), File.ReadAllBytes(full));

                byte[] png;
                Assert.True(GbtPackResources.TryReadThumbnail(synced.Pack, synced.Pack.Frames[0], out png, out err), err);
                Assert.Equal(ValidPngBytes, png);
            }
        }

        // B05: Updated sync returns pack bound to surviving snapshots/<id> (never deleted staging).
        [Fact]
        public void B05_UpdatedSync_BindsSurvivingSnapshotDirectory()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult r = GbtPackCacheTests.SyncOk(cache, fx);
                string expectedDir = Path.Combine(GbtPackCacheTests.PackDir(cache), "snapshots", r.SnapshotId);
                Assert.Equal(Path.GetFullPath(expectedDir), Path.GetFullPath(r.Pack.SnapshotRoot));
                Assert.True(Directory.Exists(r.Pack.SnapshotRoot));
                Assert.DoesNotContain("staging", r.Pack.SnapshotRoot, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(GbtPackCacheTests.StagingRuns(cache));
            }
        }

        // B06: Unchanged AND deterministic concurrent-publish (BeforeCommitPointerHook) bind surviving winner snapshot dir.
        [Fact]
        public void B06_UnchangedAndConcurrentPublish_BindSurvivingWinnerSnapshot()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                var cache1 = new GbtPackCache(dir.Root);
                GbtPackSyncResult first = GbtPackCacheTests.SyncOk(cache1, fx);

                // Fast-path Unchanged:
                GbtPackSyncResult unchanged = GbtPackCacheTests.SyncOk(new GbtPackCache(dir.Root), fx, GbtPackSyncStatus.Unchanged);
                Assert.Equal(Path.GetFullPath(first.Pack.SnapshotRoot), Path.GetFullPath(unchanged.Pack.SnapshotRoot));
                string full, err;
                Assert.True(GbtPackResources.TryResolveResource(unchanged.Pack, unchanged.Pack.Symbols[0], GbtResourceKind.Symbol, out full, out err), err);
                Assert.True(File.Exists(full));

                // Deterministic concurrent publish race on v1.1.0: winner publishes while racer is paused before commit pointer.
                GbtPackCacheTests.BumpTo110(fx);
                GbtPackSyncResult winnerResult = null;
                var racer = new GbtPackCache(dir.Root);
                racer.BeforeCommitPointerHook = delegate(string pid)
                {
                    // Another instance publishes the exact same v1.1.0 first.
                    winnerResult = GbtPackCacheTests.SyncOk(new GbtPackCache(dir.Root), fx, GbtPackSyncStatus.Updated);
                };

                GbtPackSyncResult raced = GbtPackCacheTests.SyncOk(racer, fx, GbtPackSyncStatus.Unchanged);
                Assert.NotNull(winnerResult);
                Assert.Equal(winnerResult.SnapshotId, raced.SnapshotId);
                Assert.Equal(Path.GetFullPath(winnerResult.Pack.SnapshotRoot), Path.GetFullPath(raced.Pack.SnapshotRoot));
                Assert.True(Directory.Exists(raced.Pack.SnapshotRoot));
                Assert.True(GbtPackResources.TryResolveResource(raced.Pack, raced.Pack.Frames[0], GbtResourceKind.Frame, out full, out err), err);
                Assert.StartsWith(winnerResult.Pack.SnapshotRoot, full, StringComparison.OrdinalIgnoreCase);
            }
        }

        // B07: Corrupted current snapshot falls back to previousSnapshotId, and resources read from previous snapshot dir.
        [Fact]
        public void B07_CorruptCurrentSnapshot_FallsBackToPreviousSnapshotRoot()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = GbtPackCacheTests.SyncOk(cache, fx);

                fx.AddResource("frames/机械A3.dwg", Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A3-V110"));
                fx.SetManifestField("version", "\"1.1.0\"");
                GbtPackSyncResult v2 = GbtPackCacheTests.SyncOk(cache, fx);

                // Corrupt v2 snapshot so TryLoadCurrent falls back to v1.
                GbtPackCacheTests.AppendByte(Path.Combine(v2.Pack.SnapshotRoot, "layers.json"));
                GbtStandardPack loaded; string sid, err; bool fellBack;
                Assert.True(cache.TryLoadCurrent(PackId, out loaded, out sid, out fellBack, out err));
                Assert.True(fellBack);
                Assert.Equal(v1.SnapshotId, sid);
                Assert.Equal(Path.GetFullPath(v1.Pack.SnapshotRoot), Path.GetFullPath(loaded.SnapshotRoot));

                string full;
                Assert.True(GbtPackResources.TryResolveResource(loaded, loaded.Frames[0], GbtResourceKind.Frame, out full, out err), err);
                Assert.StartsWith(v1.Pack.SnapshotRoot, full, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A3"), File.ReadAllBytes(full));

                byte[] png;
                Assert.True(GbtPackResources.TryReadThumbnail(loaded, loaded.Frames[0], out png, out err), err);
                Assert.Equal(ValidPngBytes, png);
            }
        }

        // B08: After deleting source dir, fresh GbtPackRuntime recovers cached pack and resolves resources from local cache.
        [Fact]
        public void B08_AfterSourceDeleted_FreshRuntimeResolvesResourcesFromCache()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                GbtPackSyncResult synced = rt.BindAndSyncSource(fx.Root, Generous, CancellationToken.None);
                Assert.True(synced.Succeeded, synced.Error);

                fx.Dispose();
                Assert.False(Directory.Exists(fx.Root));

                var offline = new GbtPackRuntime(new GbtPackCache(dir.Root));
                offline.EnsureInitialized();
                Assert.Equal(PackId, offline.Current.Manifest.Id);
                Assert.False(string.IsNullOrEmpty(offline.Current.SnapshotRoot));

                string full, err;
                Assert.True(GbtPackResources.TryResolveResource(offline.Current, offline.Current.Frames[0], GbtResourceKind.Frame, out full, out err), err);
                Assert.Equal(Encoding.ASCII.GetBytes("FAKE-DWG-FRAME-A3"), File.ReadAllBytes(full));
                Assert.Contains("资源：图框 3 个、符号 2 个、映射规则 2 条", GbtPackCommands.FormatStatus(offline));
            }
        }

        // B09: TryApplyPendingResult updates SnapshotRoot atomically alongside Current.
        [Fact]
        public async Task B09_TryApplyPendingResult_UpdatesSnapshotRootAtomically()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                var rt = new GbtPackRuntime(new GbtPackCache(dir.Root));
                GbtPackSyncResult v1 = rt.BindAndSyncSource(fx.Root, Generous, CancellationToken.None);
                Assert.True(v1.Succeeded, v1.Error);
                string root1 = rt.Current.SnapshotRoot;

                fx.AddResource("frames/机械A3.dwg", Encoding.ASCII.GetBytes("FAKE-DWG-V110"));
                fx.SetManifestField("version", "\"1.1.0\"");

                Task bg;
                Assert.True(rt.StartBackgroundSyncIfConfigured(Generous, out bg));
                await bg;

                // Before command-boundary apply, Current is still v1 + root1.
                Assert.Equal(new Version(1, 0, 0), rt.Current.Manifest.Version);
                Assert.Equal(root1, rt.Current.SnapshotRoot);

                GbtPackSyncResult applied;
                Assert.True(rt.TryApplyPendingResult(out applied));
                Assert.Equal(new Version(1, 1, 0), rt.Current.Manifest.Version);
                Assert.NotEqual(root1, rt.Current.SnapshotRoot);
                Assert.Equal(applied.Pack.SnapshotRoot, rt.Current.SnapshotRoot);

                string full, err;
                Assert.True(GbtPackResources.TryResolveResource(rt.Current, rt.Current.Frames[0], GbtResourceKind.Frame, out full, out err), err);
                Assert.Equal(Encoding.ASCII.GetBytes("FAKE-DWG-V110"), File.ReadAllBytes(full));
            }
        }

        // B10: Missing file, undeclared file, wrong kind/directory, tampered SHA-256, and invalid non-PNG bytes all fail closed.
        [Fact]
        public void B10_InvalidResources_RejectedFailClosed()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                fx.AddResource("thumbnails/bad.png", Encoding.ASCII.GetBytes("NOT-A-REAL-PNG-FILE"));
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult synced = GbtPackCacheTests.SyncOk(cache, fx);
                GbtStandardPack pack = synced.Pack;

                string full, err;
                byte[] bytes;

                // Wrong kind
                Assert.False(GbtPackResources.TryResolveResource(pack, pack.Frames[0], GbtResourceKind.Symbol, out full, out err));
                Assert.Null(full);

                // Undeclared resource
                var undeclared = new GbtPackResourceRef(GbtResourceKind.Frame, "ghost", "ghost", null, "frames/ghost.dwg", null, null);
                Assert.False(GbtPackResources.TryResolveResource(pack, undeclared, GbtResourceKind.Frame, out full, out err));
                Assert.Contains("manifest.json", err);

                // Wrong directory for kind
                var badDir = new GbtPackResourceRef(GbtResourceKind.Frame, "sym-as-frame", "sym", null, "symbols/院标焊缝.dwg", null, null);
                Assert.False(GbtPackResources.TryResolveResource(pack, badDir, GbtResourceKind.Frame, out full, out err));
                Assert.Contains("目录", err);

                // Non-PNG bytes (even with valid SHA-256)
                Assert.False(GbtPackResources.TryReadThumbnailByPath(pack, "thumbnails/bad.png", out bytes, out err));
                Assert.Null(bytes);
                Assert.Contains("PNG", err);

                // Tampered SHA-256 on frame
                string frameFull = Path.Combine(pack.SnapshotRoot, "frames", "机械A3.dwg");
                GbtPackCacheTests.AppendByte(frameFull);
                Assert.False(GbtPackResources.TryResolveResource(pack, pack.Frames[0], GbtResourceKind.Frame, out full, out err));
                Assert.Contains("SHA-256", err);

                // Missing file on symbol
                string symFull = Path.Combine(pack.SnapshotRoot, "symbols", "院标焊缝.dwg");
                File.Delete(symFull);
                Assert.False(GbtPackResources.TryResolveResource(pack, pack.Symbols[0], GbtResourceKind.Symbol, out full, out err));
                Assert.Contains("缺少资源", err);
            }
        }

        // B11: After TryReadThumbnail (success AND invalid-PNG failure), file can be immediately opened with FileShare.None.
        [Fact]
        public void B11_TryReadThumbnail_ReleasesFileLockOnSuccessAndFailure()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                fx.AddResource("thumbnails/corrupt.png", Encoding.ASCII.GetBytes("NOT-A-PNG-PAYLOAD"));
                var cache = new GbtPackCache(dir.Root);
                GbtStandardPack pack = GbtPackCacheTests.SyncOk(cache, fx).Pack;

                byte[] png; string err;
                Assert.True(GbtPackResources.TryReadThumbnailByPath(pack, "thumbnails/机械A3.png", out png, out err), err);
                string okPath = Path.Combine(pack.SnapshotRoot, "thumbnails", "机械A3.png");
                using (var exclusive = new FileStream(okPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.Equal(ValidPngBytes.Length, exclusive.Length);
                }

                Assert.False(GbtPackResources.TryReadThumbnailByPath(pack, "thumbnails/corrupt.png", out png, out err));
                string badPath = Path.Combine(pack.SnapshotRoot, "thumbnails", "corrupt.png");
                using (var exclusive = new FileStream(badPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.True(exclusive.Length > 0);
                }
            }
        }

        // B12: Nested UsePackScope preserves and restores each scope's SnapshotRoot.
        [Fact]
        public void B12_NestedUsePackScope_PreservesAndRestoresSnapshotRoot()
        {
            using (var dir1 = new GbtTempCacheDir())
            using (var dir2 = new GbtTempCacheDir())
            using (var fx = CreatePackWithResources())
            {
                GbtStandardPack p1 = GbtPackCacheTests.SyncOk(new GbtPackCache(dir1.Root), fx).Pack;
                GbtStandardPack p2 = GbtPackCacheTests.SyncOk(new GbtPackCache(dir2.Root), fx).Pack;
                Assert.NotEqual(p1.SnapshotRoot, p2.SnapshotRoot);

                string original = GbtPackRuntime.EffectivePack.SnapshotRoot;
                using (GbtPackRuntime.UsePackScope(p1))
                {
                    Assert.Equal(p1.SnapshotRoot, GbtPackRuntime.EffectivePack.SnapshotRoot);
                    using (GbtPackRuntime.UsePackScope(p2))
                    {
                        Assert.Equal(p2.SnapshotRoot, GbtPackRuntime.EffectivePack.SnapshotRoot);
                    }
                    Assert.Equal(p1.SnapshotRoot, GbtPackRuntime.EffectivePack.SnapshotRoot);
                }
                Assert.Equal(original, GbtPackRuntime.EffectivePack.SnapshotRoot);
            }
        }

        // B13: Existing PACK-04 1-copied / 4-reused incremental sync semantics remain intact.
        [Fact]
        public void B13_IncrementalSync_KeepsOneCopiedFourReusedSemantics()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var cache = new GbtPackCache(dir.Root);
                GbtPackSyncResult v1 = GbtPackCacheTests.SyncOk(cache, fx);
                GbtPackCacheTests.BumpTo110(fx);
                GbtPackSyncResult v2 = GbtPackCacheTests.SyncOk(cache, fx);

                Assert.Equal(1, v2.CopiedFiles);
                Assert.Equal(4, v2.ReusedFiles);
                Assert.NotEqual(v1.SnapshotId, v2.SnapshotId);
                Assert.False(string.IsNullOrEmpty(v2.Pack.SnapshotRoot));
                Assert.True(Directory.Exists(v2.Pack.SnapshotRoot));
            }
        }
    }
}
