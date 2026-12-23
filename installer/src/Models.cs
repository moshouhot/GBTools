using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Web.Script.Serialization;

[assembly: InternalsVisibleTo("GBToolsInstaller.Tests")]

namespace GBToolsInstaller
{
    /// <summary>Embedded payload.json root (deserialized by JavaScriptSerializer; property names are case-insensitive).</summary>
    public sealed class PayloadManifest
    {
        public List<TargetSpec> Targets { get; set; }
    }

    /// <summary>One plugin build target and the AutoCAD release series (e.g. "R24.3" -> 2024) it serves.</summary>
    public sealed class TargetSpec
    {
        public string Id { get; set; }
        public string Artifact { get; set; }
        public string Framework { get; set; }
        public Dictionary<string, int> Releases { get; set; }
    }

    /// <summary>Read-only inspection result for one plugin DLL on disk.</summary>
    public sealed class PayloadInfo
    {
        public string TargetId { get; set; }
        public string Path { get; set; }
        public bool Exists { get; set; }
        public bool Valid { get; set; }
        public string AssemblyName { get; set; }
        public string Version { get; set; }
        public string TargetFramework { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>One discovered AutoCAD product instance (Series/Product), merged across HKLM and HKCU.</summary>
    public sealed class CadInstance
    {
        public string Id { get; set; }
        public string Series { get; set; }
        public string Product { get; set; }
        public int Year { get; set; }
        public string TargetId { get; set; }
        public string Framework { get; set; }
        public string ProductName { get; set; }
        public string AcadLocation { get; set; }
        public string ExecutablePath { get; set; }
        public bool InHklm { get; set; }
        public bool InHkcu { get; set; }
        public bool Initialized { get; set; }
        public bool ExecutableValid { get; set; }
        public bool Available { get; set; }
        /// <summary>not_installed | registered | damaged | conflict | uninitialized | residual</summary>
        public string Status { get; set; }
        public string Reason { get; set; }
        public bool Registered { get; set; }
        public string RegisteredLoader { get; set; }
        public string RegisteredDescription { get; set; }
        public string RegisteredVersion { get; set; }
        public int? RegisteredManaged { get; set; }
        public int? RegisteredLoadCtrls { get; set; }
        public bool RegisteredValid { get; set; }
        public bool RegisteredIsCurrentPayload { get; set; }
        public bool HasReceipt { get; set; }
        public string ReceiptVersion { get; set; }
        public string PayloadPath { get; set; }
        public string PayloadVersion { get; set; }

        internal Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                ["id"] = Id, ["series"] = Series, ["product"] = Product, ["year"] = Year,
                ["targetId"] = TargetId, ["framework"] = Framework, ["productName"] = ProductName,
                ["acadLocation"] = AcadLocation, ["executablePath"] = ExecutablePath,
                ["inHklm"] = InHklm, ["inHkcu"] = InHkcu, ["initialized"] = Initialized,
                ["executableValid"] = ExecutableValid, ["available"] = Available,
                ["status"] = Status, ["reason"] = Reason, ["registered"] = Registered,
                ["registeredLoader"] = RegisteredLoader, ["registeredDescription"] = RegisteredDescription,
                ["registeredVersion"] = RegisteredVersion, ["registeredManaged"] = RegisteredManaged,
                ["registeredLoadCtrls"] = RegisteredLoadCtrls, ["registeredValid"] = RegisteredValid,
                ["registeredIsCurrentPayload"] = RegisteredIsCurrentPayload,
                ["hasReceipt"] = HasReceipt, ["receiptVersion"] = ReceiptVersion,
                ["payloadPath"] = PayloadPath, ["payloadVersion"] = PayloadVersion,
            };
        }
    }

    /// <summary>One registry value. Kind mirrors RegistryValueKind (1 Sz, 2 ExpandSz, 3 Binary, 4 DWord, 7 MultiSz, 11 QWord, -1 None).</summary>
    public sealed class RegValue
    {
        public int Kind { get; set; }
        public string Text { get; set; }
        public long Number { get; set; }
        public string[] Strings { get; set; }
        public string BytesBase64 { get; set; }

        [ScriptIgnore]
        public byte[] Bytes
        {
            get { return BytesBase64 == null ? null : Convert.FromBase64String(BytesBase64); }
            set { BytesBase64 = value == null ? null : Convert.ToBase64String(value); }
        }

        public static RegValue Sz(string s) => new RegValue { Kind = 1, Text = s };
        public static RegValue ExpandSz(string s) => new RegValue { Kind = 2, Text = s };
        public static RegValue Binary(byte[] b) => new RegValue { Kind = 3, Bytes = b ?? new byte[0] };
        public static RegValue DWord(int n) => new RegValue { Kind = 4, Number = n };
        public static RegValue MultiSz(params string[] s) => new RegValue { Kind = 7, Strings = s ?? new string[0] };
        public static RegValue QWord(long n) => new RegValue { Kind = 11, Number = n };

        public RegValue Clone() => new RegValue
        {
            Kind = Kind, Text = Text, Number = Number, BytesBase64 = BytesBase64,
            Strings = Strings == null ? null : (string[])Strings.Clone(),
        };

        /// <summary>Throws InvalidOperationException for kinds/shapes that cannot be written faithfully (incl. 0/Unknown).</summary>
        public void EnsureSupported()
        {
            switch (Kind)
            {
                case 1: case 2: if (Text == null) throw new InvalidOperationException("String value without text."); return;
                case 7: if (Strings == null || Strings.Any(s => s == null)) throw new InvalidOperationException("MultiString value without strings."); return;
                case 3: case 4: case 11: case -1: return;
                default: throw new InvalidOperationException("Unsupported registry value kind: " + Kind);
            }
        }

        public static bool Same(RegValue a, RegValue b)
        {
            if (a == null || b == null) return a == b;
            return a.Kind == b.Kind && string.Equals(a.Text, b.Text, StringComparison.Ordinal) && a.Number == b.Number
                && (a.BytesBase64 ?? "") == (b.BytesBase64 ?? "")
                && (a.Strings ?? new string[0]).SequenceEqual(b.Strings ?? new string[0], StringComparer.Ordinal);
        }
    }

    /// <summary>Recursive key snapshot. Value names ("" = default value) and subkey names are case-insensitive.</summary>
    public sealed class RegistryTree
    {
        private Dictionary<string, RegValue> _values = new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, RegistryTree> _children = new Dictionary<string, RegistryTree>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, RegValue> Values
        {
            get { return _values; }
            set { _values = new Dictionary<string, RegValue>(value ?? new Dictionary<string, RegValue>(), StringComparer.OrdinalIgnoreCase); }
        }

        public Dictionary<string, RegistryTree> Children
        {
            get { return _children; }
            set { _children = new Dictionary<string, RegistryTree>(value ?? new Dictionary<string, RegistryTree>(), StringComparer.OrdinalIgnoreCase); }
        }

        [ScriptIgnore] public bool IsEmpty => _values.Count == 0 && _children.Count == 0;

        public RegistryTree Clone()
        {
            var t = new RegistryTree();
            foreach (var v in _values) t._values[v.Key] = v.Value?.Clone();
            foreach (var c in _children) t._children[c.Key] = c.Value?.Clone() ?? new RegistryTree();
            return t;
        }

        public static bool Same(RegistryTree a, RegistryTree b)
        {
            if (a == null || b == null) return a == b;
            if (a._values.Count != b._values.Count || a._children.Count != b._children.Count) return false;
            foreach (var v in a._values)
                if (!b._values.TryGetValue(v.Key, out RegValue other) || !RegValue.Same(v.Value, other)) return false;
            foreach (var c in a._children)
                if (!b._children.TryGetValue(c.Key, out RegistryTree other) || !Same(c.Value ?? new RegistryTree(), other ?? new RegistryTree())) return false;
            return true;
        }
    }

    /// <summary>One primitive registry mutation. Kind: create | delete | set | remove. Path: "HKCU\...".</summary>
    public sealed class RegistryOp
    {
        public string Kind { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public RegValue Value { get; set; }
        public override string ToString() => Kind + " " + Path + (Name == null ? "" : " [" + Name + "]");
    }

    /// <summary>Receipt for one instance. Original = pre-first-install tree (null: key absent); Expected = exact tree GBTools last wrote.</summary>
    public sealed class InstallRecord
    {
        public string InstanceId { get; set; }
        public string RegistryPath { get; set; }
        public RegistryTree Original { get; set; }
        public RegistryTree Expected { get; set; }
        public string InstalledVersion { get; set; }
        /// <summary>Informational only: the Applications parent is never deleted, only Applications\GBTools.</summary>
        public bool ParentApplicationsCreated { get; set; }
    }

    public sealed class InstallerStateData
    {
        private Dictionary<string, InstallRecord> _records = new Dictionary<string, InstallRecord>(StringComparer.OrdinalIgnoreCase);
        public string LastTransactionId { get; set; }
        public Dictionary<string, InstallRecord> Records
        {
            get { return _records; }
            set { _records = new Dictionary<string, InstallRecord>(value ?? new Dictionary<string, InstallRecord>(), StringComparer.OrdinalIgnoreCase); }
        }
        /// <summary>Absent in v1.4 state.json, and null while the installer binds no pack.</summary>
        public PackBindingRecord PackBinding { get; set; }
    }

    public sealed class PendingTargetEntry
    {
        public string InstanceId { get; set; }
        public string RegistryPath { get; set; }
        /// <summary>create | update | replace | uninstall</summary>
        public string Action { get; set; }
        public RegistryTree Before { get; set; }
        public RegistryTree After { get; set; }
        public RegistryTree OriginalForRecord { get; set; }
        public string InstalledVersion { get; set; }
        public bool ParentCreated { get; set; }
        public bool Applied { get; set; }
    }

    public sealed class PendingTransaction
    {
        public string TransactionId { get; set; }
        /// <summary>install | uninstall</summary>
        public string Command { get; set; }
        public DateTime StartedUtc { get; set; }
        public List<PendingTargetEntry> Targets { get; set; } = new List<PendingTargetEntry>();
        public PendingPackChange PackChange { get; set; }
    }

    public sealed class PlanTarget
    {
        public string InstanceId { get; set; }
        public string RegistryPath { get; set; }
        public string Status { get; set; }
        /// <summary>create | update | replace | uninstall | rollback | keep | none | refuse</summary>
        public string Action { get; set; }
        public bool Allowed { get; set; }
        public string Reason { get; set; }
        public string TargetId { get; set; }
        public string Loader { get; set; }
        public string PayloadVersion { get; set; }
        public string RegisteredVersion { get; set; }
    }

    public sealed class OperationPlan
    {
        public string Command { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }
        public bool RecoveryRequired { get; set; }
        public List<PlanTarget> Targets { get; set; } = new List<PlanTarget>();
        public PackPlanSummary Pack { get; set; }
    }

    public sealed class OperationResult
    {
        public string Command { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string TransactionId { get; set; }
        public bool RolledBack { get; set; }
        public bool RecoveryRequired { get; set; }
        public List<PlanTarget> Targets { get; set; } = new List<PlanTarget>();
        public PackPlanSummary Pack { get; set; }
    }
}
