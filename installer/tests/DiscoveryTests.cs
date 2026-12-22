using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Xunit;

namespace GBToolsInstaller.Tests
{
    /// <summary>Pure in-memory registry (case-insensitive keys); zero live Windows registry access.</summary>
    internal sealed class FakeRegistry : IReadOnlyRegistry
    {
        private readonly Dictionary<string, Dictionary<string, object>> _keys =
            new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

        public FakeRegistry Key(string hive, string path, params (string Name, object Value)[] values)
        {
            string[] parts = path.Split('\\');
            for (int i = 1; i <= parts.Length; i++)
            {
                string k = hive + "\\" + string.Join("\\", parts.Take(i));
                if (!_keys.ContainsKey(k)) _keys[k] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            }
            foreach (var v in values) _keys[hive + "\\" + path][v.Name] = v.Value;
            return this;
        }

        public string[] GetSubKeyNames(string hive, string subKeyPath)
        {
            string prefix = hive + "\\" + subKeyPath + "\\";
            return _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.Substring(prefix.Length)).Where(r => r.IndexOf('\\') < 0).ToArray();
        }

        public bool KeyExists(string hive, string subKeyPath) => _keys.ContainsKey(hive + "\\" + subKeyPath);

        public string GetStringValue(string hive, string subKeyPath, string name) =>
            _keys.TryGetValue(hive + "\\" + subKeyPath, out var v) && v.TryGetValue(name, out var o) ? o as string : null;

        public int? GetDwordValue(string hive, string subKeyPath, string name) =>
            _keys.TryGetValue(hive + "\\" + subKeyPath, out var v) && v.TryGetValue(name, out var o) && o is int i ? i : (int?)null;
    }

    /// <summary>Fails the test if any registry access happens (used for the offline `info` command).</summary>
    internal sealed class ThrowingRegistry : IReadOnlyRegistry
    {
        public string[] GetSubKeyNames(string hive, string subKeyPath) => throw new InvalidOperationException("registry accessed");
        public bool KeyExists(string hive, string subKeyPath) => throw new InvalidOperationException("registry accessed");
        public string GetStringValue(string hive, string subKeyPath, string name) => throw new InvalidOperationException("registry accessed");
        public int? GetDwordValue(string hive, string subKeyPath, string name) => throw new InvalidOperationException("registry accessed");
    }

    public class DiscoveryTests
    {
        private const string Root = @"Software\Autodesk\AutoCAD";
        private const string FakeCad = @"C:\FakeCAD\";

        private static readonly Dictionary<string, (int Year, string Target, string Framework)> Series =
            new Dictionary<string, (int, string, string)>
            {
                ["R20.0"] = (2015, "net48", ".NETFramework,Version=v4.8"), ["R20.1"] = (2016, "net48", ".NETFramework,Version=v4.8"),
                ["R21.0"] = (2017, "net48", ".NETFramework,Version=v4.8"), ["R22.0"] = (2018, "net48", ".NETFramework,Version=v4.8"),
                ["R23.0"] = (2019, "net48", ".NETFramework,Version=v4.8"), ["R23.1"] = (2020, "net48", ".NETFramework,Version=v4.8"),
                ["R24.0"] = (2021, "net48", ".NETFramework,Version=v4.8"), ["R24.1"] = (2022, "net48", ".NETFramework,Version=v4.8"),
                ["R24.2"] = (2023, "net48", ".NETFramework,Version=v4.8"), ["R24.3"] = (2024, "net48", ".NETFramework,Version=v4.8"),
                ["R25.0"] = (2025, "net8.0-windows", ".NETCoreApp,Version=v8.0"), ["R25.1"] = (2026, "net8.0-windows", ".NETCoreApp,Version=v8.0"),
            };

        private static string P(string series, string product) => Root + "\\" + series + "\\" + product;

        private static bool ExeValidator(string path) => path.StartsWith(FakeCad, StringComparison.OrdinalIgnoreCase);

        private static List<PayloadInfo> ValidPayloads() => new List<PayloadInfo>
        {
            new PayloadInfo { TargetId = "net48", Path = TestPaths.Net48Dll, Exists = true, Valid = true },
            new PayloadInfo { TargetId = "net8.0-windows", Path = TestPaths.Net8Dll, Exists = true, Valid = true },
        };

        private static FakeRegistry AddInstance(FakeRegistry r, string series, string product, string productName,
            string location = null, bool hklm = true, bool hkcu = true)
        {
            location = location ?? FakeCad + series + "\\";
            if (hklm) r.Key("HKLM", P(series, product), ("ProductName", productName), ("AcadLocation", location));
            if (hkcu) r.Key("HKCU", P(series, product));
            return r;
        }

        private static CadInstance Find(List<CadInstance> list, string id) =>
            list.Single(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

        private static List<Dictionary<string, object>> Objects(object jsonArray) =>
            ((System.Collections.IEnumerable)jsonArray).Cast<Dictionary<string, object>>().ToList();

        [Fact]
        public void Discovers_All_12_Series_With_Exact_Years_And_Frameworks()
        {
            var reg = new FakeRegistry();
            foreach (var s in Series) AddInstance(reg, s.Key, "ACAD-1001:804", "AutoCAD " + s.Value.Year);
            reg.Key("HKLM", P("R24.3", "ACAD-XYZ:804"));          // non-hex product key: ignored
            reg.Key("HKLM", P("R24.3", "Install"));               // non-product subkey: ignored
            AddInstance(reg, "R19.1", "ACAD-D001:804", "AutoCAD 2014"); // unsupported series: ignored

            List<CadInstance> list = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator);

            Assert.Equal(12, list.Count);
            foreach (var s in Series)
            {
                CadInstance inst = Find(list, s.Key + "/ACAD-1001:804");
                Assert.Equal(s.Value.Year, inst.Year);
                Assert.Equal(s.Value.Target, inst.TargetId);
                Assert.Equal(s.Value.Framework, inst.Framework);
                Assert.Equal(FakeCad + s.Key + "\\acad.exe", inst.ExecutablePath);
                Assert.True(inst.Initialized);
                Assert.True(inst.ExecutableValid);
                Assert.True(inst.Available);
                Assert.Equal("not_installed", inst.Status);
            }
        }

        [Fact]
        public void Multi_Language_Instances_Are_Preserved_And_Hives_Merge_Case_Insensitively()
        {
            var reg = new FakeRegistry();
            AddInstance(reg, "R25.1", "ACAD-9101:804", "AutoCAD 2026 - 简体中文 (Simplified Chinese)", hkcu: false);
            reg.Key("HKCU", P("R25.1", "acad-9101:804"));
            AddInstance(reg, "R25.1", "ACAD-9101:409", "AutoCAD 2026 - English", FakeCad + "AutoCAD 2026 EN");

            List<CadInstance> list = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator);

            Assert.Equal(2, list.Count);
            Assert.Equal(2, list.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(Find(list, "R25.1/ACAD-9101:804").Available);
            Assert.True(Find(list, "R25.1/ACAD-9101:804").InHkcu);
            Assert.Equal(FakeCad + @"AutoCAD 2026 EN\acad.exe", Find(list, "R25.1/ACAD-9101:409").ExecutablePath);
            Assert.All(list, i => Assert.Equal(2026, i.Year));
        }

        [Fact]
        public void Vertical_Products_Are_Recognized_And_Installable()
        {
            var reg = new FakeRegistry();
            AddInstance(reg, "R24.3", "ACAD-7100:804", "AutoCAD Architecture 2024 - 简体中文 (Simplified Chinese)");
            AddInstance(reg, "R24.3", "ACAD-7105:804", "AutoCAD Mechanical 2024 - 简体中文 (Simplified Chinese)");
            AddInstance(reg, "R25.1", "ACAD-9100:804", "Autodesk Civil 3D 2026 - 简体中文 (Simplified Chinese)");
            AddInstance(reg, "R24.3", "ACAD-7104:409", "AutoCAD MEP 2024 - English");

            List<CadInstance> list = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator);

            Assert.Equal(4, list.Count);
            Assert.All(list, i => { Assert.True(i.Available); Assert.Equal("not_installed", i.Status); });
            Assert.Equal("net8.0-windows", Find(list, "R25.1/ACAD-9100:804").TargetId);
            Assert.Contains("Mechanical", Find(list, "R24.3/ACAD-7105:804").ProductName);
        }

        [Fact]
        public void Hklm_Only_Instance_Is_Uninitialized()
        {
            var reg = AddInstance(new FakeRegistry(), "R24.3", "ACAD-7101:804", "AutoCAD 2024", hkcu: false);
            CadInstance inst = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator).Single();
            Assert.Equal("uninitialized", inst.Status);
            Assert.False(inst.Initialized);
            Assert.False(inst.Available);
            Assert.True(inst.ExecutableValid);
            Assert.Equal(CadDiscovery.UninitializedReason, inst.Reason);
        }

        [Fact]
        public void Hkcu_Only_Or_Missing_Executable_Is_Residual()
        {
            var reg = new FakeRegistry();
            AddInstance(reg, "R24.0", "ACAD-4101:804", "AutoCAD 2021", hklm: false);
            AddInstance(reg, "R24.1", "ACAD-5101:804", "AutoCAD 2022", @"D:\Uninstalled\AutoCAD 2022\");
            reg.Key("HKLM", P("R24.2", "ACAD-6101:804"), ("ProductName", "AutoCAD 2023"));
            reg.Key("HKCU", P("R24.2", "ACAD-6101:804"));

            List<CadInstance> list = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator);

            Assert.Equal(3, list.Count);
            Assert.All(list, i =>
            {
                Assert.Equal("residual", i.Status);
                Assert.False(i.Available);
                Assert.False(i.ExecutableValid);
                Assert.False(string.IsNullOrEmpty(i.Reason));
            });
            Assert.False(Find(list, "R24.0/ACAD-4101:804").InHklm);
            Assert.Equal(@"D:\Uninstalled\AutoCAD 2022\acad.exe", Find(list, "R24.1/ACAD-5101:804").ExecutablePath);
            Assert.Null(Find(list, "R24.2/ACAD-6101:804").ExecutablePath);
        }

        [Fact]
        public void Invalid_Payload_Makes_Initialized_Instance_Unavailable()
        {
            var reg = AddInstance(new FakeRegistry(), "R24.3", "ACAD-7101:804", "AutoCAD 2024");
            var payloads = ValidPayloads();
            payloads[0].Valid = false;
            payloads[0].Reason = "Plugin DLL not found: x";
            CadInstance inst = CadDiscovery.Discover(reg, payloads, ExeValidator).Single();
            Assert.True(inst.Initialized);
            Assert.False(inst.Available);
            Assert.Equal("not_installed", inst.Status);
            Assert.Contains("Plugin DLL not found", inst.Reason);
        }

        [Fact]
        public void Existing_Registration_Is_Inspected_On_Disk()
        {
            const string App = @"\Applications\GBTools";
            var reg = new FakeRegistry();
            AddInstance(reg, "R25.1", "ACAD-9101:804", "AutoCAD 2026");
            reg.Key("HKCU", P("R25.1", "ACAD-9101:804") + App,
                ("LOADER", TestPaths.Net8Dll), ("DESCRIPTION", "GBTools 国标标注模板"), ("LOADCTRLS", 2), ("MANAGED", 1));
            AddInstance(reg, "R25.0", "ACAD-8101:804", "AutoCAD 2025");
            reg.Key("HKCU", P("R25.0", "ACAD-8101:804") + App, ("LOADER", TestPaths.Net48Dll), ("LOADCTRLS", 2), ("MANAGED", 1));
            AddInstance(reg, "R24.3", "ACAD-7101:804", "AutoCAD 2024");
            reg.Key("HKCU", P("R24.3", "ACAD-7101:804") + App, ("LOADER", @"Z:\gone\GbtTemplates.AutoCAD.dll"), ("LOADCTRLS", 2), ("MANAGED", 1));

            List<CadInstance> list = CadDiscovery.Discover(reg, ValidPayloads(), ExeValidator);

            CadInstance ok = Find(list, "R25.1/ACAD-9101:804");
            Assert.Equal("registered", ok.Status);
            Assert.True(ok.Registered);
            Assert.True(ok.RegisteredValid);
            Assert.True(ok.RegisteredIsCurrentPayload);
            Assert.Equal(TestPaths.Net8Dll, ok.RegisteredLoader);
            Assert.Equal("GBTools 国标标注模板", ok.RegisteredDescription);
            Assert.Equal(2, ok.RegisteredLoadCtrls);
            Assert.Equal(1, ok.RegisteredManaged);
            Assert.Equal(ManagedPayload.Inspect(TestPaths.Net8Dll, TestPaths.Target("net8.0-windows")).Version, ok.RegisteredVersion);
            Assert.False(string.IsNullOrEmpty(ok.RegisteredVersion));

            CadInstance wrongFramework = Find(list, "R25.0/ACAD-8101:804");
            Assert.Equal("conflict", wrongFramework.Status);
            Assert.False(wrongFramework.RegisteredValid);

            CadInstance missing = Find(list, "R24.3/ACAD-7101:804");
            Assert.Equal("damaged", missing.Status);
            Assert.False(missing.RegisteredValid);
            Assert.Null(missing.RegisteredVersion);
        }

        // ---- Program.RunCli (exact CLI entrypoint) ----

        private static (int Code, string Out, string Err) Run(IReadOnlyRegistry reg, params string[] args)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            int code = Program.RunCli(args, TestPaths.PluginBinDir, reg, ExeValidator, stdout, stderr);
            return (code, stdout.ToString(), stderr.ToString());
        }

        private static Dictionary<string, object> Json(string s) =>
            (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(s.Trim());

        [Fact]
        public void Cli_Info_Inspects_Targets_Without_Registry()
        {
            var r = Run(new ThrowingRegistry(), "info");
            Assert.Equal(0, r.Code);
            var json = Json(r.Out);
            Assert.Equal(true, json["ok"]);
            Assert.Equal("info", json["command"]);
            Assert.Equal(ManagedPayload.InstallerVersion, json["installerVersion"]);
            Assert.Equal(TestPaths.PluginBinDir, json["baseDirectory"]);
            Assert.False(json.ContainsKey("instances"));
            var targets = Objects(json["targets"]);
            Assert.Equal(new[] { "net48", "net8.0-windows" }, targets.Select(t => (string)t["id"]).ToArray());
            Assert.All(targets, t =>
            {
                Assert.Equal(true, t["valid"]);
                Assert.Equal(true, t["exists"]);
                Assert.Equal("GbtTemplates.AutoCAD", t["assemblyName"]);
                Assert.Equal(t["expectedFramework"], t["targetFramework"]);
            });
        }

        [Theory]
        [InlineData("list")]
        [InlineData("status")]
        public void Cli_List_Reports_Targets_And_Instances(string command)
        {
            var reg = AddInstance(new FakeRegistry(), "R25.1", "ACAD-9101:804", "AutoCAD 2026");
            AddInstance(reg, "R24.3", "ACAD-7101:804", "AutoCAD 2024", hkcu: false);
            var r = Run(reg, command);
            Assert.Equal(0, r.Code);
            var json = Json(r.Out);
            Assert.Equal(true, json["ok"]);
            Assert.Equal(command, json["command"]);
            Assert.Equal(2, Objects(json["targets"]).Count);
            var instances = Objects(json["instances"]);
            Assert.Equal(2, instances.Count);
            var cad2026 = instances.Single(i => (string)i["id"] == "R25.1/ACAD-9101:804");
            Assert.Equal(true, cad2026["available"]);
            Assert.Equal("not_installed", cad2026["status"]);
            Assert.Equal(2026, cad2026["year"]);
            Assert.Equal("uninitialized", instances.Single(i => (string)i["id"] == "R24.3/ACAD-7101:804")["status"]);
        }

        [Fact]
        public void Cli_Version_And_Help()
        {
            var v = Run(new ThrowingRegistry(), "--version");
            Assert.Equal(0, v.Code);
            Assert.Equal(ManagedPayload.InstallerVersion, v.Out.Trim());
            Assert.StartsWith("1.0.0", v.Out.Trim());

            var h = Run(new ThrowingRegistry(), "--help");
            Assert.Equal(0, h.Code);
            Assert.Contains("Usage:", h.Out);
            Assert.Contains("info", h.Out);
            Assert.Contains("list", h.Out);
        }

        [Theory]
        [InlineData("--pack")]
        [InlineData("--bogus")]
        [InlineData("install")]
        [InlineData("info", "--pack")]
        public void Cli_Unknown_Options_And_Commands_Exit_2(params string[] args)
        {
            var r = Run(new ThrowingRegistry(), args);
            Assert.Equal(2, r.Code);
            var json = Json(r.Out);
            Assert.Equal(false, json["ok"]);
            Assert.False(string.IsNullOrEmpty((string)json["error"]));
            Assert.False(string.IsNullOrEmpty(r.Err));
        }
    }
}
