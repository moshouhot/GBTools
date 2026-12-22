using System;
using System.IO;

namespace GBToolsInstaller
{
    /// <summary>Seeds an isolated demo registry (&lt;demoDir&gt;\registry.json) via <see cref="FileRegistryStore"/>.
    /// Zero Windows registry calls; never creates plugin DLLs (demo mode still inspects the real DLLs next to the EXE).</summary>
    internal static class DemoEnvironment
    {
        public const string DemoCadRoot = @"C:\DemoCAD\";
        public const string ConflictInstanceId = "R24.2/ACAD-6101:804";

        private static readonly (string Id, string Name, string Folder, bool Hkcu)[] Instances =
        {
            ("R22.0/ACAD-1001:804", "AutoCAD 2018 - 简体中文 (Simplified Chinese)", "AutoCAD 2018", true),
            ("R24.3/ACAD-7101:804", "AutoCAD 2024 - 简体中文 (Simplified Chinese)", "AutoCAD 2024", true),
            ("R25.1/ACAD-9101:804", "AutoCAD 2026 - 简体中文 (Simplified Chinese)", "AutoCAD 2026", true),
            ("R25.1/ACAD-9101:409", "AutoCAD 2026 - English", "AutoCAD 2026 EN", true),
            ("R24.3/ACAD-7104:804", "AutoCAD Architecture 2024 - 简体中文", "AutoCAD Architecture 2024", true),
            ("R25.0/ACAD-8101:804", "AutoCAD 2025 - 简体中文 (Simplified Chinese)", "AutoCAD 2025", false), // uninitialized: HKLM only
            (ConflictInstanceId, "AutoCAD 2023 - 简体中文 (Simplified Chinese)", "AutoCAD 2023", true),
        };

        public static int InstanceCount => Instances.Length;

        /// <summary>Synthetic acad.exe paths under C:\DemoCAD\ are accepted; anything else must be a real x64 PE executable.</summary>
        public static bool IsDemoExecutable(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.StartsWith(DemoCadRoot, StringComparison.OrdinalIgnoreCase) && path.EndsWith(@"\acad.exe", StringComparison.OrdinalIgnoreCase)) return true;
            return ManagedPayload.IsX64PeExecutable(path);
        }

        public static string ProductPath(string hive, string id) => hive + "\\" + CadDiscovery.AutoCadRoot + "\\" + id.Replace('/', '\\');

        /// <summary>The pre-existing, unreceipted Applications\GBTools tree of the conflict instance (all value kinds + a subkey).</summary>
        public static RegistryTree LegacyConflictTree()
        {
            var t = new RegistryTree();
            t.Values["LOADER"] = RegValue.ExpandSz(@"%CAD_ROOT%\Legacy.dll");
            t.Values["DESCRIPTION"] = RegValue.Sz("Legacy");
            t.Values["LOADCTRLS"] = RegValue.DWord(2);
            t.Values["MANAGED"] = RegValue.DWord(1);
            t.Values[""] = RegValue.Sz("legacy-default");
            t.Values["Timestamp"] = RegValue.QWord(0x0123456789ABCDEFL);
            t.Values["RawBytes"] = RegValue.Binary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01 });
            t.Values["Tags"] = RegValue.MultiSz("legacy", "", "gb");
            var settings = new RegistryTree();
            settings.Values["Mode"] = RegValue.Sz("legacy");
            t.Children["Settings"] = settings;
            return t;
        }

        /// <summary>Creates the demo registry. Refuses (InvalidOperationException) when registry/state/pending files already exist.</summary>
        public static string Seed(string demoDir)
        {
            if (string.IsNullOrWhiteSpace(demoDir)) throw new ArgumentException("A demo directory is required.", nameof(demoDir));
            string dir = Path.GetFullPath(demoDir);
            foreach (string name in new[] { "registry.json", "state.json", "pending.json" })
                if (File.Exists(Path.Combine(dir, name)))
                    throw new InvalidOperationException("Demo directory is already initialized (" + name + " exists); refusing to overwrite: " + dir);
            Directory.CreateDirectory(dir);

            var store = new FileRegistryStore(dir);
            foreach (var i in Instances)
            {
                store.Seed(ProductPath(CadDiscovery.Hklm, i.Id),
                    ("ProductName", RegValue.Sz(i.Name)), ("AcadLocation", RegValue.Sz(DemoCadRoot + i.Folder)));
                if (i.Hkcu) store.Seed(ProductPath(CadDiscovery.Hkcu, i.Id), ("ProductName", RegValue.Sz(i.Name)));
            }
            store.SeedTree(InstallerService.AppKeyPath(ConflictInstanceId.Split('/')[0], ConflictInstanceId.Split('/')[1]), LegacyConflictTree());
            return store.FilePath;
        }
    }
}
