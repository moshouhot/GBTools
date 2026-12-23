using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;

namespace GBToolsInstaller.Tests
{
    /// <summary>STA smoke tests: construct MainWindow (never shown) against an isolated seeded demo dir and the real built plugin DLLs.
    /// The window is driven via reflection so this test project needs no WPF references of its own.</summary>
    public class MainWindowTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "GBToolsInstallerUiTests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (Exception) { }
        }

        private string DemoDir => Path.Combine(_root, "demo");

        private static void OnSta(Action body)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { error = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "STA thread timed out.");
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        /// <summary>Creates the window on the current (STA) thread, runs the body, then closes it and shuts the dispatcher down.</summary>
        private static void WithWindow(InstallerService service, Action<object> body)
        {
            Type type = typeof(InstallerService).Assembly.GetType("GBToolsInstaller.MainWindow", true);
            object window = Activator.CreateInstance(type, Any, null, new object[] { service }, null);
            try { body(window); }
            finally
            {
                type.GetMethod("Close", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null).Invoke(window, null);
                object dispatcher = type.GetProperty("Dispatcher").GetValue(window);
                dispatcher.GetType().GetMethod("InvokeShutdown").Invoke(dispatcher, null);
            }
        }

        private static object Get(object target, string name) => target.GetType().GetProperty(name, Any).GetValue(target);
        private static object Field(object window, string name) => window.GetType().GetField(name, Any).GetValue(window);
        private static void Refresh(object window) => window.GetType().GetMethod("RefreshInstances", Any).Invoke(window, null);
        private static IReadOnlyList<InstanceRowViewModel> Rows(object window) => (IReadOnlyList<InstanceRowViewModel>)Get(window, "Rows");
        private static bool Enabled(object window, string control) => (bool)Get(Field(window, control), "IsEnabled");
        private static string Visibility(object window, string control) => Get(Field(window, control), "Visibility").ToString();

        [Fact]
        public void Window_Binds_All_Demo_Instances_Unchecked_And_Tracks_Recovery()
        {
            DemoEnvironment.Seed(DemoDir);
            byte[] registry = File.ReadAllBytes(Path.Combine(DemoDir, "registry.json"));
            string net48 = ManagedPayload.Inspect(TestPaths.Net48Dll, TestPaths.Target("net48")).Version;
            string net8 = ManagedPayload.Inspect(TestPaths.Net8Dll, TestPaths.Target("net8.0-windows")).Version;
            Assert.False(string.IsNullOrEmpty(net48));
            var service = new InstallerService(TestPaths.PluginBinDir, DemoDir);

            OnSta(() => WithWindow(service, w =>
            {
                IReadOnlyList<InstanceRowViewModel> rows = Rows(w);
                Assert.Equal(DemoEnvironment.InstanceCount, rows.Count);
                Assert.DoesNotContain(rows, r => r.Selected); // never pre-checked
                InstanceRowViewModel cad2024 = rows.Single(r => r.Id == "R24.3/ACAD-7101:804");
                Assert.Equal(net48, cad2024.SourceVersionText);
                Assert.Equal("未安装", cad2024.StatusText);
                Assert.Equal("AutoCAD 2024 (R24.3)", cad2024.CadVersion);
                Assert.Equal(net8, rows.Single(r => r.Id == "R25.1/ACAD-9101:409").SourceVersionText);
                Assert.Equal("注册冲突", rows.Single(r => r.Id == DemoEnvironment.ConflictInstanceId).StatusText);
                Assert.Equal(@"%CAD_ROOT%\Legacy.dll", rows.Single(r => r.Id == DemoEnvironment.ConflictInstanceId).RegisteredLoaderText);
                InstanceRowViewModel uninit = rows.Single(r => r.Id == "R25.0/ACAD-8101:804");
                Assert.Equal("尚未初始化", uninit.StatusText);
                Assert.Contains("刷新实例", uninit.DetailReason);

                Assert.False((bool)Get(w, "RecoveryRequired"));
                Assert.Equal("Collapsed", Visibility(w, "RecoveryBanner"));
                Assert.False(Enabled(w, "RecoverButton"));
                Assert.True(Enabled(w, "InstallButton"));

                // Checking a row then refreshing rebuilds every row unchecked.
                cad2024.Selected = true;
                Refresh(w);
                Assert.DoesNotContain(Rows(w), r => r.Selected);

                // An unfinished transaction raises the banner, enables recover and blocks install/uninstall.
                var pending = new PendingTransaction { TransactionId = Guid.NewGuid().ToString("D"), Command = "install" };
                pending.Targets.Add(new PendingTargetEntry
                {
                    InstanceId = cad2024.Id, Action = "create", RegistryPath = InstallerService.AppKeyPath("R24.3", "ACAD-7101:804"),
                });
                service.State.SavePending(pending);
                Refresh(w);
                Assert.True((bool)Get(w, "RecoveryRequired"));
                Assert.Equal("Visible", Visibility(w, "RecoveryBanner"));
                Assert.True(Enabled(w, "RecoverButton"));
                Assert.True(Enabled(w, "BannerRecoverButton"));
                Assert.False(Enabled(w, "InstallButton"));
                Assert.False(Enabled(w, "UninstallButton"));

                service.State.DeletePending();
                Refresh(w);
                Assert.False((bool)Get(w, "RecoveryRequired"));
                Assert.Equal("Collapsed", Visibility(w, "RecoveryBanner"));
            }));

            Assert.Equal(registry, File.ReadAllBytes(Path.Combine(DemoDir, "registry.json"))); // the window never writes on its own
            Assert.False(File.Exists(Path.Combine(DemoDir, "state.json")));
        }

        [Fact]
        public void Pack_Row_Clears_And_Is_Disabled_While_Busy()
        {
            DemoEnvironment.Seed(DemoDir);
            var service = new InstallerService(TestPaths.PluginBinDir, DemoDir);
            string[] pickers = { "PackPathBox", "PackFolderButton", "PackFileButton", "ClearPackButton" };

            OnSta(() => WithWindow(service, w =>
            {
                object box = Field(w, "PackPathBox");
                Action<string> setText = v => box.GetType().GetProperty("Text").SetValue(box, v);
                Action clear = () => w.GetType().GetMethod("OnClearPackClick", Any).Invoke(w, new object[] { null, null });
                Action<bool> setBusy = busy =>
                {
                    w.GetType().GetField("_busy", Any).SetValue(w, busy);
                    w.GetType().GetMethod("UpdateButtons", Any).Invoke(w, null);
                };

                Assert.Equal("适用于当前用户所有受管实例", Get(Field(w, "PackStatusText"), "Text"));
                Assert.All(pickers, name => Assert.True(Enabled(w, name)));
                setText(@"C:\packs\my.gbtpack");
                clear();
                Assert.Equal("", Get(box, "Text"));

                setText(@"C:\packs\my.gbtpack");
                setBusy(true);
                Assert.All(pickers, name => Assert.False(Enabled(w, name)));
                clear();
                Assert.Equal(@"C:\packs\my.gbtpack", Get(box, "Text"));
                setBusy(false);
                Assert.All(pickers, name => Assert.True(Enabled(w, name)));
            }));
        }

        [Fact]
        public void Window_Shows_Missing_Payload_When_Base_Dir_Has_No_Dlls()
        {
            DemoEnvironment.Seed(DemoDir);
            string emptyBase = Path.Combine(_root, "empty-base");
            Directory.CreateDirectory(emptyBase);
            var service = new InstallerService(emptyBase, DemoDir);

            OnSta(() => WithWindow(service, w =>
            {
                IReadOnlyList<InstanceRowViewModel> rows = Rows(w);
                Assert.Equal(DemoEnvironment.InstanceCount, rows.Count);
                Assert.All(rows, r => Assert.Equal("缺失/无效", r.SourceVersionText));
                Assert.Contains("源插件不可用", rows.Single(r => r.Id == "R24.3/ACAD-7101:804").DetailReason);
            }));
        }
    }
}
