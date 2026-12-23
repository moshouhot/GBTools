using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using GbtTemplates;
using GbtTemplates.Tests;
using Xunit;

namespace GBToolsInstaller.Tests
{
    /// <summary>Temp roots only: nothing here may touch the real %LocalAppData%\GBTools.</summary>
    internal sealed class PackRig : IDisposable
    {
        public static readonly Version Plugin = new Version(1, 5, 0);

        public PackRig()
        {
            Root = Path.Combine(Path.GetTempPath(), "GBToolsInstallerTests", "pack-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Service = NewService();
        }

        public string Root { get; }
        public GbtPackFixture Pack { get; } = new GbtPackFixture();
        public PackBindingService Service { get; }
        public string CacheRoot => Path.Combine(Root, "packs");
        public string SourceRoot => Path.Combine(Root, "pack-sources");
        public string SelectionPath => Path.Combine(CacheRoot, "selection.json");
        public string PointerPath(string packId = "acme.std-pack") => Path.Combine(CacheRoot, packId, "current.json");

        public PackBindingService NewService(TimeSpan? timeout = null, Func<string, string, byte[]> reader = null) =>
            new PackBindingService(CacheRoot, SourceRoot, timeout, reader);

        public string Archive()
        {
            string path = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".gbtpack");
            string error;
            Assert.True(GbtPackArchive.TryCreateArchive(Pack.Root, path, Plugin, out error), error);
            return path;
        }

        public PendingPackChange Prepare(string input, PackBindingRecord receipt = null)
        {
            PendingPackChange change;
            string error;
            Assert.True(Service.PrepareBindChange(input, Plugin, receipt, out change, out error), error);
            return change;
        }

        public PackBindingRecord Bind(string input, PackBindingRecord receipt = null)
        {
            PendingPackChange change = Prepare(input, receipt);
            string error;
            Assert.True(Service.ApplyBind(change, Plugin, null, out error), error);
            return change.ToRecord("tx", new[] { "instance-1" });
        }

        public void Restore(PackBindingRecord receipt)
        {
            PendingPackChange change;
            bool drifted;
            string error;
            Assert.True(Service.PrepareRestoreChange(receipt, out change, out error), error);
            Assert.True(Service.ApplyRestore(change, null, out drifted, out error), error);
            Assert.False(drifted);
            Service.CompleteRestore(change);
        }

        public GbtStandardPack Load()
        {
            var runtime = new GbtPackRuntime(new GbtPackCache(CacheRoot, Plugin));
            runtime.EnsureInitialized();
            return runtime.Current;
        }

        public void Dispose()
        {
            Pack.Dispose();
            try { Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public class PackBindingTests
    {
        private static void Upgrade(PackRig rig) => rig.Pack.SetManifestField("version", "\"2.0.0\"");

        [Fact]
        public void PlanBind_DirectoryAndArchive_WritesNothing()
        {
            using (var rig = new PackRig())
            {
                foreach (string input in new[] { rig.Pack.Root, rig.Archive() })
                {
                    PackPlanSummary plan = rig.Service.PlanBind(input, PackRig.Plugin, null);
                    Assert.True(plan.Allowed, plan.Reason);
                    Assert.Equal("acme.std-pack", plan.PackId);
                    rig.Prepare(input);
                }
                Assert.False(Directory.Exists(rig.CacheRoot));
                Assert.False(Directory.Exists(rig.SourceRoot));
            }
        }

        [Fact]
        public void Bind_Directory_LoadsInFreshRuntime()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord receipt = rig.Bind(rig.Pack.Root);
                GbtStandardPack loaded = rig.Load();
                Assert.Equal("acme.std-pack", loaded.Manifest.Id);
                Assert.False(string.IsNullOrEmpty(loaded.SnapshotRoot));
                Assert.Equal("directory", receipt.SourceKind);
            }
        }

        [Fact]
        public void Bind_Archive_IsReusedAndSurvivesDeletingTheArchive()
        {
            using (var rig = new PackRig())
            {
                string archive = rig.Archive();
                PackBindingRecord first = rig.Bind(archive);
                PackBindingRecord second = rig.Bind(archive, first);
                Assert.Equal(first.MaterializedSourceDir, second.MaterializedSourceDir);

                File.Delete(archive);
                rig.Pack.Dispose();
                Assert.Equal("acme.std-pack", rig.Load().Manifest.Id);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Restore_PutsSelectionAndPointerBack(bool preexisting)
        {
            using (var rig = new PackRig())
            {
                byte[] original = Encoding.UTF8.GetBytes("{\"schemaVersion\":1, \"activePackId\":\"builtin-gb\",\"sourceRoot\":\"\",\"boundPackId\":\"\"}\n");
                if (preexisting)
                {
                    Directory.CreateDirectory(rig.CacheRoot);
                    File.WriteAllBytes(rig.SelectionPath, original);
                }
                PackBindingRecord receipt = rig.Bind(rig.Archive());

                rig.Restore(receipt);

                if (preexisting) Assert.Equal(original, File.ReadAllBytes(rig.SelectionPath));
                else Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath()));
                Assert.False(Directory.Exists(receipt.MaterializedSourceDir));
            }
        }

        [Fact]
        public void Restore_AfterSwitchingPacks_PutsBothPointersBack()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord first = rig.Bind(rig.Pack.Root);
                rig.Pack.SetManifestField("id", "\"acme.other-pack\"");
                PackBindingRecord second = rig.Bind(rig.Pack.Root, first);

                rig.Restore(second);

                Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath()));
                Assert.False(File.Exists(rig.PointerPath("acme.other-pack")));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CorruptCacheFile_FailsClosedAndStaysUntouched(bool selection)
        {
            using (var rig = new PackRig())
            {
                string path = selection ? rig.SelectionPath : rig.PointerPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                byte[] corrupt = Encoding.ASCII.GetBytes("{not json");
                File.WriteAllBytes(path, corrupt);

                Assert.False(rig.Service.PlanBind(rig.Pack.Root, PackRig.Plugin, null).Allowed);
                PendingPackChange change;
                string error;
                Assert.False(rig.Service.PrepareBindChange(rig.Pack.Root, PackRig.Plugin, null, out change, out error));
                Assert.Equal(corrupt, File.ReadAllBytes(path));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void InvalidOrTooNewPack_IsRejectedWithoutWrites(bool tooNew)
        {
            using (var rig = new PackRig())
            {
                if (tooNew) rig.Pack.SetManifestField("minPluginVersion", "\"9.0.0\"");
                else rig.Pack.Tamper("layers.json");

                Assert.False(rig.Service.PlanBind(rig.Pack.Root, PackRig.Plugin, null).Allowed);
                Assert.False(Directory.Exists(rig.CacheRoot));
                Assert.False(Directory.Exists(rig.SourceRoot));
            }
        }

        [Fact]
        public void RollbackUpgrade_KeepsOldVersionLoadable()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord receipt = rig.Bind(rig.Pack.Root);
                Upgrade(rig);
                PendingPackChange change = rig.Prepare(rig.Pack.Root, receipt);
                bool drifted;
                string error;
                Assert.True(rig.Service.ApplyBind(change, PackRig.Plugin, null, out error), error);
                Assert.Equal(new Version(2, 0, 0), rig.Load().Manifest.Version);

                Assert.True(rig.Service.RollbackBind(change, out drifted, out error), error);

                Assert.Equal(new Version(1, 0, 0), rig.Load().Manifest.Version);
            }
        }

        [Fact]
        public void CrashAfterPublishingPointer_RollsBackFromPersistedIntent()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord receipt = rig.Bind(rig.Pack.Root);
                byte[] pointer = File.ReadAllBytes(rig.PointerPath());
                Upgrade(rig);
                PendingPackChange change = rig.Prepare(rig.Pack.Root, receipt);
                var json = new JavaScriptSerializer();
                string persisted = null;
                string error;
                Assert.Throws<IOException>(() => rig.Service.ApplyBind(change, PackRig.Plugin, c =>
                {
                    if (c.PointerApplied) throw new IOException("crash");
                    persisted = json.Serialize(c);
                }, out error));

                PendingPackChange recovered = json.Deserialize<PendingPackChange>(persisted);
                bool drifted;
                Assert.True(rig.Service.RollbackBind(recovered, out drifted, out error), error);

                Assert.Equal(pointer, File.ReadAllBytes(rig.PointerPath()));
            }
        }

        [Fact]
        public void ManualSelectionChange_IsNeverOverwritten()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord receipt = rig.Bind(rig.Pack.Root);
                string error;
                Assert.True(new GbtPackCache(rig.CacheRoot, PackRig.Plugin).TrySaveSelection(GbtPackSelection.CreateBuiltin(), out error), error);
                byte[] manual = File.ReadAllBytes(rig.SelectionPath);

                Assert.False(rig.Service.PlanBind(rig.Pack.Root, PackRig.Plugin, receipt).Allowed);
                Assert.False(rig.Service.PlanRestore(receipt).Allowed);
                PendingPackChange change;
                bool drifted;
                Assert.True(rig.Service.PrepareRestoreChange(receipt, out change, out error), error);
                Assert.False(rig.Service.ApplyRestore(change, null, out drifted, out error));

                Assert.True(drifted);
                Assert.Equal(manual, File.ReadAllBytes(rig.SelectionPath));
            }
        }

        [Fact]
        public void FailingSourceRead_IsNotSatisfiedByTheCache()
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord receipt = rig.Bind(rig.Pack.Root);
                Upgrade(rig);
                PendingPackChange change = rig.Prepare(rig.Pack.Root, receipt);
                PackBindingService failing = rig.NewService(reader: (root, file) => throw new IOException("unreachable"));
                bool drifted;
                string error;

                Assert.False(failing.ApplyBind(change, PackRig.Plugin, null, out error));
                Assert.Contains("Failed", error);
                Assert.True(failing.RollbackBind(change, out drifted, out error), error);
                Assert.Equal(new Version(1, 0, 0), rig.Load().Manifest.Version);
            }
        }

        [Fact]
        public void TimedOutSourceRead_FailsClosed()
        {
            using (var rig = new PackRig())
            using (var release = new ManualResetEventSlim())
            {
                PendingPackChange change = rig.Prepare(rig.Pack.Root);
                PackBindingService slow = rig.NewService(TimeSpan.FromSeconds(1), (root, file) =>
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                    throw new IOException("released");
                });
                string error;
                try
                {
                    Assert.False(slow.ApplyBind(change, PackRig.Plugin, null, out error));
                    Assert.Contains("TimedOut", error);
                    Assert.False(File.Exists(rig.PointerPath()));
                    Assert.False(File.Exists(rig.SelectionPath));
                }
                finally { release.Set(); }
            }
        }

        [Fact]
        public void DemoState_KeepsPackRootsInsideDemoDir()
        {
            // Full path up front: InstallerState expands an 8.3 %TEMP%, which would break the prefix asserts.
            string demo = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "GBToolsInstallerTests", "demo-" + Guid.NewGuid().ToString("N")));
            var state = new InstallerState(demo);
            Assert.StartsWith(demo + "\\", state.PackCacheRoot);
            Assert.StartsWith(demo + "\\", state.PackSourceRoot);
        }
    }

    /// <summary>InstallerService transactions with a pack: demo dir + file registry only.</summary>
    public class PackInstallTransactionTests
    {
        private const string Id48 = "R24.3/ACAD-9001:804";
        private const string IdNet8 = "R25.0/ACAD-9201:804";
        private static readonly string[] Both = { Id48, IdNet8 };

        private sealed class Rig : IDisposable
        {
            public Rig()
            {
                foreach (string id in Both) Sb.AddCad(id);
                Service = Sb.Service();
            }

            public Sandbox Sb { get; } = new Sandbox();
            public GbtPackFixture Pack { get; } = new GbtPackFixture();
            public InstallerService Service { get; }
            public string SelectionPath => Path.Combine(Service.State.PackCacheRoot, "selection.json");
            public string PointerPath => Path.Combine(Service.State.PackCacheRoot, "acme.std-pack", "current.json");

            public string Archive(string fileName = "std.gbtpack")
            {
                string path = Path.Combine(Sb.Root, fileName);
                string error;
                Assert.True(GbtPackArchive.TryCreateArchive(Pack.Root, path, PackRig.Plugin, out error), error);
                return path;
            }

            public RegistryTree Registry(string id) => Sb.Store.Snapshot(Sandbox.AppPath(id));

            public Version LoadedVersion()
            {
                var runtime = new GbtPackRuntime(new GbtPackCache(Service.State.PackCacheRoot, PackRig.Plugin));
                runtime.EnsureInitialized();
                Assert.Null(runtime.LastError);
                Assert.Equal("acme.std-pack", runtime.Current.Manifest.Id);
                return runtime.Current.Manifest.Version;
            }

            public byte[] SaveBuiltinSelection()
            {
                string error;
                Assert.True(new GbtPackCache(Service.State.PackCacheRoot, PackRig.Plugin)
                    .TrySaveSelection(GbtPackSelection.CreateBuiltin(), out error), error);
                return File.ReadAllBytes(SelectionPath);
            }

            public void Install(string packPath)
            {
                OperationResult r = Service.ApplyInstall(Both, false, packPath);
                Assert.True(r.Ok, r.Error);
            }

            /// <summary>Installs and returns pending.json exactly as it stood right before the commit.</summary>
            public byte[] InstallKeepingPending()
            {
                byte[] pending = null;
                Service.BeforeSaveStateHook = () => pending = File.ReadAllBytes(Service.State.PendingPath);
                Install(Pack.Root);
                Service.BeforeSaveStateHook = null;
                Assert.NotNull(pending);
                return pending;
            }

            public void Dispose()
            {
                Pack.Dispose();
                Sb.Dispose();
            }
        }

        [Fact]
        public void Bind01_WithoutPack_KeepsLegacyBehavior()
        {
            using (var rig = new Rig())
            {
                Assert.Null(rig.Service.PlanInstall(Both, false).Pack);
                for (int i = 0; i < 2; i++) // install, then repeat as upgrade
                {
                    OperationResult r = rig.Service.ApplyInstall(Both, false, "  ");
                    Assert.True(r.Ok, r.Error);
                    Assert.Null(r.Pack);
                }
                Assert.Null(rig.Service.GetPackBinding());
                Assert.Null(rig.Service.PlanUninstall(Both).Pack);
                Assert.True(rig.Service.ApplyUninstall(Both).Ok);
                Assert.True(rig.Service.ApplyRecover().Ok);
                Assert.False(Directory.Exists(rig.Service.State.PackCacheRoot));
                Assert.False(Directory.Exists(rig.Service.State.PackSourceRoot));

                File.WriteAllText(rig.Service.State.StatePath, "{\"LastTransactionId\":\"legacy\",\"Records\":{}}");
                Assert.Null(rig.Service.GetPackBinding());
                File.WriteAllText(rig.Service.State.PendingPath,
                    "{\"TransactionId\":\"t\",\"Command\":\"install\",\"Targets\":[{\"RegistryPath\":\"HKCU\\\\x\"}]}");
                Assert.Null(rig.Service.State.LoadPending().PackChange);
            }
        }

        [Fact]
        public void Bind05_MixedInstances_ShareOneBinding()
        {
            using (var rig = new Rig())
            {
                OperationResult r = rig.Service.ApplyInstall(Both, false, rig.Pack.Root);

                Assert.True(r.Ok, r.Error);
                Assert.True(r.Pack.Allowed);
                PackBindingRecord binding = rig.Service.GetPackBinding();
                Assert.Equal("acme.std-pack", binding.PackId);
                Assert.Equal(Both, binding.ManagedInstanceIds, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(new Version(1, 0, 0), rig.LoadedVersion());

                rig.Install(rig.Pack.Root); // repeat install neither duplicates IDs nor replaces the originals
                PackBindingRecord again = rig.Service.GetPackBinding();
                Assert.Equal(Both, again.ManagedInstanceIds, StringComparer.OrdinalIgnoreCase);
                Assert.False(again.OriginalSelectionExisted);
                Assert.False(again.OriginalPointerExisted);
            }
        }

        [Fact]
        public void Bind05_PackNeedingNewerPlugin_WritesNothing()
        {
            using (var rig = new Rig())
            {
                rig.Pack.SetManifestField("minPluginVersion", "\"99.0.0\"");

                OperationPlan plan = rig.Service.PlanInstall(Both, false, rig.Pack.Root);
                OperationResult r = rig.Service.ApplyInstall(Both, false, rig.Pack.Root);

                Assert.False(plan.Ok);
                Assert.False(plan.Pack.Allowed);
                Assert.Equal(plan.Pack.Reason, plan.Error);
                Assert.False(r.Ok);
                foreach (string id in Both) Assert.Null(rig.Registry(id));
                Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
                Assert.False(rig.Service.State.PendingExists);
            }
        }

        [Fact]
        public void Bind10_FailureBeforeCommit_RollsBackPackAndRegistry()
        {
            using (var rig = new Rig())
            {
                bool applied = false;
                rig.Service.BeforeSaveStateHook = () =>
                {
                    applied = File.Exists(rig.SelectionPath) && File.Exists(rig.PointerPath);
                    throw new IOException("boom");
                };

                OperationResult r = rig.Service.ApplyInstall(Both, false, rig.Archive());

                Assert.True(applied, r.Error);
                Assert.False(r.Ok);
                Assert.True(r.RolledBack, r.Error);
                Assert.False(r.RecoveryRequired);
                Assert.False(rig.Service.State.PendingExists);
                Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
                Assert.Empty(Directory.GetFiles(rig.Service.State.PackSourceRoot, "*", SearchOption.AllDirectories));
                foreach (string id in Both) Assert.Null(rig.Registry(id));
                Assert.Null(rig.Service.GetPackBinding());
                Assert.Empty(rig.Service.State.LoadState().Records);
            }
        }

        [Fact]
        public void Bind11_FailedUpgrade_KeepsOldPackAndRegistry()
        {
            using (var rig = new Rig())
            {
                rig.Install(rig.Pack.Root);
                RegistryTree registry = rig.Registry(Id48);
                byte[] selection = File.ReadAllBytes(rig.SelectionPath);
                byte[] pointer = File.ReadAllBytes(rig.PointerPath);
                rig.Pack.SetManifestField("version", "\"2.0.0\"");
                string base2 = Path.Combine(rig.Sb.Root, "base2");
                Sandbox.CopyPayload(base2);
                InstallerService upgrade = rig.Sb.Service(base2);
                upgrade.BeforeSaveStateHook = () => throw new IOException("boom");

                OperationResult r = upgrade.ApplyInstall(Both, false, rig.Pack.Root);

                Assert.False(r.Ok);
                Assert.True(r.RolledBack, r.Error);
                Assert.True(RegistryTree.Same(registry, rig.Registry(Id48)));
                Assert.Equal(selection, File.ReadAllBytes(rig.SelectionPath));
                Assert.Equal(pointer, File.ReadAllBytes(rig.PointerPath));
                Assert.Equal("1.0.0", upgrade.GetPackBinding().Version);
                Assert.Equal(new Version(1, 0, 0), rig.LoadedVersion());
            }
        }

        [Fact]
        public void Bind12_OnlyLastUninstallRestoresPack()
        {
            using (var rig = new Rig())
            {
                byte[] original = rig.SaveBuiltinSelection();
                rig.Install(rig.Pack.Root);

                OperationResult first = rig.Service.ApplyUninstall(new[] { Id48 });

                Assert.True(first.Ok, first.Error);
                Assert.Null(first.Pack);
                Assert.Equal(IdNet8, Assert.Single(rig.Service.GetPackBinding().ManagedInstanceIds), ignoreCase: true);
                Assert.Equal(new Version(1, 0, 0), rig.LoadedVersion());

                OperationResult last = rig.Service.ApplyUninstall(new[] { IdNet8 });

                Assert.True(last.Ok, last.Error);
                Assert.Equal("restore", last.Pack.Action);
                Assert.Null(rig.Service.GetPackBinding());
                Assert.Equal(original, File.ReadAllBytes(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
            }
        }

        [Fact]
        public void Bind13_ManualSelection_BlocksLastUninstall()
        {
            using (var rig = new Rig())
            {
                rig.Install(rig.Pack.Root);
                byte[] manual = rig.SaveBuiltinSelection();

                OperationPlan plan = rig.Service.PlanUninstall(Both);
                OperationResult r = rig.Service.ApplyUninstall(Both);

                Assert.False(plan.Ok);
                Assert.Contains("selection.json", plan.Error);
                Assert.False(r.Ok);
                Assert.Equal(manual, File.ReadAllBytes(rig.SelectionPath));
                foreach (string id in Both) Assert.NotNull(rig.Registry(id));
                Assert.Equal(2, rig.Service.State.LoadState().Records.Count);
                Assert.False(rig.Service.State.PendingExists);
            }
        }

        [Fact]
        public void Bind14_CrashBeforeCommit_RecoversPackAndRegistry_Idempotently()
        {
            using (var rig = new Rig())
            {
                byte[] pending = rig.InstallKeepingPending();
                File.Delete(rig.Service.State.StatePath); // nothing was committed before this first install
                File.WriteAllBytes(rig.Service.State.PendingPath, pending);

                OperationPlan plan = rig.Service.PlanRecover();
                Assert.True(plan.Ok, plan.Error);
                Assert.Equal("rollback", plan.Pack.Action);
                OperationResult r = rig.Service.ApplyRecover();

                Assert.True(r.Ok, r.Error);
                Assert.True(r.RolledBack);
                Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
                foreach (string id in Both) Assert.Null(rig.Registry(id));
                Assert.False(rig.Service.State.PendingExists);
                Assert.True(rig.Service.ApplyRecover().Ok);

                File.WriteAllBytes(rig.Service.State.PendingPath, pending); // crash during recovery itself
                OperationResult again = rig.Service.ApplyRecover();
                Assert.True(again.Ok, again.Error);
                Assert.False(rig.Service.State.PendingExists);
            }
        }

        [Fact]
        public void Bind15_CommittedPending_IsOnlyDeleted()
        {
            using (var rig = new Rig())
            {
                byte[] pending = rig.InstallKeepingPending();
                File.WriteAllBytes(rig.Service.State.PendingPath, pending);
                byte[] selection = File.ReadAllBytes(rig.SelectionPath);

                Assert.Equal("keep", rig.Service.PlanRecover().Pack.Action);
                OperationResult r = rig.Service.ApplyRecover();

                Assert.True(r.Ok, r.Error);
                Assert.False(r.RolledBack);
                Assert.False(rig.Service.State.PendingExists);
                Assert.Equal(selection, File.ReadAllBytes(rig.SelectionPath));
                Assert.Equal(new Version(1, 0, 0), rig.LoadedVersion());
                foreach (string id in Both) Assert.NotNull(rig.Registry(id));
                Assert.NotNull(rig.Service.GetPackBinding());
            }
        }

        [Fact]
        public void Bind17_DemoLifecycle_StaysInsideDemoDir()
        {
            using (var rig = new Rig())
            {
                string demo = Path.GetFullPath(rig.Sb.DemoDir) + "\\";
                string input = rig.Archive();
                string[] outside = FilesOutsideDemo(rig);
                string[] fixture = Directory.GetFiles(rig.Pack.Root, "*", SearchOption.AllDirectories);

                rig.Install(input);
                InstallerState state = rig.Service.State;
                foreach (string path in new[] { state.StatePath, state.PendingPath, state.PackCacheRoot, state.PackSourceRoot,
                    rig.Service.GetPackBinding().MaterializedSourceDir })
                    Assert.StartsWith(demo, path, StringComparison.OrdinalIgnoreCase);
                Assert.True(rig.Service.ApplyUninstall(Both).Ok);
                Assert.True(rig.Service.ApplyRecover().Ok);

                Assert.Empty(Directory.GetFiles(state.PackSourceRoot, "*", SearchOption.AllDirectories));
                Assert.Equal(outside, FilesOutsideDemo(rig));
                Assert.Equal(fixture, Directory.GetFiles(rig.Pack.Root, "*", SearchOption.AllDirectories));
            }
        }

        // ------------------------------------------------------------------ V15-S3-R1-01: unreadable is not drift

        private static async Task SyncUserPack(Rig rig, GbtPackFixture pack)
        {
            var cache = new GbtPackCache(rig.Service.State.PackCacheRoot, PackRig.Plugin);
            GbtPackSyncResult sync = await cache.SyncAsync(pack.Root, "acme.std-pack", TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.True(sync.Succeeded, sync.Error);
        }

        /// <summary>User A-v1, then one instance installed with A-v2 and rebound to B, so A is an earlier pointer.</summary>
        private static async Task SwitchAwayFromUserPack(Rig rig, GbtPackFixture userA, GbtPackFixture b)
        {
            await SyncUserPack(rig, userA);
            string error;
            Assert.True(new GbtPackCache(rig.Service.State.PackCacheRoot, PackRig.Plugin).TrySaveSelection(
                new GbtPackSelection("acme.std-pack", userA.Root, "acme.std-pack"), out error), error);
            rig.Pack.SetManifestField("version", "\"2.0.0\"");
            b.SetManifestField("id", "\"acme.other-pack\"");
            foreach (string source in new[] { rig.Pack.Root, b.Root })
            {
                OperationResult r = rig.Service.ApplyInstall(new[] { Id48 }, false, source);
                Assert.True(r.Ok, r.Error);
            }
            Assert.Equal("acme.std-pack", Assert.Single(rig.Service.GetPackBinding().EarlierPointers).PackId);
        }

        private static string OtherPointer(Rig rig) =>
            Path.Combine(rig.Service.State.PackCacheRoot, "acme.other-pack", "current.json");

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task R101_UnreadableEarlierPointer_BlocksUninstallUntilReadable(bool locked)
        {
            using (var rig = new Rig())
            using (var userA = new GbtPackFixture())
            using (var b = new GbtPackFixture())
            {
                await SyncUserPack(rig, userA);
                byte[] originalPointer = File.ReadAllBytes(rig.PointerPath);
                await SwitchAwayFromUserPack(rig, userA, b);
                byte[] originalSelection = Convert.FromBase64String(rig.Service.GetPackBinding().OriginalSelectionBytesBase64);
                byte[] state = File.ReadAllBytes(rig.Service.State.StatePath);
                byte[] selection = File.ReadAllBytes(rig.SelectionPath);
                byte[] pointerA = File.ReadAllBytes(rig.PointerPath);
                byte[] pointerB = File.ReadAllBytes(OtherPointer(rig));
                RegistryTree registry = rig.Registry(Id48);
                byte[] corrupt = Encoding.ASCII.GetBytes("{not json");
                if (!locked) File.WriteAllBytes(rig.PointerPath, corrupt);

                OperationPlan plan;
                OperationResult blocked;
                using (locked ? new FileStream(rig.PointerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
                {
                    plan = rig.Service.PlanUninstall(new[] { Id48 });
                    blocked = rig.Service.ApplyUninstall(new[] { Id48 });
                }

                Assert.False(plan.Ok);
                Assert.Contains("acme.std-pack", plan.Error);
                Assert.False(blocked.Ok);
                Assert.Contains("acme.std-pack", blocked.Error);
                Assert.True(RegistryTree.Same(registry, rig.Registry(Id48)));
                Assert.Equal(state, File.ReadAllBytes(rig.Service.State.StatePath));
                Assert.Equal(selection, File.ReadAllBytes(rig.SelectionPath));
                Assert.Equal(pointerB, File.ReadAllBytes(OtherPointer(rig)));
                Assert.Equal(locked ? pointerA : corrupt, File.ReadAllBytes(rig.PointerPath));
                Assert.False(rig.Service.State.PendingExists);
                if (!locked) File.WriteAllBytes(rig.PointerPath, pointerA);

                OperationResult r = rig.Service.ApplyUninstall(new[] { Id48 });

                Assert.True(r.Ok, r.Error);
                Assert.Null(rig.Service.GetPackBinding());
                Assert.Equal(originalSelection, File.ReadAllBytes(rig.SelectionPath));
                Assert.Equal(originalPointer, File.ReadAllBytes(rig.PointerPath));
                Assert.False(File.Exists(OtherPointer(rig)));
                Assert.Equal(new Version(1, 0, 0), rig.LoadedVersion());
            }
        }

        [Fact]
        public async Task R101_EarlierPointerMovedByUser_IsKept()
        {
            using (var rig = new Rig())
            using (var userA = new GbtPackFixture())
            using (var b = new GbtPackFixture())
            {
                await SwitchAwayFromUserPack(rig, userA, b);
                userA.SetManifestField("version", "\"3.0.0\"");
                await SyncUserPack(rig, userA);
                byte[] moved = File.ReadAllBytes(rig.PointerPath);

                OperationResult r = rig.Service.ApplyUninstall(new[] { Id48 });

                Assert.True(r.Ok, r.Error);
                Assert.Null(rig.Service.GetPackBinding());
                Assert.Equal(moved, File.ReadAllBytes(rig.PointerPath));
                Assert.False(File.Exists(OtherPointer(rig)));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void R101_PointerCorruptedAfterPlanning_FailsApplyRestore(bool earlier)
        {
            using (var rig = new PackRig())
            {
                PackBindingRecord first = rig.Bind(rig.Pack.Root);
                rig.Pack.SetManifestField("id", "\"acme.other-pack\"");
                PackBindingRecord second = rig.Bind(rig.Pack.Root, first);
                PendingPackChange change;
                string error;
                Assert.True(rig.Service.PrepareRestoreChange(second, out change, out error), error);
                byte[] selection = File.ReadAllBytes(rig.SelectionPath);
                string id = earlier ? "acme.std-pack" : "acme.other-pack";
                File.WriteAllText(rig.PointerPath(id), "{not json");

                bool drifted;
                Assert.False(rig.Service.ApplyRestore(change, null, out drifted, out error));

                Assert.Contains(id, error);
                Assert.True(rig.Service.RollbackBind(change, out drifted, out error), error);
                Assert.Equal(selection, File.ReadAllBytes(rig.SelectionPath));
                Assert.Equal("{not json", File.ReadAllText(rig.PointerPath(id)));
            }
        }

        // ------------------------------------------------------------------ V15-S3-R1-02: only delete what we wrote

        private static void AddFrame(Rig rig) => rig.Pack.AddResource("frames/A1.dwg", Encoding.ASCII.GetBytes("frame"));

        /// <summary>A trailing '/' adds a folder; otherwise appends, which adds or modifies the file.</summary>
        private static void UserChange(string directory, string relative)
        {
            string path = Path.Combine(directory, relative.TrimEnd('/').Replace('/', '\\'));
            if (relative.EndsWith("/", StringComparison.Ordinal)) Directory.CreateDirectory(path);
            else File.AppendAllText(path, "user");
        }

        private static string[] Tree(string directory) =>
            Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => p.Substring(directory.Length) + (File.Exists(p) ? ":" + Convert.ToBase64String(File.ReadAllBytes(p)) : ""))
                .ToArray();

        private static void AssertReported(Rig rig, OperationResult r, string directory)
        {
            Assert.Contains(Path.GetFileName(directory), r.Pack.Reason);
            Assert.Contains(Path.GetFileName(directory), File.ReadAllText(rig.Service.State.LogPath));
        }

        [Fact]
        public void R102_UnmodifiedMaterializedDir_IsRecordedAndDeleted()
        {
            using (var rig = new Rig())
            {
                AddFrame(rig);
                rig.Install(rig.Archive());
                PackBindingRecord binding = rig.Service.GetPackBinding();
                MaterializedDirRecord record = Assert.Single(binding.MaterializedRecords);
                Assert.Equal(binding.MaterializedSourceDir, record.DirectoryPath);
                Assert.Equal(Directory.GetFiles(record.DirectoryPath, "*", SearchOption.AllDirectories).Length, record.Files.Count);
                MaterializedFileEntry frame = Assert.Single(record.Files, f => f.RelativePath == "frames/A1.dwg");
                Assert.Equal(rig.Pack.Hash("frames/A1.dwg"), frame.Sha256);

                OperationResult r = rig.Service.ApplyUninstall(Both);

                Assert.True(r.Ok, r.Error);
                Assert.Null(r.Pack.Reason);
                Assert.False(Directory.Exists(record.DirectoryPath));
            }
        }

        [Theory]
        [InlineData("notes.txt")]
        [InlineData("frames/user-note.dwg")]
        [InlineData("my-folder/")]
        [InlineData("frames/A1.dwg")]
        [InlineData("layers.json")]
        public void R102_UserChange_PreservesWholeDirOnUninstall(string relative)
        {
            using (var rig = new Rig())
            {
                AddFrame(rig);
                byte[] original = rig.SaveBuiltinSelection();
                rig.Install(rig.Archive());
                string directory = rig.Service.GetPackBinding().MaterializedSourceDir;
                UserChange(directory, relative);
                string[] before = Tree(directory);

                OperationResult r = rig.Service.ApplyUninstall(Both);

                Assert.True(r.Ok, r.Error);
                Assert.Equal(before, Tree(directory));
                Assert.Equal(original, File.ReadAllBytes(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
                Assert.Null(rig.Service.GetPackBinding());
                AssertReported(rig, r, directory);
            }
        }

        [Theory]
        [InlineData("notes.txt")]
        [InlineData("frames/A1.dwg")]
        public void R102_EarlierDirWithUserChange_IsPreservedAndCurrentDeleted(string relative)
        {
            using (var rig = new Rig())
            {
                AddFrame(rig);
                rig.Install(rig.Archive("a.gbtpack"));
                string a = rig.Service.GetPackBinding().MaterializedSourceDir;
                rig.Pack.SetManifestField("version", "\"2.0.0\"");
                rig.Install(rig.Archive("b.gbtpack"));
                string b = rig.Service.GetPackBinding().MaterializedSourceDir;
                Assert.NotEqual(a, b);
                UserChange(a, relative);
                string[] before = Tree(a);

                OperationResult r = rig.Service.ApplyUninstall(Both);

                Assert.True(r.Ok, r.Error);
                Assert.False(Directory.Exists(b));
                Assert.Equal(before, Tree(a));
                AssertReported(rig, r, a);
            }
        }

        [Theory]
        [InlineData("notes.txt")]
        [InlineData("frames/A1.dwg")]
        public void R102_Rollback_PreservesDirWithUserChange(string relative)
        {
            using (var rig = new Rig())
            {
                AddFrame(rig);
                string directory = null;
                string[] before = null;
                rig.Service.BeforeSaveStateHook = () =>
                {
                    directory = Assert.Single(Directory.GetDirectories(Path.Combine(rig.Service.State.PackSourceRoot, "acme.std-pack")));
                    UserChange(directory, relative);
                    before = Tree(directory);
                    throw new IOException("boom");
                };

                OperationResult r = rig.Service.ApplyInstall(Both, false, rig.Archive());

                Assert.True(r.RolledBack, r.Error);
                Assert.False(r.RecoveryRequired);
                Assert.Equal(before, Tree(directory));
                Assert.False(File.Exists(rig.SelectionPath));
                Assert.False(File.Exists(rig.PointerPath));
                AssertReported(rig, r, directory);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void R102_Recover_DeletesOnlyUntouchedDir(bool userAdded)
        {
            using (var rig = new Rig())
            {
                byte[] pending = null;
                rig.Service.BeforeSaveStateHook = () => pending = File.ReadAllBytes(rig.Service.State.PendingPath);
                rig.Install(rig.Archive());
                string directory = rig.Service.GetPackBinding().MaterializedSourceDir;
                File.Delete(rig.Service.State.StatePath); // crash before the first commit
                File.WriteAllBytes(rig.Service.State.PendingPath, pending);
                if (userAdded) UserChange(directory, "notes.txt");

                OperationResult r = rig.Service.ApplyRecover();

                Assert.True(r.Ok, r.Error);
                Assert.Equal(userAdded, Directory.Exists(directory));
                if (!userAdded) return;
                Assert.Equal("user", File.ReadAllText(Path.Combine(directory, "notes.txt")));
                AssertReported(rig, r, directory);
            }
        }

        [Fact]
        public void R102_ReceiptWithoutInventory_PreservesDir()
        {
            using (var rig = new Rig())
            {
                rig.Install(rig.Archive());
                InstallerStateData state = rig.Service.State.LoadState();
                state.PackBinding.MaterializedRecords = null; // receipt written before the inventory existed
                rig.Service.State.SaveState(state);
                string directory = state.PackBinding.MaterializedSourceDir;
                string[] before = Tree(directory);

                OperationResult r = rig.Service.ApplyUninstall(Both);

                Assert.True(r.Ok, r.Error);
                Assert.Equal(before, Tree(directory));
                AssertReported(rig, r, directory);
            }
        }

        private static string[] FilesOutsideDemo(Rig rig) =>
            Directory.GetFiles(rig.Sb.Root, "*", SearchOption.AllDirectories)
                .Where(f => !f.StartsWith(rig.Sb.DemoDir + "\\", StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}
