using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace GBToolsInstaller
{
    /// <summary>Registry abstraction used by the installer. Paths are full ("HKCU\Software\...").</summary>
    internal interface IRegistryStore : IReadOnlyRegistry
    {
        /// <summary>Values of the key only (no children); null when the key does not exist.</summary>
        RegistryTree ReadProperties(string fullPath);
        /// <summary>Recursive copy of the key; null when the key does not exist.</summary>
        RegistryTree Snapshot(string fullPath);
        /// <summary>Applies one guarded mutation (see <see cref="RegistryGuard"/>).</summary>
        void Step(RegistryOp op);
    }

    internal static class RegPath
    {
        public static void Split(string fullPath, out string hive, out string sub)
        {
            int i = fullPath == null ? -1 : fullPath.IndexOf('\\');
            if (i <= 0 || i == fullPath.Length - 1) throw new ArgumentException("Invalid registry path: " + fullPath);
            hive = fullPath.Substring(0, i).ToUpperInvariant();
            sub = fullPath.Substring(i + 1);
        }

        public static string Parent(string path) { int i = path.LastIndexOf('\\'); return i < 0 ? null : path.Substring(0, i); }
        public static string Leaf(string path) => path.Substring(path.LastIndexOf('\\') + 1);
    }

    /// <summary>Hard write guard shared by every store: only HKCU ...\&lt;Series&gt;\&lt;Product&gt;\Applications[\GBTools[\...]] may change.</summary>
    internal static class RegistryGuard
    {
        public const string Prefix = @"HKCU\Software\Autodesk\AutoCAD\";

        public static void Check(RegistryOp op)
        {
            if (op == null || string.IsNullOrEmpty(op.Path)) throw new InvalidOperationException("Registry write refused: empty operation.");
            string kind = op.Kind;
            if (kind != "create" && kind != "delete" && kind != "set" && kind != "remove")
                throw new InvalidOperationException("Registry write refused: unknown operation '" + kind + "'.");
            if (!op.Path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Registry write refused outside " + Prefix + ": " + op.Path);
            string[] parts = op.Path.Substring(Prefix.Length).Split('\\');
            if (parts.Any(p => p.Length == 0 || p.Trim() == "." || p.Trim() == ".."))
                throw new InvalidOperationException("Registry write refused: malformed path " + op.Path);
            bool isApplications = parts.Length == 3 && Eq(parts[2], "Applications");
            bool inGbTools = parts.Length >= 4 && Eq(parts[2], "Applications") && Eq(parts[3], CadDiscovery.AppKeyName);
            if (!(kind == "create" ? isApplications || inGbTools : inGbTools))
                throw new InvalidOperationException("Registry write refused (" + kind + "): only Applications\\" + CadDiscovery.AppKeyName + " may be modified: " + op.Path);
            if ((kind == "set" || kind == "remove") && op.Name == null)
                throw new InvalidOperationException("Registry write refused: value name missing.");
            if (kind == "set")
            {
                if (op.Value == null) throw new InvalidOperationException("Registry write refused: value missing.");
                op.Value.EnsureSupported();
            }
        }

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Deterministic minimal op list turning <c>before</c> into <c>after</c> (null = key absent).</summary>
    internal static class RegistryDiff
    {
        public static List<RegistryOp> Between(string path, RegistryTree before, RegistryTree after)
        {
            var ops = new List<RegistryOp>();
            Diff(path, before, after, ops);
            return ops;
        }

        private static void Diff(string path, RegistryTree before, RegistryTree after, List<RegistryOp> ops)
        {
            if (after == null)
            {
                if (before != null) ops.Add(new RegistryOp { Kind = "delete", Path = path }); // whole subtree
                return;
            }
            if (before == null) { ops.Add(new RegistryOp { Kind = "create", Path = path }); before = new RegistryTree(); }
            foreach (string name in Sorted(before.Values.Keys))
                if (!after.Values.ContainsKey(name)) ops.Add(new RegistryOp { Kind = "remove", Path = path, Name = name });
            foreach (string name in Sorted(after.Values.Keys))
                if (!before.Values.TryGetValue(name, out RegValue old) || !RegValue.Same(old, after.Values[name]))
                    ops.Add(new RegistryOp { Kind = "set", Path = path, Name = name, Value = after.Values[name]?.Clone() });
            foreach (string child in Sorted(before.Children.Keys))
                if (!after.Children.ContainsKey(child)) ops.Add(new RegistryOp { Kind = "delete", Path = path + "\\" + child });
            foreach (string child in Sorted(after.Children.Keys))
            {
                before.Children.TryGetValue(child, out RegistryTree oldChild);
                Diff(path + "\\" + child, oldChild, after.Children[child] ?? new RegistryTree(), ops);
            }
        }

        private static IEnumerable<string> Sorted(IEnumerable<string> names) => names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Live Windows registry (64-bit view). Every write passes <see cref="RegistryGuard"/> first; HKLM is never written.</summary>
    internal sealed class NativeRegistryStore : IRegistryStore
    {
        private readonly NativeReadOnlyRegistry _ro = new NativeReadOnlyRegistry();

        public string[] GetSubKeyNames(string hive, string subKeyPath) => _ro.GetSubKeyNames(hive, subKeyPath);
        public bool KeyExists(string hive, string subKeyPath) => _ro.KeyExists(hive, subKeyPath);
        public string GetStringValue(string hive, string subKeyPath, string name) => _ro.GetStringValue(hive, subKeyPath, name);
        public int? GetDwordValue(string hive, string subKeyPath, string name) => _ro.GetDwordValue(hive, subKeyPath, name);

        public RegistryTree ReadProperties(string fullPath) => Read(fullPath, false);
        public RegistryTree Snapshot(string fullPath) => Read(fullPath, true);

        public void Step(RegistryOp op)
        {
            RegistryGuard.Check(op);
            RegistryValueKind kind = RegistryValueKind.Unknown;
            object data = op.Kind == "set" ? ToNative(op.Value, out kind) : null; // converted before any write
            RegPath.Split(op.Path, out string hive, out string sub);
            using (RegistryKey root = OpenBase(hive))
            {
                if (op.Kind == "create")
                {
                    using (RegistryKey parent = root.OpenSubKey(RegPath.Parent(sub), true))
                    {
                        if (parent == null) throw new InvalidOperationException("Parent key does not exist: " + RegPath.Parent(op.Path));
                        using (parent.CreateSubKey(RegPath.Leaf(sub))) { }
                    }
                }
                else if (op.Kind == "delete") root.DeleteSubKeyTree(sub, false);
                else
                {
                    using (RegistryKey key = root.OpenSubKey(sub, true))
                    {
                        if (key == null) throw new InvalidOperationException("Key does not exist: " + op.Path);
                        if (op.Kind == "set") key.SetValue(op.Name, data, kind);
                        else key.DeleteValue(op.Name, false);
                    }
                }
            }
        }

        private static RegistryKey OpenBase(string hive)
        {
            RegistryHive h = hive == CadDiscovery.Hklm ? RegistryHive.LocalMachine
                : hive == CadDiscovery.Hkcu ? RegistryHive.CurrentUser
                : throw new ArgumentException("Unsupported hive: " + hive);
            return RegistryKey.OpenBaseKey(h, RegistryView.Registry64);
        }

        private static RegistryTree Read(string fullPath, bool recursive)
        {
            RegPath.Split(fullPath, out string hive, out string sub);
            using (RegistryKey root = OpenBase(hive))
            using (RegistryKey key = root.OpenSubKey(sub, false))
                return key == null ? null : ReadKey(key, recursive);
        }

        private static RegistryTree ReadKey(RegistryKey key, bool recursive)
        {
            var t = new RegistryTree();
            foreach (string name in key.GetValueNames()) // includes "" when the default value is set
                t.Values[name] = FromNative(key.GetValueKind(name), key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), key.Name + " [" + name + "]");
            if (recursive)
                foreach (string child in key.GetSubKeyNames())
                    using (RegistryKey ck = key.OpenSubKey(child, false))
                        if (ck != null) t.Children[child] = ReadKey(ck, true);
            return t;
        }

        private static RegValue FromNative(RegistryValueKind kind, object data, string where)
        {
            switch (kind)
            {
                case RegistryValueKind.String: return RegValue.Sz(data as string ?? "");
                case RegistryValueKind.ExpandString: return RegValue.ExpandSz(data as string ?? "");
                case RegistryValueKind.Binary: return RegValue.Binary(data as byte[]);
                case RegistryValueKind.DWord: return RegValue.DWord(Convert.ToInt32(data));
                case RegistryValueKind.MultiString: return RegValue.MultiSz(data as string[] ?? new string[0]);
                case RegistryValueKind.QWord: return RegValue.QWord(Convert.ToInt64(data));
                case RegistryValueKind.None: return new RegValue { Kind = -1, Bytes = data as byte[] ?? new byte[0] };
                default: throw new InvalidOperationException("Unsupported registry value kind " + kind + " at " + where);
            }
        }

        private static object ToNative(RegValue v, out RegistryValueKind kind)
        {
            v.EnsureSupported();
            switch (v.Kind)
            {
                case 1: kind = RegistryValueKind.String; return v.Text;
                case 2: kind = RegistryValueKind.ExpandString; return v.Text;
                case 3: kind = RegistryValueKind.Binary; return v.Bytes ?? new byte[0];
                case 4: kind = RegistryValueKind.DWord; return unchecked((int)v.Number);
                case 7: kind = RegistryValueKind.MultiString; return v.Strings;
                case 11: kind = RegistryValueKind.QWord; return v.Number;
                default: kind = RegistryValueKind.None; return v.Bytes ?? new byte[0];
            }
        }
    }
}
