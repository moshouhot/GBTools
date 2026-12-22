using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GBToolsInstaller
{
    /// <summary>Strictly read-only registry abstraction (hive is "HKLM" or "HKCU"); injectable for tests.</summary>
    internal interface IReadOnlyRegistry
    {
        string[] GetSubKeyNames(string hive, string subKeyPath);
        bool KeyExists(string hive, string subKeyPath);
        string GetStringValue(string hive, string subKeyPath, string name);
        int? GetDwordValue(string hive, string subKeyPath, string name);
    }

    /// <summary>64-bit registry view, opened read-only. Never writes.</summary>
    internal sealed class NativeReadOnlyRegistry : IReadOnlyRegistry
    {
        private static RegistryKey Open(string hive, string subKeyPath)
        {
            RegistryHive h = hive == CadDiscovery.Hklm ? RegistryHive.LocalMachine
                : hive == CadDiscovery.Hkcu ? RegistryHive.CurrentUser
                : throw new ArgumentException("Unsupported hive: " + hive, nameof(hive));
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(h, RegistryView.Registry64))
                    return root.OpenSubKey(subKeyPath, false);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) { return null; }
        }

        public string[] GetSubKeyNames(string hive, string subKeyPath)
        {
            using (RegistryKey k = Open(hive, subKeyPath)) return k?.GetSubKeyNames() ?? new string[0];
        }

        public bool KeyExists(string hive, string subKeyPath)
        {
            using (RegistryKey k = Open(hive, subKeyPath)) return k != null;
        }

        public string GetStringValue(string hive, string subKeyPath, string name)
        {
            using (RegistryKey k = Open(hive, subKeyPath)) return k?.GetValue(name) as string;
        }

        public int? GetDwordValue(string hive, string subKeyPath, string name)
        {
            using (RegistryKey k = Open(hive, subKeyPath)) return k?.GetValue(name) is int v ? v : (int?)null;
        }
    }

    /// <summary>Discovers AutoCAD instances (standard and vertical products) for the 12 explicit series in payload.json.</summary>
    internal static class CadDiscovery
    {
        public const string Hklm = "HKLM";
        public const string Hkcu = "HKCU";
        public const string AutoCadRoot = @"Software\Autodesk\AutoCAD";
        public const string AppKeyName = "GBTools";
        public const string UninitializedReason = "当前用户尚未启动过此 AutoCAD 实例，请先运行一次 CAD 后再安装。";
        private static readonly Regex ProductKey = new Regex("^ACAD-[0-9A-F]+:[0-9A-F]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<CadInstance> Discover(IReadOnlyRegistry registry, IList<PayloadInfo> payloads, Func<string, bool> exeValidator)
        {
            var result = new List<CadInstance>();
            foreach (TargetSpec target in ManagedPayload.Manifest.Targets)
            {
                PayloadInfo payload = payloads?.FirstOrDefault(p => string.Equals(p.TargetId, target.Id, StringComparison.OrdinalIgnoreCase));
                foreach (KeyValuePair<string, int> release in target.Releases)
                {
                    string seriesPath = AutoCadRoot + "\\" + release.Key;
                    var products = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string hive in new[] { Hklm, Hkcu })
                        foreach (string name in registry.GetSubKeyNames(hive, seriesPath) ?? new string[0])
                            if (ProductKey.IsMatch(name) && !products.ContainsKey(name)) products[name] = name;
                    foreach (string product in products.Values)
                        result.Add(Build(registry, exeValidator, target, payload, release.Key, release.Value, product));
                }
            }
            return result;
        }

        private static CadInstance Build(IReadOnlyRegistry reg, Func<string, bool> exeValidator, TargetSpec target, PayloadInfo payload,
            string series, int year, string product)
        {
            string path = AutoCadRoot + "\\" + series + "\\" + product;
            var inst = new CadInstance
            {
                Id = series + "/" + product, Series = series, Product = product, Year = year,
                TargetId = target.Id, Framework = target.Framework,
                InHklm = reg.KeyExists(Hklm, path), InHkcu = reg.KeyExists(Hkcu, path),
            };
            inst.ProductName = reg.GetStringValue(Hklm, path, "ProductName") ?? reg.GetStringValue(Hkcu, path, "ProductName");
            inst.AcadLocation = reg.GetStringValue(Hklm, path, "AcadLocation") ?? reg.GetStringValue(Hkcu, path, "AcadLocation");
            try
            {
                if (!string.IsNullOrWhiteSpace(inst.AcadLocation))
                    inst.ExecutablePath = Path.Combine(inst.AcadLocation.Trim().TrimEnd('\\', '/'), "acad.exe");
            }
            catch (ArgumentException) { inst.ExecutablePath = null; }
            try { inst.ExecutableValid = inst.ExecutablePath != null && (exeValidator ?? ManagedPayload.IsX64PeExecutable)(inst.ExecutablePath); }
            catch (Exception) { inst.ExecutableValid = false; }
            inst.Initialized = inst.InHklm && inst.InHkcu && inst.ExecutableValid;

            ReadRegistration(reg, inst, target, payload, path);

            if (!inst.InHklm || !inst.ExecutableValid)
            {
                inst.Status = "residual";
                inst.Reason = !inst.InHklm ? "HKLM 中缺少此 AutoCAD 实例的注册信息（残留的用户配置），无法安装。"
                    : inst.ExecutablePath == null ? "注册表中缺少 AcadLocation，无法定位 acad.exe。"
                    : "acad.exe 不存在或不是有效的 x64 可执行文件：" + inst.ExecutablePath;
            }
            else if (!inst.InHkcu)
            {
                inst.Status = "uninitialized";
                inst.Reason = UninitializedReason;
            }
            else
            {
                inst.Available = payload != null && payload.Valid;
                string payloadNote = inst.Available ? null
                    : "安装包中目标 " + target.Id + " 的插件不可用：" + (payload?.Reason ?? "未检查。");
                if (!inst.Registered) { inst.Status = "not_installed"; inst.Reason = payloadNote; }
                else
                {
                    string regNote;
                    if (string.IsNullOrWhiteSpace(inst.RegisteredLoader) || !File.Exists(inst.RegisteredLoader))
                    { inst.Status = "damaged"; regNote = "已注册的 LOADER 文件不存在：" + inst.RegisteredLoader; }
                    else if (!inst.RegisteredValid)
                    { inst.Status = "conflict"; regNote = "Applications\\GBTools 指向非 GBTools 插件或框架不匹配：" + inst.RegisteredLoader; }
                    else if (inst.RegisteredManaged != 1)
                    { inst.Status = "damaged"; regNote = "Applications\\GBTools 的 MANAGED 值异常。"; }
                    else
                    { inst.Status = "registered"; regNote = null; }
                    inst.Reason = regNote == null ? payloadNote : payloadNote == null ? regNote : regNote + " " + payloadNote;
                }
            }
            return inst;
        }

        private static void ReadRegistration(IReadOnlyRegistry reg, CadInstance inst, TargetSpec target, PayloadInfo payload, string productPath)
        {
            string appPath = productPath + @"\Applications\" + AppKeyName;
            if (!reg.KeyExists(Hkcu, appPath)) return;
            inst.Registered = true;
            inst.RegisteredLoader = reg.GetStringValue(Hkcu, appPath, "LOADER");
            inst.RegisteredDescription = reg.GetStringValue(Hkcu, appPath, "DESCRIPTION");
            inst.RegisteredLoadCtrls = reg.GetDwordValue(Hkcu, appPath, "LOADCTRLS");
            inst.RegisteredManaged = reg.GetDwordValue(Hkcu, appPath, "MANAGED");
            if (string.IsNullOrWhiteSpace(inst.RegisteredLoader)) return;
            PayloadInfo live = ManagedPayload.Inspect(inst.RegisteredLoader, target);
            inst.RegisteredVersion = live.Version;
            inst.RegisteredValid = live.Valid;
            inst.RegisteredIsCurrentPayload = payload != null && SamePath(inst.RegisteredLoader, payload.Path);
        }

        private static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }
    }
}
