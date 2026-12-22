using System;
using System.IO;
using System.Linq;
using Xunit;

namespace GBToolsInstaller.Tests
{
    /// <summary>Temp sandbox: base\ (copied plugin DLLs) + demo\ (FileRegistryStore + state). Zero live registry access.</summary>
    internal sealed class Sandbox : IDisposable
    {
        public const string FakeCad = @"C:\FakeCAD\";

        public Sandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "GBToolsInstallerTests", Guid.NewGuid().ToString("N"));
            BaseDir = Path.Combine(Root, "base");
            DemoDir = Path.Combine(Root, "demo");
            CopyPayload(BaseDir);
            Directory.CreateDirectory(DemoDir);
            Store = new FileRegistryStore(DemoDir);
        }

        public string Root { get; }
        public string BaseDir { get; }
        public string DemoDir { get; }
        public FileRegistryStore Store { get; }

        public InstallerService Service(string baseDir = null) =>
            new InstallerService(baseDir ?? BaseDir, DemoDir, Store, p => p.StartsWith(FakeCad, StringComparison.OrdinalIgnoreCase));

        public static void CopyPayload(string baseDir)
        {
            foreach (string t in new[] { "net48", "net8.0-windows" })
            {
                Directory.CreateDirectory(Path.Combine(baseDir, t));
                File.Copy(Path.Combine(TestPaths.PluginBinDir, t, "GbtTemplates.AutoCAD.dll"), Path.Combine(baseDir, t, "GbtTemplates.AutoCAD.dll"));
            }
        }

        public static string ProductPath(string hive, string id) => hive + @"\Software\Autodesk\AutoCAD\" + id.Replace('/', '\\');

        public static string AppPath(string id) => ProductPath("HKCU", id) + @"\Applications\GBTools";

        public string AddCad(string id, bool hkcu = true)
        {
            Store.Seed(ProductPath("HKLM", id), ("ProductName", RegValue.Sz("AutoCAD test")), ("AcadLocation", RegValue.Sz(FakeCad + id.Split('/')[0] + "\\")));
            if (hkcu) Store.Seed(ProductPath("HKCU", id));
            return id;
        }

        public string Dll(string target, string baseDir = null) => Path.GetFullPath(Path.Combine(baseDir ?? BaseDir, target, "GbtTemplates.AutoCAD.dll"));

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (Exception) { }
        }
    }

    public class TransactionTests
    {
        private const string Id1 = "R24.3/ACAD-9001:804";
        private const string Id2 = "R24.3/ACAD-9101:804";
        private const string IdNet8 = "R25.0/ACAD-9201:804";

        private static CadInstance Find(InstallerService svc, string id) =>
            svc.DiscoverInstances().Single(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

        private static RegistryTree OriginalA()
        {
            var a = new RegistryTree();
            a.Values["LOADER"] = RegValue.ExpandSz(@"%CAD%\old.dll");
            a.Values[""] = RegValue.Sz("default value");
            a.Values["QW"] = RegValue.QWord(0x0102030405060708L);
            a.Values["BIN"] = RegValue.Binary(new byte[] { 0, 1, 2, 255 });
            a.Values["MS"] = RegValue.MultiSz("one", "", "three");
            a.Values["LOADCTRLS"] = RegValue.DWord(14);
            var child = new RegistryTree();
            child.Values["X"] = RegValue.Sz("child");
            a.Children["Sub"] = child;
            return a;
        }

        [Fact]
        public void T01_Clean_Install_Writes_Exact_Kinds_And_Receipt_With_Null_Original()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.Equal("not_installed", Find(svc, Id1).Status);

                OperationResult r = svc.ApplyInstall(new[] { Id1 }, false);
                Assert.True(r.Ok, r.Error);

                RegistryTree live = sb.Store.Snapshot(Sandbox.AppPath(Id1));
                Assert.Equal(4, live.Values.Count);
                Assert.Empty(live.Children);
                Assert.Equal(1, live.Values["LOADER"].Kind);
                Assert.Equal(sb.Dll("net48"), live.Values["LOADER"].Text);
                Assert.Equal(1, live.Values["DESCRIPTION"].Kind);
                Assert.Equal("GBTools 国标标注模板", live.Values["DESCRIPTION"].Text);
                Assert.Equal(4, live.Values["LOADCTRLS"].Kind);
                Assert.Equal(2, live.Values["LOADCTRLS"].Number);
                Assert.Equal(4, live.Values["MANAGED"].Kind);
                Assert.Equal(1, live.Values["MANAGED"].Number);

                InstallerStateData state = svc.State.LoadState();
                InstallRecord rec = state.Records[Id1];
                Assert.Null(rec.Original);
                Assert.True(RegistryTree.Same(live, rec.Expected));
                Assert.False(string.IsNullOrEmpty(rec.InstalledVersion));
                Assert.Equal(r.TransactionId, state.LastTransactionId);
                Assert.False(svc.State.PendingExists);
                Assert.Equal("registered", Find(svc, Id1).Status);
            }
        }

        [Fact]
        public void T02_Lifecycle_Replace_Update_Uninstall_Restores_Exact_Original()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                string app = Sandbox.AppPath(Id1);
                RegistryTree a = OriginalA();
                sb.Store.SeedTree(app, a);
                InstallerService svc = sb.Service();
                Assert.Equal("conflict", Find(svc, Id1).Status);

                Assert.True(svc.ApplyInstall(new[] { Id1 }, true).Ok);
                Assert.True(RegistryTree.Same(InstallerService.BuildRegistration(sb.Dll("net48")), sb.Store.Snapshot(app)));
                Assert.True(RegistryTree.Same(a, svc.State.LoadState().Records[Id1].Original));

                string base2 = Path.Combine(sb.Root, "base2");
                Sandbox.CopyPayload(base2);
                InstallerService svc2 = sb.Service(base2);
                Assert.Equal("update_available", Find(svc2, Id1).Status);
                OperationResult up = svc2.ApplyInstall(new[] { Id1 }, false);
                Assert.True(up.Ok, up.Error);
                Assert.Equal("update", up.Targets.Single().Action);
                Assert.Equal(sb.Dll("net48", base2), sb.Store.Snapshot(app).Values["LOADER"].Text);
                Assert.True(RegistryTree.Same(a, svc2.State.LoadState().Records[Id1].Original)); // first-install original kept

                OperationResult un = svc2.ApplyUninstall(new[] { Id1 });
                Assert.True(un.Ok, un.Error);
                Assert.True(RegistryTree.Same(a, sb.Store.Snapshot(app)));
                Assert.True(RegistryTree.Same(a, new FileRegistryStore(sb.DemoDir).Snapshot(app))); // survives JSON round-trip
                Assert.False(svc2.State.LoadState().Records.ContainsKey(Id1));
            }
        }

        [Fact]
        public void T03_Conflict_Without_Replace_Writes_Nothing_With_Replace_Backs_Up()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                string app = Sandbox.AppPath(Id1);
                sb.Store.Seed(app, ("LOADER", RegValue.Sz(@"C:\Other\other.dll")), ("MANAGED", RegValue.DWord(1)));
                byte[] regBefore = File.ReadAllBytes(sb.Store.FilePath);
                InstallerService svc = sb.Service();

                Assert.False(svc.PlanInstall(new[] { Id1 }, false).Ok);
                OperationResult r = svc.ApplyInstall(new[] { Id1 }, false);
                Assert.False(r.Ok);
                Assert.Equal("refuse", r.Targets.Single().Action);
                Assert.Equal(0, sb.Store.WriteCount);
                Assert.Equal(regBefore, File.ReadAllBytes(sb.Store.FilePath));
                Assert.False(File.Exists(svc.State.StatePath));
                Assert.False(svc.State.PendingExists);

                Assert.True(svc.ApplyInstall(new[] { Id1 }, true).Ok);
                RegistryTree original = svc.State.LoadState().Records[Id1].Original;
                Assert.Equal(@"C:\Other\other.dll", original.Values["LOADER"].Text);
                Assert.Equal(2, original.Values.Count);
            }
        }

        [Fact]
        public void T04_Drift_Refuses_Update_And_Uninstall()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.True(svc.ApplyInstall(new[] { Id1 }, false).Ok);
                string app = Sandbox.AppPath(Id1);
                sb.Store.Step(new RegistryOp { Kind = "set", Path = app, Name = "LOADCTRLS", Value = RegValue.DWord(14) });
                RegistryTree drifted = sb.Store.Snapshot(app);
                int writes = sb.Store.WriteCount;

                Assert.Equal("drift", Find(svc, Id1).Status);
                Assert.False(svc.ApplyInstall(new[] { Id1 }, false).Ok);
                Assert.False(svc.PlanInstall(new[] { Id1 }, true).Ok);   // drift is never replaceable (R1-03)
                Assert.False(svc.ApplyInstall(new[] { Id1 }, true).Ok);
                OperationResult un = svc.ApplyUninstall(new[] { Id1 });
                Assert.False(un.Ok);
                Assert.Equal("drift", un.Targets.Single().Status);
                Assert.Equal(writes, sb.Store.WriteCount);
                Assert.True(RegistryTree.Same(drifted, sb.Store.Snapshot(app)));
                Assert.True(svc.State.LoadState().Records.ContainsKey(Id1));
                Assert.False(svc.State.PendingExists);
            }
        }

        [Fact]
        public void T05_Uninstall_Works_After_Dll_Deleted_And_Keeps_Siblings()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(IdNet8);
                string apps = Sandbox.ProductPath("HKCU", IdNet8) + @"\Applications";
                sb.Store.Seed(apps + @"\OtherPlugin", ("LOADER", RegValue.Sz(@"C:\Other\x.dll")));
                InstallerService svc = sb.Service();
                Assert.True(svc.ApplyInstall(new[] { IdNet8 }, false).Ok);
                Assert.Equal(sb.Dll("net8.0-windows"), sb.Store.Snapshot(Sandbox.AppPath(IdNet8)).Values["LOADER"].Text);

                File.Delete(sb.Dll("net8.0-windows"));
                OperationResult un = svc.ApplyUninstall(new[] { IdNet8 });
                Assert.True(un.Ok, un.Error);
                Assert.Null(sb.Store.Snapshot(Sandbox.AppPath(IdNet8)));
                Assert.NotNull(sb.Store.Snapshot(apps));
                Assert.Equal(@"C:\Other\x.dll", sb.Store.Snapshot(apps + @"\OtherPlugin").Values["LOADER"].Text);
                Assert.False(svc.State.LoadState().Records.ContainsKey(IdNet8));
                Assert.True(File.Exists(sb.Dll("net48"))); // installer never deletes DLLs
            }
        }

        [Fact]
        public void T06_Failure_On_Second_Target_Rolls_Back_First()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                sb.AddCad(Id2);
                sb.Store.FailPredicate = op => op.Kind == "set" && op.Path.IndexOf("ACAD-9101", StringComparison.OrdinalIgnoreCase) >= 0;
                InstallerService svc = sb.Service();

                OperationResult r = svc.ApplyInstall(new[] { Id1, Id2 }, false);
                Assert.False(r.Ok);
                Assert.True(r.RolledBack);
                Assert.False(r.RecoveryRequired);
                Assert.Null(sb.Store.Snapshot(Sandbox.AppPath(Id1)));
                Assert.Null(sb.Store.Snapshot(Sandbox.AppPath(Id2)));
                Assert.False(svc.State.PendingExists);
                Assert.Empty(svc.State.LoadState().Records);
            }
        }

        [Fact]
        public void T07a_Recover_Partial_Write_Restores_Before_And_Clears_Pending()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                string app = Sandbox.AppPath(Id1);
                svc.State.SavePending(Pending(Id1, app, null, InstallerService.BuildRegistration(sb.Dll("net48"))));
                sb.Store.Seed(app, ("LOADER", RegValue.Sz(sb.Dll("net48")))); // crash after the first value

                OperationPlan plan = svc.PlanRecover();
                Assert.True(plan.Ok, plan.Error);
                Assert.Equal("rollback", plan.Targets.Single().Action);
                OperationResult r = svc.ApplyRecover();
                Assert.True(r.Ok, r.Error);
                Assert.True(r.RolledBack);
                Assert.Null(sb.Store.Snapshot(app));
                Assert.False(svc.State.PendingExists);
            }
        }

        [Fact]
        public void T07b_Recover_After_Commit_Keeps_Registration_And_Clears_Pending()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.True(svc.ApplyInstall(new[] { Id1 }, false).Ok);
                InstallerStateData state = svc.State.LoadState();
                string app = Sandbox.AppPath(Id1);
                PendingTransaction tx = Pending(Id1, app, null, state.Records[Id1].Expected);
                tx.TransactionId = state.LastTransactionId; // crash between state.json write and pending delete
                svc.State.SavePending(tx);

                OperationResult r = svc.ApplyRecover();
                Assert.True(r.Ok, r.Error);
                Assert.False(r.RolledBack);
                Assert.Equal("keep", r.Targets.Single().Action);
                Assert.False(svc.State.PendingExists);
                Assert.True(RegistryTree.Same(state.Records[Id1].Expected, sb.Store.Snapshot(app)));
                Assert.True(svc.State.LoadState().Records.ContainsKey(Id1));
            }
        }

        [Fact]
        public void T07c_Recover_Refuses_External_Mutation_And_Keeps_Pending()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                string app = Sandbox.AppPath(Id1);
                svc.State.SavePending(Pending(Id1, app, null, InstallerService.BuildRegistration(sb.Dll("net48"))));
                sb.Store.Seed(app, ("LOADER", RegValue.Sz(sb.Dll("net48"))), ("FOREIGN", RegValue.Sz("x")));
                RegistryTree live = sb.Store.Snapshot(app);

                OperationResult r = svc.ApplyRecover();
                Assert.False(r.Ok);
                Assert.True(r.RecoveryRequired);
                Assert.Equal("refuse", r.Targets.Single().Action);
                Assert.True(svc.State.PendingExists);
                Assert.True(RegistryTree.Same(live, sb.Store.Snapshot(app)));
                Assert.Equal(0, sb.Store.WriteCount);
            }
        }

        [Fact]
        public void T08_Pending_Transaction_Blocks_Install_And_Uninstall()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.True(svc.ApplyInstall(new[] { Id1 }, false).Ok);
                svc.State.SavePending(Pending(Id1, Sandbox.AppPath(Id1), null, null));
                int writes = sb.Store.WriteCount;

                OperationResult i = svc.ApplyInstall(new[] { Id1 }, false);
                OperationResult u = svc.ApplyUninstall(new[] { Id1 });
                Assert.False(i.Ok);
                Assert.False(u.Ok);
                Assert.Equal(InstallerService.PendingBlockedMessage, i.Error);
                Assert.Equal(InstallerService.PendingBlockedMessage, u.Error);
                Assert.True(i.RecoveryRequired);
                Assert.Equal(InstallerService.PendingBlockedMessage, svc.PlanInstall(new[] { Id1 }, false).Error);
                Assert.Equal(writes, sb.Store.WriteCount);
            }
        }

        [Fact]
        public void T09_Corrupt_State_And_Pending_Fail_Closed_Without_Overwrite()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                File.WriteAllText(svc.State.StatePath, "{ this is not json");
                OperationResult r = svc.ApplyInstall(new[] { Id1 }, false);
                Assert.False(r.Ok);
                Assert.Contains("state.json", r.Error);
                Assert.Throws<InvalidDataException>(() => svc.State.LoadState());
                Assert.Equal("{ this is not json", File.ReadAllText(svc.State.StatePath));
                Assert.Null(sb.Store.Snapshot(Sandbox.AppPath(Id1)));
                File.Delete(svc.State.StatePath);

                File.WriteAllText(svc.State.PendingPath, "[1,2,3]");
                OperationResult rec = svc.ApplyRecover();
                Assert.False(rec.Ok);
                Assert.True(rec.RecoveryRequired);
                Assert.Throws<InvalidDataException>(() => svc.State.LoadPending());
                Assert.False(svc.PlanRecover().Ok);
                Assert.Equal(InstallerService.PendingBlockedMessage, svc.ApplyInstall(new[] { Id1 }, false).Error);
                Assert.Equal("[1,2,3]", File.ReadAllText(svc.State.PendingPath));
                Assert.Equal(0, sb.Store.WriteCount);
            }
        }

        [Fact]
        public void T10_Uninitialized_Instance_Rejected_Without_Creating_Product()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1, hkcu: false);
                InstallerService svc = sb.Service();
                Assert.Equal("uninitialized", Find(svc, Id1).Status);
                OperationResult r = svc.ApplyInstall(new[] { Id1 }, false);
                Assert.False(r.Ok);
                Assert.Null(sb.Store.Snapshot(Sandbox.ProductPath("HKCU", Id1)));
                Assert.Equal(0, sb.Store.WriteCount);
                Assert.Throws<InvalidOperationException>(() =>
                    sb.Store.Step(new RegistryOp { Kind = "create", Path = Sandbox.ProductPath("HKCU", Id1) + @"\Applications" }));
                Assert.Null(sb.Store.Snapshot(Sandbox.ProductPath("HKCU", Id1)));
            }
        }

        [Fact]
        public void T10b_Guard_Rejects_Hklm_And_Non_GBTools_Paths_Before_Any_Registry_Access()
        {
            string product = @"HKCU\Software\Autodesk\AutoCAD\R24.3\ACAD-1001:804";
            var native = new NativeRegistryStore();
            RegistryOp[] refused =
            {
                new RegistryOp { Kind = "set", Path = @"HKLM\Software\Autodesk\AutoCAD\R24.3\ACAD-1001:804\Applications\GBTools", Name = "LOADER", Value = RegValue.Sz("x") },
                new RegistryOp { Kind = "create", Path = product },
                new RegistryOp { Kind = "delete", Path = product },
                new RegistryOp { Kind = "delete", Path = product + @"\Applications" },
                new RegistryOp { Kind = "set", Path = product + @"\Applications", Name = "X", Value = RegValue.Sz("x") },
                new RegistryOp { Kind = "delete", Path = product + @"\Applications\OtherPlugin" },
                new RegistryOp { Kind = "create", Path = product + @"\Applications\OtherPlugin" },
                new RegistryOp { Kind = "delete", Path = product + @"\Applications\GBTools\..\..\.." },
                new RegistryOp { Kind = "set", Path = product + @"\Applications\GBTools", Name = "X", Value = new RegValue { Kind = 0 } },
                new RegistryOp { Kind = "rename", Path = product + @"\Applications\GBTools" },
                new RegistryOp { Kind = "delete", Path = @"HKCU\Software\Autodesk\AutoCADX\R24.3\ACAD-1001:804\Applications\GBTools" },
            };
            foreach (RegistryOp op in refused)
                Assert.Throws<InvalidOperationException>(() => native.Step(op));

            RegistryGuard.Check(new RegistryOp { Kind = "create", Path = product + @"\Applications" });
            RegistryGuard.Check(new RegistryOp { Kind = "create", Path = product + @"\applications\gbtools" });
            RegistryGuard.Check(new RegistryOp { Kind = "set", Path = product + @"\Applications\GBTools", Name = "", Value = RegValue.QWord(1) });
            RegistryGuard.Check(new RegistryOp { Kind = "delete", Path = product + @"\Applications\GBTools\Sub" });
        }

        [Fact]
        public void T11_Empty_Blank_Unknown_And_Duplicate_Ids_Rejected()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.False(svc.ApplyInstall(null, false).Ok);
                Assert.False(svc.ApplyInstall(new string[0], false).Ok);
                Assert.False(svc.ApplyInstall(new[] { " " }, false).Ok);
                Assert.False(svc.ApplyInstall(new[] { Id1, Id1.ToLowerInvariant() }, false).Ok);
                Assert.False(svc.ApplyInstall(new[] { "R24.3/ACAD-FFFF:804" }, false).Ok);
                Assert.False(svc.ApplyUninstall(new string[0]).Ok);
                Assert.False(svc.ApplyUninstall(new[] { Id1 }).Ok); // no receipt
                Assert.Equal(0, sb.Store.WriteCount);
            }
        }

        [Fact]
        public void T12_RegistryDiff_Round_Trips_Both_Directions()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                string app = Sandbox.AppPath(Id1);
                RegistryTree a = OriginalA(), b = InstallerService.BuildRegistration(@"C:\x.dll");
                sb.Store.SeedTree(app, a);
                foreach (RegistryOp op in RegistryDiff.Between(app, a, b)) sb.Store.Step(op);
                Assert.True(RegistryTree.Same(b, sb.Store.Snapshot(app)));
                foreach (RegistryOp op in RegistryDiff.Between(app, b, a)) sb.Store.Step(op);
                Assert.True(RegistryTree.Same(a, sb.Store.Snapshot(app)));
                foreach (RegistryOp op in RegistryDiff.Between(app, a, null)) sb.Store.Step(op);
                Assert.Null(sb.Store.Snapshot(app));
                Assert.Empty(RegistryDiff.Between(app, a, a.Clone()));
            }
        }

        // ---------------------------------------------------------------- V14-S1-R1-03: receipted drift is never replaceable

        [Fact]
        public void T13_Receipted_Drift_With_Replace_Is_Refused_On_Plan_And_Apply_With_Zero_Writes()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                Assert.True(svc.ApplyInstall(new[] { Id1 }, false).Ok); // clean install B
                Assert.Null(svc.State.LoadState().Records[Id1].Original);
                string app = Sandbox.AppPath(Id1);
                sb.Store.Step(new RegistryOp { Kind = "set", Path = app, Name = "CUSTOM", Value = RegValue.Sz("external") });
                sb.Store.Step(new RegistryOp { Kind = "create", Path = app + @"\D" });
                sb.Store.Step(new RegistryOp { Kind = "set", Path = app + @"\D", Name = "V", Value = RegValue.DWord(7) });
                RegistryTree d = sb.Store.Snapshot(app);
                byte[] receipt = File.ReadAllBytes(svc.State.StatePath);
                int writes = sb.Store.WriteCount;
                Assert.Equal("drift", Find(svc, Id1).Status);

                OperationPlan plan = svc.PlanInstall(new[] { Id1 }, true);
                Assert.False(plan.Ok);
                Assert.Equal("refuse", plan.Targets.Single().Action);
                Assert.Equal("drift", plan.Targets.Single().Status);
                Assert.Contains("外部修改", plan.Targets.Single().Reason);

                OperationResult r = svc.ApplyInstall(new[] { Id1 }, true);
                Assert.False(r.Ok);
                Assert.Equal("refuse", r.Targets.Single().Action);
                Assert.False(svc.ApplyUninstall(new[] { Id1 }).Ok);

                Assert.Equal(writes, sb.Store.WriteCount);
                Assert.True(RegistryTree.Same(d, sb.Store.Snapshot(app)));
                Assert.Equal("external", sb.Store.Snapshot(app).Values["CUSTOM"].Text);
                Assert.Equal(7, sb.Store.Snapshot(app + @"\D").Values["V"].Number);
                Assert.Equal(receipt, File.ReadAllBytes(svc.State.StatePath));
                Assert.False(svc.State.PendingExists);
            }
        }

        // ---------------------------------------------------------------- V14-S1-R1-02: recovery refuses external deletions

        /// <summary>Interrupted update B -> C with a common child subkey present in both Before and After.</summary>
        private static (string App, RegistryTree B, RegistryTree C) InterruptedUpdate(Sandbox sb, InstallerService svc)
        {
            string app = Sandbox.AppPath(Id1);
            RegistryTree b = InstallerService.BuildRegistration(sb.Dll("net48"));
            RegistryTree c = InstallerService.BuildRegistration(@"C:\NewPayload\net48\GbtTemplates.AutoCAD.dll");
            var common = new RegistryTree();
            common.Values["X"] = RegValue.Sz("kept");
            b.Children["Common"] = common.Clone();
            c.Children["Common"] = common.Clone();
            PendingTransaction tx = Pending(Id1, app, b, c);
            tx.Targets[0].Action = "update";
            svc.State.SavePending(tx);
            return (app, b, c);
        }

        private static void AssertRecoverRefusedWithZeroWrites(Sandbox sb, InstallerService svc, string app)
        {
            RegistryTree live = sb.Store.Snapshot(app);
            byte[] pending = File.ReadAllBytes(svc.State.PendingPath);

            OperationPlan plan = svc.PlanRecover();
            Assert.False(plan.Ok);
            Assert.True(plan.RecoveryRequired);
            Assert.Equal("refuse", plan.Targets.Single().Action);

            OperationResult r = svc.ApplyRecover();
            Assert.False(r.Ok);
            Assert.True(r.RecoveryRequired);
            Assert.False(r.RolledBack);
            Assert.Equal("refuse", r.Targets.Single().Action);

            Assert.Equal(0, sb.Store.WriteCount);
            Assert.True(RegistryTree.Same(live, sb.Store.Snapshot(app)));
            Assert.True(svc.State.PendingExists);
            Assert.Equal(pending, File.ReadAllBytes(svc.State.PendingPath));
        }

        [Fact]
        public void T14a_Recover_Refuses_When_Whole_Key_Deleted_Externally()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                (string app, _, _) = InterruptedUpdate(sb, svc);
                // live GBTools key absent although it exists in both Before and After.
                Assert.Null(sb.Store.Snapshot(app));
                AssertRecoverRefusedWithZeroWrites(sb, svc, app);
                Assert.Null(sb.Store.Snapshot(app));
            }
        }

        [Fact]
        public void T14b_Recover_Refuses_When_Common_Value_Deleted_Externally()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                (string app, RegistryTree b, RegistryTree c) = InterruptedUpdate(sb, svc);
                RegistryTree live = b.Clone();
                live.Values["LOADER"] = c.Values["LOADER"].Clone(); // crash after LOADER = C ...
                live.Values.Remove("MANAGED");                      // ... then MANAGED removed externally
                sb.Store.SeedTree(app, live);
                AssertRecoverRefusedWithZeroWrites(sb, svc, app);
                Assert.False(sb.Store.Snapshot(app).Values.ContainsKey("MANAGED"));
            }
        }

        [Fact]
        public void T14c_Recover_Refuses_When_Common_Subkey_Deleted_Externally()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                (string app, RegistryTree b, _) = InterruptedUpdate(sb, svc);
                RegistryTree live = b.Clone();
                live.Children.Remove("Common");
                sb.Store.SeedTree(app, live);
                AssertRecoverRefusedWithZeroWrites(sb, svc, app);
                Assert.Null(sb.Store.Snapshot(app + @"\Common"));
            }
        }

        [Fact]
        public void T15a_Recover_Interrupted_Update_With_Loader_C_Rolls_Back_To_B()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                (string app, RegistryTree b, RegistryTree c) = InterruptedUpdate(sb, svc);
                RegistryTree live = b.Clone();
                live.Values["LOADER"] = c.Values["LOADER"].Clone(); // MANAGED / LOADCTRLS / Common still present
                sb.Store.SeedTree(app, live);

                OperationPlan plan = svc.PlanRecover();
                Assert.True(plan.Ok, plan.Error);
                Assert.Equal("rollback", plan.Targets.Single().Action);
                OperationResult r = svc.ApplyRecover();
                Assert.True(r.Ok, r.Error);
                Assert.True(r.RolledBack);
                Assert.True(RegistryTree.Same(b, sb.Store.Snapshot(app)));
                Assert.False(svc.State.PendingExists);
            }
        }

        [Fact]
        public void T15b_Recover_Interrupted_Update_Still_At_B_Needs_No_Writes()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                (string app, RegistryTree b, _) = InterruptedUpdate(sb, svc);
                sb.Store.SeedTree(app, b.Clone());

                OperationResult r = svc.ApplyRecover();
                Assert.True(r.Ok, r.Error);
                Assert.Equal("none", r.Targets.Single().Action);
                Assert.Equal(0, sb.Store.WriteCount);
                Assert.True(RegistryTree.Same(b, sb.Store.Snapshot(app)));
                Assert.False(svc.State.PendingExists);
            }
        }

        [Fact]
        public void T15c_Recover_Interrupted_Uninstall_With_Null_After_Restores_Before()
        {
            using (var sb = new Sandbox())
            {
                sb.AddCad(Id1);
                InstallerService svc = sb.Service();
                string app = Sandbox.AppPath(Id1);
                RegistryTree b = InstallerService.BuildRegistration(sb.Dll("net48"));
                PendingTransaction tx = Pending(Id1, app, b, null);
                tx.Command = "uninstall";
                tx.Targets[0].Action = "uninstall";
                svc.State.SavePending(tx);
                sb.Store.Seed(Sandbox.ProductPath("HKCU", Id1) + @"\Applications");
                // The delete already happened (live == null): After == null, so this is not an external deletion.

                OperationPlan plan = svc.PlanRecover();
                Assert.True(plan.Ok, plan.Error);
                Assert.Equal("rollback", plan.Targets.Single().Action);
                OperationResult r = svc.ApplyRecover();
                Assert.True(r.Ok, r.Error);
                Assert.True(RegistryTree.Same(b, sb.Store.Snapshot(app)));
                Assert.False(svc.State.PendingExists);
            }
        }

        private static PendingTransaction Pending(string id, string path, RegistryTree before, RegistryTree after)
        {
            var tx = new PendingTransaction { TransactionId = Guid.NewGuid().ToString("D"), Command = "install", StartedUtc = DateTime.UtcNow };
            tx.Targets.Add(new PendingTargetEntry { InstanceId = id, RegistryPath = path, Action = "create", Before = before, After = after });
            return tx;
        }
    }
}
