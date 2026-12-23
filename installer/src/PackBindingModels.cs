using System.Collections.Generic;
using System.Linq;

namespace GBToolsInstaller
{
    /// <summary>current.json of one pack the installer published to, and what it held before the first takeover.</summary>
    public sealed class PackPointerHistory
    {
        public string PackId { get; set; }
        public bool OriginalExisted { get; set; }
        public string OriginalBytesBase64 { get; set; }
        public string ExpectedBytesBase64 { get; set; }
        /// <summary>Only used inside a pending restore: set before the pointer is written.</summary>
        public bool Applied { get; set; }

        public PackPointerHistory Clone() => (PackPointerHistory)MemberwiseClone();

        internal static List<PackPointerHistory> CloneList(IEnumerable<PackPointerHistory> source) =>
            source == null ? new List<PackPointerHistory>() : source.Select(h => h.Clone()).ToList();
    }

    public sealed class MaterializedFileEntry
    {
        /// <summary>Relative to the materialized dir, '/' separated.</summary>
        public string RelativePath { get; set; }
        public string Sha256 { get; set; }
    }

    /// <summary>What the installer itself wrote into one materialized dir; only this may ever be deleted.</summary>
    public sealed class MaterializedDirRecord
    {
        public string DirectoryPath { get; set; }
        public List<MaterializedFileEntry> Files { get; set; } = new List<MaterializedFileEntry>();

        // Entries are never mutated after capture, so copying the lists is enough.
        internal static List<MaterializedDirRecord> CloneList(IEnumerable<MaterializedDirRecord> source) =>
            source == null ? new List<MaterializedDirRecord>() : source.Where(r => r != null).Select(r => new MaterializedDirRecord
            {
                DirectoryPath = r.DirectoryPath,
                Files = r.Files == null ? new List<MaterializedFileEntry>() : new List<MaterializedFileEntry>(r.Files),
            }).ToList();
    }

    /// <summary>Receipt of the active pack binding. "Original" is the state before the first takeover.</summary>
    public sealed class PackBindingRecord
    {
        public string PackId { get; set; }
        public string PackName { get; set; }
        public string Version { get; set; }
        public string SourceKind { get; set; }
        public string OriginalInputPath { get; set; }
        public string BoundSourceRoot { get; set; }
        public string MaterializedSourceDir { get; set; }
        public List<string> ManagedInstanceIds { get; set; } = new List<string>();
        public bool OriginalSelectionExisted { get; set; }
        public string OriginalSelectionBytesBase64 { get; set; }
        public string ExpectedSelectionBytesBase64 { get; set; }
        public bool OriginalPointerExisted { get; set; }
        public string OriginalPointerBytesBase64 { get; set; }
        public string ExpectedPointerBytesBase64 { get; set; }
        /// <summary>Pointers of packs bound earlier and since replaced by another pack.</summary>
        public List<PackPointerHistory> EarlierPointers { get; set; } = new List<PackPointerHistory>();
        /// <summary>Installer-created source dirs of earlier bindings; removed together with the current one.</summary>
        public List<string> EarlierMaterializedDirs { get; set; } = new List<string>();
        /// <summary>File inventory of the current and earlier dirs; a dir without one is never deleted.</summary>
        public List<MaterializedDirRecord> MaterializedRecords { get; set; } = new List<MaterializedDirRecord>();
        public string LastTransactionId { get; set; }

        public PackBindingRecord Clone()
        {
            var copy = (PackBindingRecord)MemberwiseClone();
            copy.ManagedInstanceIds = new List<string>(ManagedInstanceIds ?? new List<string>());
            copy.EarlierPointers = PackPointerHistory.CloneList(EarlierPointers);
            copy.EarlierMaterializedDirs = new List<string>(EarlierMaterializedDirs ?? new List<string>());
            copy.MaterializedRecords = MaterializedDirRecord.CloneList(MaterializedRecords);
            return copy;
        }
    }

    /// <summary>Recoverable intent of one bind/restore; persisted before every mutation of the user's cache.</summary>
    public sealed class PendingPackChange
    {
        public string Action { get; set; }
        public string PackId { get; set; }
        public string PackName { get; set; }
        public string Version { get; set; }
        public string SourceKind { get; set; }
        public string OriginalInputPath { get; set; }
        public string BoundSourceRoot { get; set; }
        public string MaterializedSourceDir { get; set; }
        public bool MaterializedCreatedByTx { get; set; }
        /// <summary>Identifies our pointer if the process dies between publishing it and recording it.</summary>
        public string ManifestSha256 { get; set; }
        public bool BeforeSelectionExisted { get; set; }
        public string BeforeSelectionBytesBase64 { get; set; }
        public bool AfterSelectionExisted { get; set; }
        public string AfterSelectionBytesBase64 { get; set; }
        public bool BeforePointerExisted { get; set; }
        public string BeforePointerBytesBase64 { get; set; }
        public bool AfterPointerExisted { get; set; }
        public string AfterPointerBytesBase64 { get; set; }
        public bool PointerApplying { get; set; }
        public bool PointerApplied { get; set; }
        public bool SelectionApplying { get; set; }
        public bool SelectionApplied { get; set; }
        public bool OriginalSelectionExistedForRecord { get; set; }
        public string OriginalSelectionBytesBase64ForRecord { get; set; }
        public bool OriginalPointerExistedForRecord { get; set; }
        public string OriginalPointerBytesBase64ForRecord { get; set; }
        public string OriginalPointerPackIdForRecord { get; set; }
        public List<PackPointerHistory> EarlierPointers { get; set; } = new List<PackPointerHistory>();
        public List<string> EarlierMaterializedDirs { get; set; } = new List<string>();
        public List<MaterializedDirRecord> MaterializedRecords { get; set; } = new List<MaterializedDirRecord>();

        /// <summary>The receipt to store once a bind has been applied.</summary>
        public PackBindingRecord ToRecord(string transactionId, IEnumerable<string> managedInstanceIds) => new PackBindingRecord
        {
            PackId = PackId, PackName = PackName, Version = Version, SourceKind = SourceKind,
            OriginalInputPath = OriginalInputPath, BoundSourceRoot = BoundSourceRoot,
            MaterializedSourceDir = MaterializedSourceDir,
            ManagedInstanceIds = managedInstanceIds == null ? new List<string>() : managedInstanceIds.ToList(),
            OriginalSelectionExisted = OriginalSelectionExistedForRecord,
            OriginalSelectionBytesBase64 = OriginalSelectionBytesBase64ForRecord,
            ExpectedSelectionBytesBase64 = AfterSelectionBytesBase64,
            OriginalPointerExisted = OriginalPointerExistedForRecord,
            OriginalPointerBytesBase64 = OriginalPointerBytesBase64ForRecord,
            ExpectedPointerBytesBase64 = AfterPointerBytesBase64,
            EarlierPointers = PackPointerHistory.CloneList(EarlierPointers),
            EarlierMaterializedDirs = new List<string>(EarlierMaterializedDirs ?? new List<string>()),
            MaterializedRecords = MaterializedDirRecord.CloneList(MaterializedRecords),
            LastTransactionId = transactionId,
        };
    }

    public sealed class PackPlanSummary
    {
        public string Action { get; set; }
        public string SourceKind { get; set; }
        public string InputPath { get; set; }
        public string BoundSourceRoot { get; set; }
        public string PackId { get; set; }
        public string PackName { get; set; }
        public string Version { get; set; }
        public string MinPluginVersion { get; set; }
        public bool Allowed { get; set; }
        public string Reason { get; set; }
        public string UserScopeNote { get; set; }

        internal Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                ["action"] = Action, ["sourceKind"] = SourceKind, ["inputPath"] = InputPath,
                ["boundSourceRoot"] = BoundSourceRoot, ["packId"] = PackId, ["packName"] = PackName,
                ["version"] = Version, ["minPluginVersion"] = MinPluginVersion, ["allowed"] = Allowed,
                ["reason"] = Reason, ["userScopeNote"] = UserScopeNote,
            };
        }
    }
}
