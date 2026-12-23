using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using GbtTemplates;
using GbtTemplates.Tests;
using Xunit;

namespace GBToolsInstaller.Tests
{
    /// <summary>End-to-end CLI tests: isolated temp --demo-dir + the real built plugin DLLs as baseDir.
    /// A ThrowingRegistry is injected so any live registry access would fail the test.</summary>
    public class CommandLineTests : IDisposable
    {
        private const string Cad2024 = "R24.3/ACAD-7101:804";
        private const string Conflict = DemoEnvironment.ConflictInstanceId;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "GBToolsInstallerCliTests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (Exception) { }
        }

        private string DemoDir => Path.Combine(_root, "demo");
        private string RegistryFile => Path.Combine(DemoDir, "registry.json");
        private string StateFile => Path.Combine(DemoDir, "state.json");
        private string PendingFile => Path.Combine(DemoDir, "pending.json");

        private static (int Code, Dictionary<string, object> Json, string Err) Run(params string[] args)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            int code = Program.RunCli(args, TestPaths.PluginBinDir, new ThrowingRegistry(), null, stdout, stderr);
            string text = stdout.ToString().Trim();
            Assert.DoesNotContain("\n", text); // exactly one JSON line
            return (code, (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text), stderr.ToString());
        }

        private (int Code, Dictionary<string, object> Json, string Err) Demo(params string[] args) =>
            Run(new[] { "--demo-dir", DemoDir }.Concat(args).ToArray());

        private void Init() => Assert.Equal(0, Demo("demo-init").Code);

        private static List<Dictionary<string, object>> Objects(object jsonArray) =>
            ((object[])jsonArray).Cast<Dictionary<string, object>>().ToList();

        private Dictionary<string, object> Instance(string id) =>
            Objects(Demo("list").Json["instances"]).Single(i => (string)i["id"] == id);

        private static string AppPath(string id) => InstallerService.AppKeyPath(id.Split('/')[0], id.Split('/')[1]);

        private static string Net48Loader => Path.GetFullPath(TestPaths.Net48Dll);

        private static string SourceVersion(string target) =>
            ManagedPayload.Inspect(target == "net48" ? TestPaths.Net48Dll : TestPaths.Net8Dll, TestPaths.Target(target)).Version;

        private static Dictionary<string, object> SingleTarget(Dictionary<string, object> json) => Objects(json["targets"]).Single();

        [Fact]
        public void T01_DemoInit_Requires_DemoDir_Succeeds_Once_And_Refuses_Reinit()
        {
            var missing = Run("demo-init");
            Assert.Equal(2, missing.Code);
            Assert.Equal(false, missing.Json["ok"]);
            Assert.Equal("invalid_arguments", missing.Json["error"]);

            var init = Demo("demo-init");
            Assert.Equal(0, init.Code);
            Assert.Equal(true, init.Json["ok"]);
            Assert.Equal("demo", init.Json["mode"]);
            Assert.Equal(7, init.Json["instanceCount"]);
            Assert.True(File.Exists(RegistryFile));
            Assert.False(File.Exists(StateFile));
            byte[] before = File.ReadAllBytes(RegistryFile);

            var again = Demo("demo-init");
            Assert.Equal(1, again.Code);
            Assert.Equal(false, again.Json["ok"]);
            Assert.False(string.IsNullOrEmpty(again.Err));
            Assert.Equal(before, File.ReadAllBytes(RegistryFile));

            // A directory holding only state.json is also refused and left untouched.
            string other = Path.Combine(_root, "other");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "state.json"), "{}");
            Assert.Equal(1, Run("--demo-dir", other, "demo-init").Code);
            Assert.False(File.Exists(Path.Combine(other, "registry.json")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(other, "state.json")));
        }

        [Fact]
        public void T02_Info_Without_Registry_And_List_Reports_All_Demo_Instances()
        {
            var info = Demo("info");
            Assert.Equal(0, info.Code);
            Assert.Equal("info", info.Json["command"]);
            Assert.Equal("demo", info.Json["mode"]);
            Assert.False(info.Json.ContainsKey("instances"));
            var targets = Objects(info.Json["targets"]);
            Assert.Equal(new[] { "net48", "net8.0-windows" }, targets.Select(t => (string)t["id"]).ToArray());
            Assert.All(targets, t => Assert.Equal(true, t["valid"]));
            Assert.Equal(SourceVersion("net48"), targets[0]["version"]);
            Assert.False(Directory.Exists(DemoDir)); // info never touches the demo registry/state

            Init();
            byte[] registry = File.ReadAllBytes(RegistryFile);
            var list = Demo("list");
            Assert.Equal(0, list.Code);
            Assert.Equal("list", list.Json["command"]);
            Assert.Equal(false, list.Json["recoveryRequired"]);
            Assert.Equal(2, Objects(list.Json["targets"]).Count);
            var instances = Objects(list.Json["instances"]);
            var expected = new Dictionary<string, string>
            {
                ["R22.0/ACAD-1001:804"] = "not_installed", [Cad2024] = "not_installed", ["R25.1/ACAD-9101:804"] = "not_installed",
                ["R25.1/ACAD-9101:409"] = "not_installed", ["R24.3/ACAD-7104:804"] = "not_installed",
                ["R25.0/ACAD-8101:804"] = "uninitialized", [Conflict] = "conflict",
            };
            Assert.Equal(expected.Count, instances.Count);
            foreach (var e in expected) Assert.Equal(e.Value, instances.Single(i => (string)i["id"] == e.Key)["status"]);

            var english = instances.Single(i => (string)i["id"] == "R25.1/ACAD-9101:409");
            Assert.Equal("AutoCAD 2026 - English", english["productName"]);
            Assert.Equal("net8.0-windows", english["targetId"]);
            Assert.Equal(SourceVersion("net8.0-windows"), english["sourceVersion"]);
            Assert.Equal(true, english["available"]);
            Assert.Contains("Architecture", (string)instances.Single(i => (string)i["id"] == "R24.3/ACAD-7104:804")["productName"]);
            var uninit = instances.Single(i => (string)i["id"] == "R25.0/ACAD-8101:804");
            Assert.Equal(false, uninit["inHkcu"]);
            Assert.False(string.IsNullOrEmpty((string)uninit["reason"]));

            var conflict = instances.Single(i => (string)i["id"] == Conflict);
            Assert.Equal(SourceVersion("net48"), conflict["sourceVersion"]); // live payload on disk
            Assert.Null(conflict["registeredVersion"]);                      // legacy LOADER file does not exist
            Assert.Null(conflict["receiptVersion"]);                         // no state.json receipt
            Assert.Equal(false, conflict["hasReceipt"]);
            Assert.Equal(@"%CAD_ROOT%\Legacy.dll", conflict["registeredLoader"]);

            Assert.Equal(registry, File.ReadAllBytes(RegistryFile));
            Assert.False(File.Exists(StateFile));
        }

        [Fact]
        public void T03_Previews_Are_Read_Only()
        {
            var uninitialized = Demo("install", Cad2024); // demo dir not initialized: runtime error, nothing created
            Assert.Equal(1, uninitialized.Code);
            Assert.False(Directory.Exists(DemoDir));

            Init();
            byte[] registry = File.ReadAllBytes(RegistryFile);
            var p = Demo("install", Cad2024);
            Assert.Equal(0, p.Code);
            Assert.Equal(true, p.Json["ok"]);
            Assert.Equal(false, p.Json["applied"]);
            Assert.Equal(true, p.Json["canApply"]);
            Assert.Equal(false, p.Json["recoveryRequired"]);
            Assert.Empty((object[])p.Json["errors"]);
            Assert.Equal("create", SingleTarget(p.Json)["action"]);
            Assert.Equal(Net48Loader, SingleTarget(p.Json)["loader"]);

            var u = Demo("uninstall", Cad2024); // no receipt
            Assert.Equal(0, u.Code);
            Assert.Equal(false, u.Json["canApply"]);
            Assert.NotEmpty((object[])u.Json["errors"]);

            var c = Demo("install", Conflict); // conflict without --replace
            Assert.Equal(0, c.Code);
            Assert.Equal(false, c.Json["canApply"]);
            Assert.Equal(true, Demo("install", Conflict, "--replace").Json["canApply"]);
            Assert.Equal(false, Demo("install", "R25.0/ACAD-8101:804").Json["canApply"]); // uninitialized

            Assert.Equal(registry, File.ReadAllBytes(RegistryFile));
            Assert.False(File.Exists(StateFile));
            Assert.False(File.Exists(PendingFile));
        }

        [Fact]
        public void T04_Install_Apply_List_Then_Uninstall_Apply()
        {
            Init();
            var a = Demo("install", Cad2024, "--apply");
            Assert.Equal(0, a.Code);
            Assert.Equal(true, a.Json["ok"]);
            Assert.Equal(true, a.Json["applied"]);
            Assert.Equal(false, a.Json["recoveryRequired"]);
            Assert.False(string.IsNullOrEmpty((string)a.Json["transactionId"]));
            Assert.False(File.Exists(PendingFile));

            var inst = Instance(Cad2024);
            Assert.Equal("registered", inst["status"]);
            Assert.Equal(Net48Loader, inst["registeredLoader"]);
            Assert.Equal(SourceVersion("net48"), inst["registeredVersion"]);
            Assert.Equal(SourceVersion("net48"), inst["receiptVersion"]);
            Assert.Equal(true, inst["hasReceipt"]);

            // receiptVersion comes from state.json only and never replaces the live disk versions.
            var state = new InstallerState(DemoDir);
            InstallerStateData data = state.LoadState();
            data.Records[Cad2024].InstalledVersion = "0.0.0.1";
            state.SaveState(data);
            inst = Instance(Cad2024);
            Assert.Equal("0.0.0.1", inst["receiptVersion"]);
            Assert.Equal(SourceVersion("net48"), inst["registeredVersion"]);
            Assert.Equal(SourceVersion("net48"), inst["sourceVersion"]);
            Assert.Equal("registered", inst["status"]);

            var u = Demo("uninstall", Cad2024, "--apply");
            Assert.Equal(0, u.Code);
            Assert.Equal(true, u.Json["applied"]);
            inst = Instance(Cad2024);
            Assert.Equal("not_installed", inst["status"]);
            Assert.Equal(false, inst["registered"]);
            Assert.Equal(false, inst["hasReceipt"]);
            Assert.Null(new FileRegistryStore(DemoDir).Snapshot(AppPath(Cad2024)));
            Assert.False(File.Exists(PendingFile));
        }

        [Fact]
        public void T05_Conflict_Requires_Replace_And_Uninstall_Restores_Original_Verbatim()
        {
            Init();
            string app = AppPath(Conflict);
            RegistryTree original = new FileRegistryStore(DemoDir).Snapshot(app);
            Assert.True(RegistryTree.Same(DemoEnvironment.LegacyConflictTree(), original));
            byte[] registry = File.ReadAllBytes(RegistryFile);

            var refused = Demo("install", Conflict, "--apply");
            Assert.Equal(1, refused.Code);
            Assert.Equal(false, refused.Json["ok"]);
            Assert.Equal(false, refused.Json["applied"]);
            Assert.Equal(false, refused.Json["canApply"]);
            Assert.NotEmpty((object[])refused.Json["errors"]);
            Assert.Equal(registry, File.ReadAllBytes(RegistryFile));
            Assert.False(File.Exists(StateFile));
            Assert.False(File.Exists(PendingFile));

            var replaced = Demo("install", Conflict, "--apply", "--replace");
            Assert.Equal(0, replaced.Code);
            Assert.Equal("replace", SingleTarget(replaced.Json)["action"]);
            Assert.True(RegistryTree.Same(InstallerService.BuildRegistration(Net48Loader), new FileRegistryStore(DemoDir).Snapshot(app)));
            Assert.Equal("registered", Instance(Conflict)["status"]);

            var u = Demo("uninstall", Conflict, "--apply");
            Assert.Equal(0, u.Code);
            RegistryTree restored = new FileRegistryStore(DemoDir).Snapshot(app);
            Assert.True(RegistryTree.Same(original, restored));
            Assert.Equal(2, restored.Values["LOADER"].Kind);
            Assert.Equal(@"%CAD_ROOT%\Legacy.dll", restored.Values["LOADER"].Text);
            Assert.Equal("legacy-default", restored.Values[""].Text);
            Assert.Equal(11, restored.Values["Timestamp"].Kind);
            Assert.Equal(0x0123456789ABCDEFL, restored.Values["Timestamp"].Number);
            Assert.Equal(3, restored.Values["RawBytes"].Kind);
            Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01 }, restored.Values["RawBytes"].Bytes);
            Assert.Equal(7, restored.Values["Tags"].Kind);
            Assert.Equal(new[] { "legacy", "", "gb" }, restored.Values["Tags"].Strings);
            Assert.Equal("legacy", restored.Children["Settings"].Values["Mode"].Text);
            Assert.Equal("conflict", Instance(Conflict)["status"]);
        }

        [Fact]
        public void T06_Recover_Preview_And_Apply_Restore_Before_And_Clear_Pending()
        {
            Init();
            string app = AppPath(Cad2024);
            RegistryTree after = InstallerService.BuildRegistration(Net48Loader);
            new FileRegistryStore(DemoDir).SeedTree(app, after); // crash after the write, before commit
            new InstallerState(DemoDir).SavePending(new PendingTransaction
            {
                TransactionId = Guid.NewGuid().ToString("D"), Command = "install", StartedUtc = DateTime.UtcNow,
                Targets = { new PendingTargetEntry { InstanceId = Cad2024, RegistryPath = app, Action = "create", Before = null, After = after, Applied = true } },
            });
            byte[] registry = File.ReadAllBytes(RegistryFile);

            Assert.Equal(true, Demo("list").Json["recoveryRequired"]);
            var blocked = Demo("install", "R22.0/ACAD-1001:804");
            Assert.Equal(0, blocked.Code);
            Assert.Equal(false, blocked.Json["canApply"]);
            Assert.Equal(true, blocked.Json["recoveryRequired"]);

            var p = Demo("recover");
            Assert.Equal(0, p.Code);
            Assert.Equal(false, p.Json["applied"]);
            Assert.Equal(true, p.Json["canApply"]);
            Assert.Equal(true, p.Json["recoveryRequired"]);
            Assert.Equal("rollback", SingleTarget(p.Json)["action"]);
            Assert.Equal(registry, File.ReadAllBytes(RegistryFile));
            Assert.True(File.Exists(PendingFile));

            var r = Demo("recover", "--apply");
            Assert.Equal(0, r.Code);
            Assert.Equal(true, r.Json["applied"]);
            Assert.Equal(true, r.Json["rolledBack"]);
            Assert.Equal(false, r.Json["recoveryRequired"]);
            Assert.False(File.Exists(PendingFile));
            Assert.Null(new FileRegistryStore(DemoDir).Snapshot(app));
            Assert.Equal(false, Demo("list").Json["recoveryRequired"]);
            Assert.Equal(0, Demo("recover", "--apply").Code); // nothing pending: no-op
        }

        [Theory]
        [InlineData("--pack")]
        [InlineData("list", "--pack")]
        [InlineData("--bogus")]
        [InlineData("--demo-dir=x", "list")]
        [InlineData("uninstall", Cad2024, "--replace")]
        [InlineData("recover", "--replace")]
        [InlineData("info", "--apply")]
        [InlineData("list", "--apply")]
        [InlineData("status", "--apply")]
        [InlineData("install")]
        [InlineData("install", "--apply")]
        [InlineData("uninstall", "--apply")]
        [InlineData("install", Cad2024, "r24.3/acad-7101:804")]
        [InlineData("info", "extra")]
        [InlineData("list", "extra")]
        [InlineData("recover", "extra")]
        [InlineData("--demo-dir")]
        [InlineData("--demo-dir", "--apply", "list")]
        [InlineData("--demo-dir", "a", "--demo-dir", "b", "list")]
        [InlineData("--demo-dir", "a", "demo-init", "--apply")]
        [InlineData("--demo-dir", "a", "demo-init", "extra")]
        [InlineData("--demo-dir", "bad|dir", "list")]
        [InlineData("--demo-dir", "bad|dir")]
        [InlineData("--demo-dir", "   ")]
        [InlineData("--demo-dir", "")]
        [InlineData("demo-init")]
        [InlineData("frobnicate")]
        [InlineData("info", "--help")]
        [InlineData("install", Cad2024, "--pack")]
        [InlineData("install", Cad2024, "--pack", "")]
        [InlineData("install", Cad2024, "--pack", "   ")]
        [InlineData("install", Cad2024, "--pack", "--apply")]
        [InlineData("install", Cad2024, "--pack", "a", "--pack", "b")]
        [InlineData("list", "--pack", @"C:\packs\my.gbtpack")]
        [InlineData("info", "--pack", @"C:\packs\my.gbtpack")]
        [InlineData("uninstall", Cad2024, "--pack", @"C:\packs\my.gbtpack")]
        [InlineData("recover", "--pack", @"C:\packs\my.gbtpack")]
        [InlineData("--demo-dir", "a", "demo-init", "--pack", @"C:\packs\my.gbtpack")]
        public void T07_Invalid_Arguments_Exit_2_With_Json(params string[] args)
        {
            var r = Run(args);
            Assert.Equal(2, r.Code);
            Assert.Equal(false, r.Json["ok"]);
            Assert.Equal("invalid_arguments", r.Json["error"]);
            Assert.False(string.IsNullOrEmpty((string)r.Json["message"]));
            Assert.False(string.IsNullOrEmpty(r.Err));
        }

        // ---------------------------------------------------------------- V14-S1-R1-01: --demo-dir never falls back to live

        [Fact]
        public void T08_GuiLaunch_No_Args_Is_Live_And_Valid_DemoDir_Is_Demo()
        {
            Assert.True(Program.TryParseGuiLaunch(new string[0], out string live, out string liveError));
            Assert.Null(live);
            Assert.Null(liveError);

            DemoEnvironment.Seed(DemoDir);
            Assert.True(Program.TryParseGuiLaunch(new[] { "--demo-dir", DemoDir }, out string demo, out string demoError));
            Assert.Null(demoError);
            Assert.Equal(DemoDir, demo);
            var svc = new InstallerService(TestPaths.PluginBinDir, demo);
            Assert.IsType<FileRegistryStore>(svc.Registry);
            Assert.Equal(Path.GetFullPath(DemoDir), svc.DemoDir);

            // Not a GUI launch (CLI handles it and exits 2): false without a GUI error.
            Assert.False(Program.TryParseGuiLaunch(new[] { "--demo-dir" }, out string cli, out string cliError));
            Assert.Null(cli);
            Assert.Null(cliError);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("bad|dir")]
        [InlineData("<file>")]
        public void T09_GuiLaunch_Invalid_DemoDir_Fails_Closed_Never_Live(string value)
        {
            if (value == "<file>")
            {
                Directory.CreateDirectory(_root);
                value = Path.Combine(_root, "not-a-dir.txt");
                File.WriteAllText(value, "x");
            }
            Assert.False(Program.TryParseGuiLaunch(new[] { "--demo-dir", value }, out string demoDir, out string error));
            Assert.Null(demoDir);
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Throws<ArgumentException>(() => new InstallerService(TestPaths.PluginBinDir, value));

            var r = Run("--demo-dir", value, "list"); // same validation on the CLI path: exit 2, no service created
            Assert.Equal(2, r.Code);
            Assert.Equal("invalid_arguments", r.Json["error"]);
        }

        [Fact]
        public void T10_Service_Rejects_Blank_DemoDir_And_Only_Null_Means_Live()
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(() => new InstallerService(TestPaths.PluginBinDir, "   "));
            Assert.StartsWith("Demo directory cannot be empty or whitespace.", ex.Message);
            Assert.Throws<ArgumentException>(() => new InstallerService(TestPaths.PluginBinDir, ""));
        }

        // ---------------------------------------------------------------- V1.5: --pack

        private string PackCacheDir => Path.Combine(DemoDir, "GBTools", "packs");

        [Fact]
        public void T11_Pack_Preview_Apply_List_Uninstall_Stays_In_DemoDir()
        {
            Init();
            using (var pack = new GbtPackFixture())
            {
                var preview = Demo("install", Cad2024, "--pack", pack.Root);
                Assert.Equal(0, preview.Code);
                Assert.Equal(true, preview.Json["canApply"]);
                Assert.Equal("acme.std-pack", ((Dictionary<string, object>)preview.Json["pack"])["packId"]);
                Assert.False(Directory.Exists(PackCacheDir) && Directory.EnumerateFileSystemEntries(PackCacheDir).Any());

                var apply = Demo("install", Cad2024, "--apply", "--pack", pack.Root);
                Assert.Equal(0, apply.Code);
                Assert.Contains("pack", apply.Json.Keys);
                var binding = (Dictionary<string, object>)Demo("list").Json["packBinding"];
                Assert.Equal("acme.std-pack", binding["packId"]);
                Assert.Equal("1.0.0", binding["version"]);
                Assert.Equal("directory", binding["sourceKind"]);
                Assert.Equal(Cad2024, (string)Assert.Single((object[])binding["managedInstanceIds"]), ignoreCase: true);

                var runtime = new GbtPackRuntime(new GbtPackCache(PackCacheDir, new Version(1, 5, 0)));
                runtime.EnsureInitialized();
                Assert.Equal("acme.std-pack", runtime.Current.Manifest.Id);

                var remove = Demo("uninstall", Cad2024, "--apply");
                Assert.Equal(0, remove.Code);
                Assert.Contains("pack", remove.Json.Keys);
                Assert.DoesNotContain("packBinding", Demo("list").Json.Keys);
                Assert.False(File.Exists(Path.Combine(PackCacheDir, "selection.json")));
            }
        }

        [Fact]
        public void T12_Unusable_Pack_Blocks_Install_Without_Writes()
        {
            Init();
            string missing = Path.Combine(_root, "missing.gbtpack");

            var preview = Demo("install", Cad2024, "--pack", missing);
            Assert.Equal(0, preview.Code);
            Assert.Equal(false, preview.Json["canApply"]);
            Assert.Equal(false, ((Dictionary<string, object>)preview.Json["pack"])["allowed"]);

            var apply = Demo("install", Cad2024, "--apply", "--replace", "--pack", missing);
            Assert.Equal(1, apply.Code);
            Assert.Equal(false, apply.Json["ok"]);
            Assert.Equal(false, apply.Json["canApply"]);
            Assert.False(File.Exists(StateFile));
            Assert.False(File.Exists(PendingFile));
        }

        [Fact]
        public void T13_Install_Without_Pack_Keeps_Legacy_Json()
        {
            Init();
            var apply = Demo("install", Cad2024, "--apply");
            Assert.Equal(0, apply.Code);
            Assert.DoesNotContain("pack", apply.Json.Keys);
            Assert.DoesNotContain("packBinding", Demo("list").Json.Keys);
            Assert.False(Directory.Exists(PackCacheDir));
        }
    }
}
