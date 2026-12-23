using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    /// <summary>V15-S3h: STA smoke tests of the studio window (never shown), driven by reflection so no WPF references are needed.</summary>
    public sealed class MainWindowTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const string Id = "example-institute";
        private const string Name = "示例设计院";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "gbt-studio-ui-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        [Fact]
        public void Window_StartsIdle_WithProjectActionsDisabled()
        {
            OnWindow(ui =>
            {
                Assert.False(ui.IsBusy);
                Assert.Empty(ui.Diagnostics);
                Assert.Equal("GBTools 院标管理器 v1.5.0", ui.Text("HeaderText"));
                Assert.Equal("尚未加载项目", ui.Text("CurrentProjectText"));
                Assert.Equal("就绪", ui.Text("StatusText"));
                Assert.Equal("", ui.Text("IdBox"));
                Assert.Equal("1.0.0", ui.Text("VersionBox"));
                Assert.Equal("1.5.0", ui.Text("MinPluginBox"));
                Assert.Equal("建筑", ui.Text("DisciplineBox"));
                Assert.Equal("Collapsed", ui.Get("BusyBar", "Visibility").ToString());
                foreach (string name in new[] { "LoadButton", "NewButton", "InspectButton" })
                    Assert.True(ui.Enabled(name), name);
                foreach (string name in new[] { "SaveButton", "ExportButton", "ImportXlsxButton", "ImportDwgButton", "ValidateButton", "BuildButton" })
                    Assert.False(ui.Enabled(name), name);
            });
        }

        [Fact]
        public void LoadProject_FillsMetadataAndResources()
        {
            string project = NewProject("2.3.4");
            AddResources(project);

            OnWindow(ui =>
            {
                ui.Load(project);
                Assert.Empty(ui.Diagnostics);
                Assert.Equal(Id, ui.Text("IdBox"));
                Assert.Equal(Name, ui.Text("NameBox"));
                Assert.Equal("2.3.4", ui.Text("VersionBox"));
                Assert.Equal("1.5.0", ui.Text("MinPluginBox"));
                Assert.Equal("建筑", ui.Text("DisciplineBox"));
                Assert.Contains(project, ui.Text("CurrentProjectText"));
                Assert.Equal(new[] { "frames/A1.dwg", "symbols/s1.dwg", "thumbnails/A1.png" },
                    (IEnumerable<string>)ui.Get("ResourceList", "ItemsSource"));
                Assert.True(ui.Enabled("ValidateButton"));
                Assert.True(ui.Enabled("BuildButton"));
            });
        }

        [Fact]
        public void Validate_ValidProject_HasNoErrors()
        {
            string project = NewProject();

            OnWindow(ui =>
            {
                ui.Load(project);
                StudioResult r = ui.Run("RunValidateAsync");
                Assert.True(r.Ok, Describe(r));
                Assert.Empty(r.Errors);
                Assert.DoesNotContain(ui.Diagnostics, d => d.Severity == "错误");
                Assert.False(ui.IsBusy);
            });
        }

        [Fact]
        public void Validate_BrokenMetadata_ListsCodeAndLocation()
        {
            string project = NewProject();
            WriteUtf8(Path.Combine(project, "project.json"),
                "{\"projectVersion\":1,\"id\":\"Bad ID\",\"name\":\"x\",\"version\":\"1.0.0\",\"minPluginVersion\":\"1.5.0\",\"defaultDiscipline\":\"建筑\"}\n");

            OnWindow(ui =>
            {
                ui.Load(project);
                Assert.Equal("", ui.Text("IdBox"));
                Assert.True(ui.Enabled("ValidateButton")); // a broken project can still be validated
                StudioResult r = ui.Run("RunValidateAsync");
                Assert.False(r.Ok);
                Assert.Contains(ui.Diagnostics, d => d.Code == "pack_id_invalid" && d.Location == "project.json" && d.Severity == "错误");
                Assert.Contains("pack_id_invalid", ui.Text("StatusText"));
            });
        }

        [Fact]
        public void Validate_CorruptLayers_FailsWithDiagnostic()
        {
            string project = NewProject();
            WriteUtf8(Path.Combine(project, "layers.json"), "{ not json");

            OnWindow(ui =>
            {
                ui.Load(project);
                StudioResult r = ui.Run("RunValidateAsync");
                Assert.False(r.Ok);
                Assert.Contains(ui.Diagnostics, d => d.Code == "pack_invalid");
            });
        }

        [Fact]
        public void Build_WritesReleaseAndArchive_ThenReturnsToIdle()
        {
            string project = NewProject();
            AddResources(project);
            string release = Path.Combine(_root, "release"), archive = Path.Combine(_root, "pack.gbtpack");

            OnWindow(ui =>
            {
                ui.Load(project);
                ui.Set("ReleaseDirBox", "Text", release);
                ui.Set("ArchiveBox", "Text", archive);
                StudioResult r = ui.Run("RunBuildAsync");
                Assert.True(r.Ok, Describe(r));
                Assert.True(File.Exists(Path.Combine(release, "manifest.json")));
                Assert.True(File.Exists(archive));
                Assert.False(ui.IsBusy);
                Assert.True(ui.Enabled("BuildButton"));
                Assert.Contains(release, ui.Text("SummaryText"));
            });
        }

        [Fact]
        public void Build_RefusesUnsavedMetadata_UntilSaved()
        {
            string project = NewProject();
            string release = Path.Combine(_root, "release");

            OnWindow(ui =>
            {
                ui.Load(project);
                ui.Set("ReleaseDirBox", "Text", release);
                ui.Set("VersionBox", "Text", "1.0.1");
                StudioResult refused = ui.Run("RunBuildAsync");
                Assert.Equal("metadata_unsaved", Assert.Single(refused.Errors).Code);
                Assert.False(Directory.Exists(release));

                var saved = (StudioResult)ui.Invoke("SaveProjectMetadata");
                Assert.True(saved.Ok, Describe(saved));
                StudioResult built = ui.Run("RunBuildAsync");
                Assert.True(built.Ok, Describe(built));
                Assert.Equal("1.0.1", built.Version);
            });
        }

        [Fact]
        public void BusyWindow_RefusesASecondOperation()
        {
            string project = NewProject();

            OnWindow(ui =>
            {
                ui.Load(project);
                using (var gate = new ManualResetEventSlim())
                {
                    Func<StudioResult> slow = () =>
                    {
                        gate.Wait(TimeSpan.FromSeconds(30));
                        return new StudioResult { Ok = true, Command = "slow" };
                    };
                    var first = (Task<StudioResult>)ui.Invoke("RunOperationAsync", "测试", slow, null);
                    try
                    {
                        Assert.True(ui.IsBusy);
                        Assert.False(ui.Enabled("ValidateButton"));
                        Assert.False(ui.Enabled("LoadButton"));
                        Assert.Equal("busy", Assert.Single(ui.Run("RunValidateAsync").Errors).Code);
                    }
                    finally { gate.Set(); }
                    Assert.True(ui.Await(first).Ok);
                }
                Assert.False(ui.IsBusy);
                Assert.True(ui.Enabled("ValidateButton"));
            });
        }

        // ------------------------------------------------------------------ fixtures

        private static string Describe(StudioResult r) => string.Join("; ", r.Errors.Select(e => e.Code + " " + e.File + " " + e.Message));

        private string NewProject(string version = "1.0.0")
        {
            string dir = Path.Combine(_root, "proj");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, Version = version, OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            return dir;
        }

        private static void AddResources(string project)
        {
            byte[] dwg = Encoding.ASCII.GetBytes("AC1032").Concat(new byte[64]).ToArray();
            WriteBytes(Path.Combine(project, "frames", "A1.dwg"), dwg);
            WriteBytes(Path.Combine(project, "symbols", "s1.dwg"), dwg);
            WriteBytes(Path.Combine(project, "thumbnails", "A1.png"),
                new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 });
            WriteUtf8(Path.Combine(project, "titleblocks.json"),
                "{\"mappingVersion\":2,\"metadata\":{},\"customFields\":[],\"items\":[{\"id\":\"A1\",\"discipline\":\"建筑\"," +
                "\"framePath\":\"frames/A1.dwg\",\"thumbnailPath\":\"thumbnails/A1.png\",\"priority\":10}]," +
                "\"symbols\":[{\"id\":\"s1\",\"name\":\"索引符号\",\"symbolPath\":\"symbols/s1.dwg\"}]}\n");
        }

        private static void WriteUtf8(string path, string text) => WriteBytes(path, new UTF8Encoding(false).GetBytes(text));

        private static void WriteBytes(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        // ------------------------------------------------------------------ STA window driver

        /// <summary>Creates the window on a new STA thread with a dispatcher context, runs the body, then closes it.</summary>
        private static void OnWindow(Action<Ui> body)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Type type = typeof(StudioService).Assembly.GetType("GBToolsPackStudio.MainWindow", true);
                    object window = Activator.CreateInstance(type, true);
                    object dispatcher = type.GetProperty("Dispatcher").GetValue(window);
                    Type context = dispatcher.GetType().Assembly.GetType("System.Windows.Threading.DispatcherSynchronizationContext", true);
                    SynchronizationContext.SetSynchronizationContext((SynchronizationContext)Activator.CreateInstance(context, dispatcher));
                    try { body(new Ui(window, dispatcher)); }
                    finally
                    {
                        type.GetMethod("Close", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null).Invoke(window, null);
                        dispatcher.GetType().GetMethod("InvokeShutdown").Invoke(dispatcher, null);
                    }
                }
                catch (Exception ex) { error = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex; }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "STA thread timed out.");
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        private sealed class Ui
        {
            private readonly object _window;
            private readonly object _dispatcher;

            public Ui(object window, object dispatcher)
            {
                _window = window;
                _dispatcher = dispatcher;
            }

            public bool IsBusy => (bool)Property(_window, "IsBusy").GetValue(_window);
            public IReadOnlyList<DiagnosticRow> Diagnostics => (IReadOnlyList<DiagnosticRow>)Property(_window, "Diagnostics").GetValue(_window);

            private static PropertyInfo Property(object target, string name) => target.GetType().GetProperty(name, Any);
            private object Control(string name) => _window.GetType().GetField(name, Any).GetValue(_window);

            public object Get(string control, string property)
            {
                object target = Control(control);
                return Property(target, property).GetValue(target);
            }

            public void Set(string control, string property, object value)
            {
                object target = Control(control);
                Property(target, property).SetValue(target, value);
            }

            public string Text(string control) => (string)Get(control, "Text");
            public bool Enabled(string control) => (bool)Get(control, "IsEnabled");
            public object Invoke(string method, params object[] args) => _window.GetType().GetMethod(method, Any).Invoke(_window, args);
            public void Load(string project) => Invoke("LoadProjectFromPath", project);
            public StudioResult Run(string method) => Await((Task<StudioResult>)Invoke(method));

            /// <summary>Pumps the dispatcher until the task completes, so the window's continuations run on this thread.</summary>
            public StudioResult Await(Task<StudioResult> task)
            {
                Type frameType = _dispatcher.GetType().Assembly.GetType("System.Windows.Threading.DispatcherFrame", true);
                object frame = Activator.CreateInstance(frameType);
                PropertyInfo keepRunning = frameType.GetProperty("Continue");
                task.ContinueWith(_ => keepRunning.SetValue(frame, false), TaskScheduler.Default);
                _dispatcher.GetType().GetMethod("PushFrame", BindingFlags.Static | BindingFlags.Public).Invoke(null, new[] { frame });
                return task.GetAwaiter().GetResult();
            }
        }
    }
}
