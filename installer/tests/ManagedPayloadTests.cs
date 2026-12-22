using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace GBToolsInstaller.Tests
{
    internal static class TestPaths
    {
        public static string RepoRoot
        {
            get
            {
                var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GBTools.sln"))) dir = dir.Parent;
                if (dir == null) throw new InvalidOperationException("GBTools.sln not found above " + AppDomain.CurrentDomain.BaseDirectory);
                return dir.FullName;
            }
        }

        /// <summary>Folder containing net48/ and net8.0-windows/ plugin builds (same layout as the installer EXE directory).</summary>
        public static string PluginBinDir => Path.Combine(RepoRoot, "src", "GbtTemplates", "bin", "AutoCAD");
        public static string Net48Dll => Path.Combine(PluginBinDir, "net48", "GbtTemplates.AutoCAD.dll");
        public static string Net8Dll => Path.Combine(PluginBinDir, "net8.0-windows", "GbtTemplates.AutoCAD.dll");

        public static TargetSpec Target(string id) => ManagedPayload.Manifest.Targets.Single(t => t.Id == id);
    }

    public class ManagedPayloadTests
    {
        [Fact]
        public void Manifest_Maps_All_12_Series_To_Exact_Years_And_Targets()
        {
            var expected = new Dictionary<string, (int Year, string Target)>
            {
                ["R20.0"] = (2015, "net48"), ["R20.1"] = (2016, "net48"), ["R21.0"] = (2017, "net48"), ["R22.0"] = (2018, "net48"),
                ["R23.0"] = (2019, "net48"), ["R23.1"] = (2020, "net48"), ["R24.0"] = (2021, "net48"), ["R24.1"] = (2022, "net48"),
                ["R24.2"] = (2023, "net48"), ["R24.3"] = (2024, "net48"), ["R25.0"] = (2025, "net8.0-windows"), ["R25.1"] = (2026, "net8.0-windows"),
            };
            var actual = ManagedPayload.Manifest.Targets
                .SelectMany(t => t.Releases.Select(r => new { Series = r.Key, Year = r.Value, Target = t.Id }))
                .ToList();
            Assert.Equal(12, actual.Count);
            foreach (var a in actual)
            {
                Assert.True(expected.ContainsKey(a.Series), "Unexpected series " + a.Series);
                Assert.Equal(expected[a.Series].Year, a.Year);
                Assert.Equal(expected[a.Series].Target, a.Target);
            }
            Assert.Equal(".NETFramework,Version=v4.8", TestPaths.Target("net48").Framework);
            Assert.Equal(".NETCoreApp,Version=v8.0", TestPaths.Target("net8.0-windows").Framework);
            Assert.Equal("net48/GbtTemplates.AutoCAD.dll", TestPaths.Target("net48").Artifact);
            Assert.Equal("net8.0-windows/GbtTemplates.AutoCAD.dll", TestPaths.Target("net8.0-windows").Artifact);
        }

        [Fact]
        public void Real_Net48_Dll_Passes_Net48_Target()
        {
            PayloadInfo info = ManagedPayload.Inspect(TestPaths.Net48Dll, TestPaths.Target("net48"));
            Assert.True(info.Valid, info.Reason);
            Assert.True(info.Exists);
            Assert.Equal("GbtTemplates.AutoCAD", info.AssemblyName);
            Assert.False(string.IsNullOrEmpty(info.Version));
            Assert.Equal(4, info.Version.Split('.').Length);
            Assert.Equal(".NETFramework,Version=v4.8", info.TargetFramework);
            Assert.Null(info.Reason);
        }

        [Fact]
        public void Real_Net8_Dll_Passes_Net8_Target()
        {
            PayloadInfo info = ManagedPayload.Inspect(TestPaths.Net8Dll, TestPaths.Target("net8.0-windows"));
            Assert.True(info.Valid, info.Reason);
            Assert.Equal("GbtTemplates.AutoCAD", info.AssemblyName);
            Assert.False(string.IsNullOrEmpty(info.Version));
            Assert.Equal(".NETCoreApp,Version=v8.0", info.TargetFramework);
        }

        [Fact]
        public void Swapped_Frameworks_Are_Rejected()
        {
            PayloadInfo a = ManagedPayload.Inspect(TestPaths.Net48Dll, TestPaths.Target("net8.0-windows"));
            Assert.False(a.Valid);
            Assert.Contains("framework mismatch", a.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(".NETFramework,Version=v4.8", a.Reason);
            Assert.Contains(".NETCoreApp,Version=v8.0", a.Reason);

            PayloadInfo b = ManagedPayload.Inspect(TestPaths.Net8Dll, TestPaths.Target("net48"));
            Assert.False(b.Valid);
            Assert.Contains("framework mismatch", b.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Missing_Dll_Is_Rejected()
        {
            string path = Path.Combine(Path.GetTempPath(), "gbtools-missing-" + Guid.NewGuid().ToString("N"), "GbtTemplates.AutoCAD.dll");
            PayloadInfo info = ManagedPayload.Inspect(path, TestPaths.Target("net48"));
            Assert.False(info.Exists);
            Assert.False(info.Valid);
            Assert.Contains("not found", info.Reason);
        }

        [Fact]
        public void Native_Dll_Is_Rejected()
        {
            PayloadInfo info = ManagedPayload.Inspect(Path.Combine(Environment.SystemDirectory, "kernel32.dll"), TestPaths.Target("net48"));
            Assert.True(info.Exists);
            Assert.False(info.Valid);
            Assert.Contains("managed", info.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Corrupt_And_Truncated_Files_Are_Rejected_Safely()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gbtools-corrupt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string garbage = Path.Combine(dir, "garbage.dll");
                File.WriteAllBytes(garbage, new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02 });
                PayloadInfo g = ManagedPayload.Inspect(garbage, TestPaths.Target("net48"));
                Assert.False(g.Valid);
                Assert.NotNull(g.Reason);

                byte[] real = File.ReadAllBytes(TestPaths.Net48Dll);
                foreach (int len in new[] { 0, 0x40, 0x200, real.Length / 2 })
                {
                    string truncated = Path.Combine(dir, "truncated-" + len + ".dll");
                    File.WriteAllBytes(truncated, real.Take(len).ToArray());
                    PayloadInfo t = ManagedPayload.Inspect(truncated, TestPaths.Target("net48"));
                    Assert.False(t.Valid, "Truncated length " + len + " should be rejected");
                    Assert.False(string.IsNullOrEmpty(t.Reason));
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void Inventory_Inspects_Both_Targets_Relative_To_BaseDir()
        {
            List<PayloadInfo> list = ManagedPayload.Inventory(TestPaths.PluginBinDir);
            Assert.Equal(new[] { "net48", "net8.0-windows" }, list.Select(p => p.TargetId).ToArray());
            Assert.All(list, p => Assert.True(p.Valid, p.Reason));
        }

        [Fact]
        public void IsX64PeExecutable_Accepts_Exe_And_Rejects_Dll()
        {
            Assert.True(ManagedPayload.IsX64PeExecutable(Path.Combine(Environment.SystemDirectory, "cmd.exe")));
            Assert.False(ManagedPayload.IsX64PeExecutable(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));
            Assert.False(ManagedPayload.IsX64PeExecutable(TestPaths.Net48Dll));
            Assert.False(ManagedPayload.IsX64PeExecutable(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe")));
        }
    }
}
