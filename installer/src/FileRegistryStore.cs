using System;
using System.IO;

namespace GBToolsInstaller
{
    /// <summary>Isolated demo/test registry persisted atomically to &lt;demoDir&gt;\registry.json. Zero Microsoft.Win32.Registry calls.</summary>
    internal sealed class FileRegistryStore : IRegistryStore
    {
        private RegistryTree _root;

        public FileRegistryStore(string demoDir)
        {
            FilePath = Path.Combine(Path.GetFullPath(demoDir), "registry.json");
            _root = File.Exists(FilePath) ? InstallerState.ReadJson<RegistryTree>(FilePath) : new RegistryTree();
            foreach (string hive in new[] { CadDiscovery.Hklm, CadDiscovery.Hkcu })
                if (!_root.Children.ContainsKey(hive) || _root.Children[hive] == null) _root.Children[hive] = new RegistryTree();
        }

        public string FilePath { get; }
        /// <summary>Number of successfully applied (and persisted) <see cref="Step"/> calls.</summary>
        public int WriteCount { get; private set; }
        /// <summary>Test hook: when it returns true the op fails with IOException before anything changes.</summary>
        internal Func<RegistryOp, bool> FailPredicate { get; set; }

        public string[] GetSubKeyNames(string hive, string subKeyPath)
        {
            RegistryTree k = Find(hive + "\\" + subKeyPath);
            return k == null ? new string[0] : new System.Collections.Generic.List<string>(k.Children.Keys).ToArray();
        }

        public bool KeyExists(string hive, string subKeyPath) => Find(hive + "\\" + subKeyPath) != null;

        public string GetStringValue(string hive, string subKeyPath, string name)
        {
            RegValue v = Value(hive, subKeyPath, name);
            return v != null && (v.Kind == 1 || v.Kind == 2) ? v.Text : null;
        }

        public int? GetDwordValue(string hive, string subKeyPath, string name)
        {
            RegValue v = Value(hive, subKeyPath, name);
            return v != null && v.Kind == 4 ? unchecked((int)v.Number) : (int?)null;
        }

        public RegistryTree ReadProperties(string fullPath)
        {
            RegistryTree k = Find(fullPath);
            if (k == null) return null;
            var t = new RegistryTree();
            foreach (var v in k.Values) t.Values[v.Key] = v.Value?.Clone();
            return t;
        }

        public RegistryTree Snapshot(string fullPath) => Find(fullPath)?.Clone();

        public void Step(RegistryOp op)
        {
            RegistryGuard.Check(op);
            if (FailPredicate != null && FailPredicate(op)) throw new IOException("Simulated registry write failure");
            RegistryTree backup = _root.Clone();
            try
            {
                Apply(op);
                Save();
                WriteCount++;
            }
            catch
            {
                _root = backup;
                throw;
            }
        }

        private void Apply(RegistryOp op)
        {
            string parentPath = RegPath.Parent(op.Path), leaf = RegPath.Leaf(op.Path);
            if (op.Kind == "create")
            {
                RegistryTree parent = Find(parentPath) ?? throw new InvalidOperationException("Parent key does not exist: " + parentPath);
                if (!parent.Children.ContainsKey(leaf)) parent.Children[leaf] = new RegistryTree();
            }
            else if (op.Kind == "delete") Find(parentPath)?.Children.Remove(leaf);
            else
            {
                RegistryTree key = Find(op.Path) ?? throw new InvalidOperationException("Key does not exist: " + op.Path);
                if (op.Kind == "set") key.Values[op.Name] = op.Value.Clone();
                else key.Values.Remove(op.Name);
            }
        }

        /// <summary>Test setup only: creates the key (and ancestors) and sets values, bypassing the guard.</summary>
        internal void Seed(string fullPath, params (string Name, RegValue Value)[] values)
        {
            RegistryTree node = _root;
            foreach (string seg in fullPath.Split('\\'))
            {
                if (!node.Children.TryGetValue(seg, out RegistryTree next) || next == null) node.Children[seg] = next = new RegistryTree();
                node = next;
            }
            foreach (var v in values) node.Values[v.Name] = v.Value.Clone();
            Save();
        }

        /// <summary>Test setup only: replaces the subtree at <paramref name="fullPath"/>, bypassing the guard.</summary>
        internal void SeedTree(string fullPath, RegistryTree tree)
        {
            Seed(RegPath.Parent(fullPath));
            Find(RegPath.Parent(fullPath)).Children[RegPath.Leaf(fullPath)] = tree.Clone();
            Save();
        }

        private RegValue Value(string hive, string subKeyPath, string name)
        {
            RegistryTree k = Find(hive + "\\" + subKeyPath);
            return k != null && name != null && k.Values.TryGetValue(name, out RegValue v) ? v : null;
        }

        private RegistryTree Find(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            RegistryTree node = _root;
            foreach (string seg in fullPath.Split('\\'))
                if (!node.Children.TryGetValue(seg, out node) || node == null) return null;
            return node;
        }

        private void Save() => InstallerState.AtomicWriteText(FilePath, InstallerState.Serializer().Serialize(_root));
    }
}
