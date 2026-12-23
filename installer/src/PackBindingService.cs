using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using GbtTemplates;

namespace GBToolsInstaller
{
    /// <summary>
    /// V15-S3i: binds a standard pack into one explicit cache root and undoes it byte for byte. Works only on the
    /// roots it was given (never GbtPackRuntime.Default) and fails closed on corrupt or externally changed files.
    /// </summary>
    internal sealed class PackBindingService
    {
        private const string BindAction = "bind";
        private const string RestoreAction = "restore";
        private const string ArchiveKind = "archive";
        private const string UserScopeNote = "标准包设置按 Windows 用户生效：当前用户下所有受管 CAD 实例都会使用同一标准包。";
        private const string SelectionDrift = "selection.json 在安装器绑定后已被修改（可能是手动切换了标准包），保留现状未覆盖。";

        private readonly string _cacheRoot;
        private readonly string _sourceRoot;
        private readonly TimeSpan _timeout;
        private readonly Func<string, string, byte[]> _reader;
        private readonly List<string> _diagnostics = new List<string>();

        public PackBindingService(string packCacheRoot, string packSourceRoot, TimeSpan? syncTimeout = null,
            Func<string, string, byte[]> sourceFileReaderOverride = null)
        {
            if (string.IsNullOrWhiteSpace(packCacheRoot)) throw new ArgumentException("缓存目录不能为空。", nameof(packCacheRoot));
            if (string.IsNullOrWhiteSpace(packSourceRoot)) throw new ArgumentException("标准包源目录不能为空。", nameof(packSourceRoot));
            _cacheRoot = Path.GetFullPath(packCacheRoot);
            _sourceRoot = Path.GetFullPath(packSourceRoot);
            _timeout = syncTimeout ?? TimeSpan.FromSeconds(30);
            _reader = sourceFileReaderOverride;
        }

        // ------------------------------------------------------------------ plan / prepare (read-only)

        public PackPlanSummary PlanBind(string inputPath, Version effectivePluginVersion, PackBindingRecord existingReceipt)
        {
            PendingPackChange change;
            GbtPackManifest manifest;
            string error;
            bool ok = TryBuildBind(inputPath, effectivePluginVersion, existingReceipt, out change, out manifest, out error);
            var plan = new PackPlanSummary
            {
                Action = BindAction, InputPath = inputPath, Allowed = ok, Reason = error, UserScopeNote = UserScopeNote,
            };
            if (!ok) return plan;
            plan.SourceKind = change.SourceKind;
            // A not-yet-created archive dir has a random name: show its parent.
            plan.BoundSourceRoot = change.SourceKind == ArchiveKind && !Directory.Exists(change.BoundSourceRoot)
                ? Path.GetDirectoryName(change.BoundSourceRoot) : change.BoundSourceRoot;
            plan.PackId = change.PackId;
            plan.PackName = change.PackName;
            plan.Version = change.Version;
            plan.MinPluginVersion = manifest.MinPluginVersion?.ToString();
            return plan;
        }

        public bool PrepareBindChange(string inputPath, Version effectivePluginVersion, PackBindingRecord existingReceipt,
            out PendingPackChange change, out string error)
        {
            GbtPackManifest manifest;
            return TryBuildBind(inputPath, effectivePluginVersion, existingReceipt, out change, out manifest, out error);
        }

        private bool TryBuildBind(string inputPath, Version pluginVersion, PackBindingRecord receipt,
            out PendingPackChange change, out GbtPackManifest manifest, out string error)
        {
            change = null;
            manifest = null;
            if (pluginVersion == null) { error = "缺少插件版本。"; return false; }

            Tuple<GbtPackSourceInspection, string> inspected;
            if (!TryBounded(() =>
            {
                GbtPackSourceInspection i;
                string e;
                GbtPackSource.TryInspect(inputPath, pluginVersion, out i, out e);
                return Tuple.Create(i, e);
            }, out inspected, out error)) return false;
            GbtPackSourceInspection found = inspected.Item1;
            if (found == null) { error = inspected.Item2; return false; }
            if (found.UndeclaredFiles.Count > 0)
            {
                error = "标准包源目录包含未在 manifest.json 中声明的文件：" + string.Join(", ", found.UndeclaredFiles);
                return false;
            }
            manifest = found.Manifest;

            bool archive = found.Kind == GbtPackSourceKind.Archive;
            if (!archive && (Overlaps(found.NormalizedPath, _cacheRoot) || Overlaps(found.NormalizedPath, _sourceRoot)))
            {
                error = "标准包源目录不能与安装器的缓存目录或源目录重叠。";
                return false;
            }

            GbtPackCache cache = NewCache(pluginVersion);
            bool selectionExisted, pointerExisted;
            byte[] selection, pointer;
            if (!cache.TrySnapshotRawSelection(out selectionExisted, out selection, out error)) return false;
            if (!cache.TrySnapshotRawPointer(manifest.Id, out pointerExisted, out pointer, out error)) return false;
            if (receipt != null && !GbtPackCache.SameBytes(selection, FromBase64(receipt.ExpectedSelectionBytesBase64)))
            {
                error = SelectionDrift;
                return false;
            }

            string materialized = null;
            if (archive && !TryChooseMaterializedDir(found.NormalizedPath, manifest, pluginVersion, receipt, out materialized, out error)) return false;

            var next = new PendingPackChange
            {
                Action = BindAction,
                PackId = manifest.Id,
                PackName = manifest.Name,
                Version = manifest.Version.ToString(),
                SourceKind = archive ? ArchiveKind : found.NormalizedPath.StartsWith(@"\\", StringComparison.Ordinal) ? "unc" : "directory",
                OriginalInputPath = found.NormalizedPath,
                BoundSourceRoot = materialized ?? found.NormalizedPath,
                MaterializedSourceDir = materialized,
                BeforeSelectionExisted = selectionExisted,
                BeforeSelectionBytesBase64 = ToBase64(selection),
                BeforePointerExisted = pointerExisted,
                BeforePointerBytesBase64 = ToBase64(pointer),
                OriginalSelectionExistedForRecord = receipt?.OriginalSelectionExisted ?? selectionExisted,
                OriginalSelectionBytesBase64ForRecord = receipt == null ? ToBase64(selection) : receipt.OriginalSelectionBytesBase64,
                OriginalPointerExistedForRecord = pointerExisted,
                OriginalPointerBytesBase64ForRecord = ToBase64(pointer),
                OriginalPointerPackIdForRecord = manifest.Id,
            };
            if (receipt != null) CarryForward(receipt, next);
            change = next;
            return true;
        }

        private static void CarryForward(PackBindingRecord receipt, PendingPackChange next)
        {
            next.EarlierPointers = PackPointerHistory.CloneList(receipt.EarlierPointers);
            next.MaterializedRecords = MaterializedDirRecord.CloneList(receipt.MaterializedRecords);
            if (receipt.PackId == next.PackId)
            {
                next.OriginalPointerExistedForRecord = receipt.OriginalPointerExisted;
                next.OriginalPointerBytesBase64ForRecord = receipt.OriginalPointerBytesBase64;
            }
            else
            {
                // Switching packs: remember the old pack's pointer, and reuse our first original when switching back.
                PackPointerHistory seen = next.EarlierPointers.FirstOrDefault(h => h.PackId == next.PackId);
                if (seen != null)
                {
                    next.OriginalPointerExistedForRecord = seen.OriginalExisted;
                    next.OriginalPointerBytesBase64ForRecord = seen.OriginalBytesBase64;
                    next.EarlierPointers.Remove(seen);
                }
                next.EarlierPointers.Add(new PackPointerHistory
                {
                    PackId = receipt.PackId,
                    OriginalExisted = receipt.OriginalPointerExisted,
                    OriginalBytesBase64 = receipt.OriginalPointerBytesBase64,
                    ExpectedBytesBase64 = receipt.ExpectedPointerBytesBase64,
                });
            }
            next.EarlierMaterializedDirs = (receipt.EarlierMaterializedDirs ?? new List<string>())
                .Concat(new[] { receipt.MaterializedSourceDir })
                .Where(d => !string.IsNullOrEmpty(d) && d != next.MaterializedSourceDir)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Reuses the receipt's dir when it still holds exactly this archive; else names a new, not yet created one.</summary>
        private bool TryChooseMaterializedDir(string archivePath, GbtPackManifest manifest, Version pluginVersion,
            PackBindingRecord receipt, out string directory, out string error)
        {
            directory = null;
            string previous = receipt?.MaterializedSourceDir;
            if (!string.IsNullOrEmpty(previous) && IsOwned(previous) && Directory.Exists(previous))
            {
                bool same;
                if (!TryBounded(() =>
                {
                    GbtStandardPack pack;
                    string ignored;
                    if (!GbtPackLoader.TryLoad(previous, pluginVersion, out pack, out ignored)) return false;
                    using (ZipArchive zip = ZipFile.OpenRead(archivePath))
                    using (Stream entry = zip.GetEntry(GbtPackLoader.ManifestFileName).Open())
                    using (var bytes = new MemoryStream())
                    {
                        entry.CopyTo(bytes);
                        return GbtPackLoader.ComputeSha256(bytes.ToArray()) == ManifestSha(previous);
                    }
                }, out same, out error)) return false;
                if (same) { directory = previous; return true; }
            }
            error = null;
            directory = Path.Combine(_sourceRoot, manifest.Id, manifest.Version + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            return true;
        }

        // ------------------------------------------------------------------ bind

        /// <summary>On false the caller must run <see cref="RollbackBind"/>; the change records how far this got.</summary>
        public bool ApplyBind(PendingPackChange change, Version effectivePluginVersion,
            Action<PendingPackChange> persistPending, out string error)
        {
            Action persist = () => persistPending?.Invoke(change);
            GbtPackCache cache = NewCache(effectivePluginVersion);
            if (!SelectionUnchanged(cache, change, out error)) return false;
            bool existed;
            byte[] bytes;
            if (!cache.TrySnapshotRawPointer(change.PackId, out existed, out bytes, out error)) return false;
            if (!GbtPackCache.SameBytes(bytes, FromBase64(change.BeforePointerBytesBase64)))
            {
                error = "标准包缓存指针在生成计划后发生了变化，请重试。";
                return false;
            }

            if (change.SourceKind == ArchiveKind && !Directory.Exists(change.MaterializedSourceDir))
            {
                change.MaterializedCreatedByTx = true;
                persist();
                string target = change.MaterializedSourceDir, archive = change.OriginalInputPath;
                string failure;
                MaterializedDirRecord inventory = null;
                if (!TryBounded(() =>
                {
                    GbtStandardPack pack;
                    GbtPackManifest manifest;
                    string e;
                    if (!GbtPackArchive.TryExtractAndLoad(archive, target, effectivePluginVersion, out pack, out manifest, out e)) return e;
                    inventory = Inventory(target, manifest);
                    return null;
                }, out failure, out error, () => { string ignored; if (inventory != null) TryDeleteOwnedMaterializedDir(inventory, out ignored); })) return false;
                if (failure != null) { error = failure; return false; }
                change.MaterializedRecords.RemoveAll(r => SamePath(r.DirectoryPath, target));
                change.MaterializedRecords.Add(inventory);
                persist();
            }

            string sha;
            string root = change.BoundSourceRoot;
            if (!TryBounded(() => ManifestSha(root), out sha, out error)) return false;
            change.ManifestSha256 = sha;

            // Sync publishes current.json itself, so the intent has to be on disk first.
            change.PointerApplying = true;
            persist();
            cache.SourceFileReaderOverride = _reader;
            GbtPackSyncResult sync = cache.SyncAsync(root, change.PackId, _timeout, CancellationToken.None).GetAwaiter().GetResult();
            if (!sync.Succeeded)
            {
                change.PointerApplying = false; // no other status publishes a pointer
                persist();
                error = "标准包同步失败（" + sync.Status + "）：" + sync.Error;
                return false;
            }
            if (!cache.TrySnapshotRawPointer(change.PackId, out existed, out bytes, out error)) return false;
            change.AfterPointerExisted = existed;
            change.AfterPointerBytesBase64 = ToBase64(bytes);
            change.PointerApplied = true;
            persist();
            if (PointerSha(bytes) != sha) { error = "标准包源在同步期间发生了变化。"; return false; }

            if (!SelectionUnchanged(cache, change, out error)) return false;
            change.SelectionApplying = true;
            persist();
            if (!cache.TrySaveSelection(new GbtPackSelection(change.PackId, root, change.PackId), out error)) return false;
            if (!cache.TrySnapshotRawSelection(out existed, out bytes, out error)) return false;
            change.AfterSelectionExisted = existed;
            change.AfterSelectionBytesBase64 = ToBase64(bytes);
            change.SelectionApplied = true;
            persist();

            // Independent readback: what a freshly started CAD process would load.
            var runtime = new GbtPackRuntime(NewCache(effectivePluginVersion));
            runtime.EnsureInitialized();
            GbtStandardPack current = runtime.Current;
            if (runtime.LastError != null || current.Manifest.Id != change.PackId ||
                current.Manifest.Version != Version.Parse(change.Version) || string.IsNullOrEmpty(current.SnapshotRoot))
            {
                error = "绑定后回读校验失败：" + (runtime.LastError ?? "加载到的标准包与计划不一致。");
                return false;
            }
            error = null;
            return true;
        }

        private static bool SelectionUnchanged(GbtPackCache cache, PendingPackChange change, out string error)
        {
            bool existed;
            byte[] bytes;
            if (!cache.TrySnapshotRawSelection(out existed, out bytes, out error)) return false;
            if (GbtPackCache.SameBytes(bytes, FromBase64(change.BeforeSelectionBytesBase64))) return true;
            error = "selection.json 在生成计划后发生了变化，请重试。";
            return false;
        }

        // ------------------------------------------------------------------ rollback

        /// <summary>Undoes a bind or restore in reverse order; safe to repeat and after a crash.</summary>
        public bool RollbackBind(PendingPackChange change, out bool drifted, out string error)
        {
            GbtPackCache cache = NewCache(null);
            if (change.Action == RestoreAction) // restore wrote the selection first, so pointers go back first
                return RollbackPointers(cache, change, out drifted, out error) && RollbackSelection(cache, change, out drifted, out error);

            if (!RollbackSelection(cache, change, out drifted, out error)) return false;
            if (!RollbackPointers(cache, change, out drifted, out error)) return false;
            if (change.MaterializedCreatedByTx) CleanUpMaterialized(change, change.MaterializedSourceDir);
            return true;
        }

        /// <summary>The content of selection.json that counts as written by this change.</summary>
        private static byte[] OurSelection(GbtPackCache cache, PendingPackChange change)
        {
            byte[] expected = FromBase64(change.AfterSelectionBytesBase64);
            if (change.Action != BindAction || change.SelectionApplied) return expected;
            // Crashed between writing and recording: the content tells whether the write was ours.
            bool existed;
            byte[] current;
            GbtPackSelection s;
            string error;
            return cache.TrySnapshotRawSelection(out existed, out current, out error) && cache.TryLoadSelection(out s, out error) &&
                s.ActivePackId == change.PackId && s.BoundPackId == change.PackId && s.SourceRoot == change.BoundSourceRoot
                ? current : expected;
        }

        private static bool TryOurPointer(GbtPackCache cache, PendingPackChange change, out byte[] expected, out string error)
        {
            error = null;
            expected = FromBase64(change.AfterPointerBytesBase64);
            if (change.Action != BindAction || change.PointerApplied) return true;
            bool existed;
            byte[] current;
            if (!cache.TrySnapshotRawPointer(change.PackId, out existed, out current, out error)) return false;
            if (PointerSha(current) == change.ManifestSha256) expected = current;
            return true;
        }

        private static bool RollbackSelection(GbtPackCache cache, PendingPackChange change, out bool drifted, out string error)
        {
            drifted = false;
            error = null;
            if (!change.SelectionApplying && !change.SelectionApplied) return true;
            if (!cache.TryRestoreRawSelection(change.BeforeSelectionExisted, FromBase64(change.BeforeSelectionBytesBase64),
                OurSelection(cache, change), out drifted, out error)) return false;
            change.SelectionApplying = change.SelectionApplied = false;
            return true;
        }

        private static bool RollbackPointers(GbtPackCache cache, PendingPackChange change, out bool drifted, out string error)
        {
            drifted = false;
            error = null;
            if (change.PointerApplying || change.PointerApplied)
            {
                byte[] expected;
                if (!TryOurPointer(cache, change, out expected, out error)) return false;
                if (!cache.TryRestoreRawPointer(change.PackId, change.BeforePointerExisted, FromBase64(change.BeforePointerBytesBase64),
                    expected, out drifted, out error)) return false;
                change.PointerApplying = change.PointerApplied = false;
            }
            foreach (PackPointerHistory h in (change.EarlierPointers ?? new List<PackPointerHistory>()).Where(x => x.Applied))
            {
                if (!cache.TryRestoreRawPointer(h.PackId, true, FromBase64(h.ExpectedBytesBase64),
                    h.OriginalExisted ? FromBase64(h.OriginalBytesBase64) : null, out drifted, out error)) return false;
                h.Applied = false;
            }
            return true;
        }

        // ------------------------------------------------------------------ recover preview

        /// <summary>Read-only: what recovering an interrupted transaction would do with its pack change.</summary>
        public PackPlanSummary PlanRecover(PendingPackChange change, bool committed)
        {
            string error = null;
            bool ok = committed || CanRollback(change, out error);
            return new PackPlanSummary
            {
                Action = committed ? "keep" : "rollback", SourceKind = change.SourceKind, InputPath = change.OriginalInputPath,
                BoundSourceRoot = change.BoundSourceRoot, PackId = change.PackId, PackName = change.PackName,
                Version = change.Version, Allowed = ok, Reason = error, UserScopeNote = UserScopeNote,
            };
        }

        private bool CanRollback(PendingPackChange change, out string error)
        {
            GbtPackCache cache = NewCache(null);
            error = null;
            bool existed;
            byte[] current;
            if (change.SelectionApplying || change.SelectionApplied)
            {
                if (!cache.TrySnapshotRawSelection(out existed, out current, out error)) return false;
                if (!Holds(current, change.BeforeSelectionExisted, change.BeforeSelectionBytesBase64, OurSelection(cache, change)))
                {
                    error = "selection.json 已被其他程序或用户修改，拒绝自动恢复。";
                    return false;
                }
            }
            if (change.PointerApplying || change.PointerApplied)
            {
                byte[] expected;
                if (!TryOurPointer(cache, change, out expected, out error)) return false;
                if (!cache.TrySnapshotRawPointer(change.PackId, out existed, out current, out error)) return false;
                if (!Holds(current, change.BeforePointerExisted, change.BeforePointerBytesBase64, expected))
                {
                    error = change.PackId + " 的缓存指针已被其他程序或用户修改，拒绝自动恢复。";
                    return false;
                }
            }
            foreach (PackPointerHistory h in (change.EarlierPointers ?? new List<PackPointerHistory>()).Where(x => x.Applied))
            {
                if (!cache.TrySnapshotRawPointer(h.PackId, out existed, out current, out error)) return false;
                if (!Holds(current, true, h.ExpectedBytesBase64, h.OriginalExisted ? FromBase64(h.OriginalBytesBase64) : null))
                {
                    error = h.PackId + " 的缓存指针已被其他程序或用户修改，拒绝自动恢复。";
                    return false;
                }
            }
            return true;
        }

        /// <summary>Same rule as the raw restore: already at the target, or still what we wrote.</summary>
        private static bool Holds(byte[] current, bool targetExists, string targetBase64, byte[] ours) =>
            GbtPackCache.SameBytes(current, targetExists ? FromBase64(targetBase64) : null) || GbtPackCache.SameBytes(current, ours);

        // ------------------------------------------------------------------ restore

        public PackPlanSummary PlanRestore(PackBindingRecord receipt)
        {
            PendingPackChange change;
            string error;
            bool ok = PrepareRestoreChange(receipt, out change, out error);
            if (ok)
            {
                bool existed;
                byte[] current;
                ok = NewCache(null).TrySnapshotRawSelection(out existed, out current, out error);
                if (ok && !GbtPackCache.SameBytes(current, FromBase64(receipt.ExpectedSelectionBytesBase64)))
                {
                    ok = false;
                    error = SelectionDrift;
                }
            }
            return new PackPlanSummary
            {
                Action = RestoreAction, SourceKind = receipt?.SourceKind, InputPath = receipt?.OriginalInputPath,
                BoundSourceRoot = receipt?.BoundSourceRoot, PackId = receipt?.PackId, PackName = receipt?.PackName,
                Version = receipt?.Version, Allowed = ok, Reason = error, UserScopeNote = UserScopeNote,
            };
        }

        /// <summary>Selection drift is reported by <see cref="ApplyRestore"/>; a pointer the user moved on is left alone.</summary>
        public bool PrepareRestoreChange(PackBindingRecord receipt, out PendingPackChange change, out string error)
        {
            change = null;
            if (receipt == null) { error = "没有可还原的标准包绑定记录。"; return false; }
            GbtPackCache cache = NewCache(null);
            bool existed;
            byte[] pointer;
            if (!TrySnapshotForRestore(cache, receipt.PackId, out existed, out pointer, out error)) return false;
            bool ours = GbtPackCache.SameBytes(pointer, FromBase64(receipt.ExpectedPointerBytesBase64));

            // Unreadable is not drift: dropping such a pointer would discard its only backup with the receipt.
            var earlier = new List<PackPointerHistory>();
            foreach (PackPointerHistory h in PackPointerHistory.CloneList(receipt.EarlierPointers))
            {
                bool present;
                byte[] current;
                if (!TrySnapshotForRestore(cache, h.PackId, out present, out current, out error)) return false;
                if (GbtPackCache.SameBytes(current, FromBase64(h.ExpectedBytesBase64))) earlier.Add(h);
            }

            change = new PendingPackChange
            {
                Action = RestoreAction,
                PackId = receipt.PackId, PackName = receipt.PackName, Version = receipt.Version, SourceKind = receipt.SourceKind,
                OriginalInputPath = receipt.OriginalInputPath, BoundSourceRoot = receipt.BoundSourceRoot,
                MaterializedSourceDir = receipt.MaterializedSourceDir,
                BeforeSelectionExisted = receipt.ExpectedSelectionBytesBase64 != null,
                BeforeSelectionBytesBase64 = receipt.ExpectedSelectionBytesBase64,
                AfterSelectionExisted = receipt.OriginalSelectionExisted,
                AfterSelectionBytesBase64 = receipt.OriginalSelectionBytesBase64,
                BeforePointerExisted = existed,
                BeforePointerBytesBase64 = ToBase64(pointer),
                AfterPointerExisted = ours ? receipt.OriginalPointerExisted : existed,
                AfterPointerBytesBase64 = ours ? receipt.OriginalPointerBytesBase64 : ToBase64(pointer),
                EarlierPointers = earlier,
                EarlierMaterializedDirs = new List<string>(receipt.EarlierMaterializedDirs ?? new List<string>()),
                MaterializedRecords = MaterializedDirRecord.CloneList(receipt.MaterializedRecords),
            };
            return true;
        }

        private static bool TrySnapshotForRestore(GbtPackCache cache, string packId, out bool existed, out byte[] bytes, out string error)
        {
            if (cache.TrySnapshotRawPointer(packId, out existed, out bytes, out error)) return true;
            error = "无法读取标准包 " + packId + " 的缓存指针，已中止还原；绑定记录和原始备份保持不变，请在该文件可正常读取后重试。原因：" + error;
            return false;
        }

        /// <summary>Call <see cref="CompleteRestore"/> after the surrounding transaction has committed.</summary>
        public bool ApplyRestore(PendingPackChange change, Action<PendingPackChange> persistPending, out bool drifted, out string error)
        {
            Action persist = () => persistPending?.Invoke(change);
            GbtPackCache cache = NewCache(null);

            change.SelectionApplying = true;
            persist();
            if (!cache.TryRestoreRawSelection(change.AfterSelectionExisted, FromBase64(change.AfterSelectionBytesBase64),
                FromBase64(change.BeforeSelectionBytesBase64), out drifted, out error))
            {
                change.SelectionApplying = false; // nothing was written
                persist();
                return false;
            }
            change.SelectionApplied = true;
            persist();

            byte[] before = FromBase64(change.BeforePointerBytesBase64), after = FromBase64(change.AfterPointerBytesBase64);
            if (!GbtPackCache.SameBytes(before, after))
            {
                change.PointerApplying = true;
                persist();
                bool moved;
                if (cache.TryRestoreRawPointer(change.PackId, change.AfterPointerExisted, after, before, out moved, out error))
                    change.PointerApplied = true;
                else
                {
                    change.PointerApplying = false;
                    persist();
                    if (!moved || !IsReadableDrift(cache, change.PackId, out error)) return false;
                }
                persist();
            }
            foreach (PackPointerHistory h in change.EarlierPointers)
            {
                h.Applied = true;
                persist();
                bool moved;
                if (cache.TryRestoreRawPointer(h.PackId, h.OriginalExisted, FromBase64(h.OriginalBytesBase64),
                    FromBase64(h.ExpectedBytesBase64), out moved, out error)) continue;
                h.Applied = false;
                persist();
                if (!moved || !IsReadableDrift(cache, h.PackId, out error)) return false;
            }
            error = null;
            return true;
        }

        /// <summary>The raw restore compares bytes only, so a file that became corrupt also reports drift.</summary>
        private static bool IsReadableDrift(GbtPackCache cache, string packId, out string error)
        {
            bool existed;
            byte[] bytes;
            return TrySnapshotForRestore(cache, packId, out existed, out bytes, out error);
        }

        /// <summary>
        /// Removes the installer-created source dirs. Separate from <see cref="ApplyRestore"/> so that a failure to
        /// save the installer state can still be rolled back to an intact binding.
        /// </summary>
        public void CompleteRestore(PendingPackChange change)
        {
            if (change.Action != RestoreAction) return;
            CleanUpMaterialized(change, change.MaterializedSourceDir);
            foreach (string dir in change.EarlierMaterializedDirs ?? new List<string>()) CleanUpMaterialized(change, dir);
        }

        // ------------------------------------------------------------------ materialized dirs

        /// <summary>Notes about dirs that were kept; returns and clears them.</summary>
        internal List<string> TakeDiagnostics()
        {
            var taken = new List<string>(_diagnostics);
            _diagnostics.Clear();
            return taken;
        }

        private void CleanUpMaterialized(PendingPackChange change, string directory)
        {
            if (string.IsNullOrEmpty(directory)) return;
            MaterializedDirRecord record = change.MaterializedRecords?.FirstOrDefault(r => r != null && SamePath(r.DirectoryPath, directory))
                ?? new MaterializedDirRecord { DirectoryPath = directory };
            string diagnostic;
            if (!TryDeleteOwnedMaterializedDir(record, out diagnostic)) _diagnostics.Add(diagnostic);
        }

        private static MaterializedDirRecord Inventory(string directory, GbtPackManifest manifest)
        {
            var record = new MaterializedDirRecord { DirectoryPath = directory };
            foreach (string name in new[] { GbtPackLoader.ManifestFileName }.Concat(manifest.Files.Select(f => f.Path)))
                record.Files.Add(new MaterializedFileEntry
                {
                    RelativePath = name,
                    Sha256 = GbtPackLoader.ComputeSha256(Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar))),
                });
            return record;
        }

        /// <summary>
        /// Deletes a materialized dir only when its whole tree still matches the inventory: nothing added, nothing
        /// modified, no links. Otherwise everything stays and <paramref name="diagnostic"/> says why.
        /// </summary>
        internal bool TryDeleteOwnedMaterializedDir(MaterializedDirRecord record, out string diagnostic)
        {
            diagnostic = null;
            string directory = record?.DirectoryPath;
            try
            {
                if (!IsOwned(directory)) return Keep(directory, "不在安装器的标准包源目录内", out diagnostic);
                string root = Path.GetFullPath(directory).TrimEnd('\\', '/');
                if (!Directory.Exists(root)) return true;
                for (string d = root; d.Length > _sourceRoot.TrimEnd('\\', '/').Length; d = Path.GetDirectoryName(d))
                    if (IsLink(File.GetAttributes(d))) return Keep(root, "路径中包含链接或挂载点", out diagnostic);
                if (record.Files == null || record.Files.Count == 0) return Keep(root, "缺少文件清单，无法确认归属", out diagnostic);

                var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (MaterializedFileEntry entry in record.Files)
                {
                    if (string.IsNullOrEmpty(entry?.RelativePath) || string.IsNullOrEmpty(entry.Sha256))
                        return Keep(root, "文件清单不完整", out diagnostic);
                    expected[entry.RelativePath] = entry.Sha256;
                    for (int i = entry.RelativePath.IndexOf('/'); i >= 0; i = entry.RelativePath.IndexOf('/', i + 1))
                        parents.Add(entry.RelativePath.Substring(0, i));
                }

                var files = new List<string>();
                var folders = new List<string>();
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.Count > 0)
                    foreach (string path in Directory.GetFileSystemEntries(pending.Pop()))
                    {
                        FileAttributes attributes = File.GetAttributes(path);
                        string relative = path.Substring(root.Length + 1).Replace('\\', '/');
                        if (IsLink(attributes)) return Keep(root, "包含链接或挂载点：" + relative, out diagnostic);
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (!parents.Contains(relative)) return Keep(root, "包含新增的文件夹：" + relative, out diagnostic);
                            folders.Add(path);
                            pending.Push(path);
                            continue;
                        }
                        string sha;
                        if (!expected.TryGetValue(relative, out sha)) return Keep(root, "包含新增的文件：" + relative, out diagnostic);
                        if (GbtPackLoader.ComputeSha256(path) != sha) return Keep(root, "文件已被修改：" + relative, out diagnostic);
                        files.Add(path);
                    }

                // Non-recursive on purpose: anything that appeared after the walk makes the delete fail instead.
                foreach (string file in files) File.Delete(file);
                foreach (string folder in folders.OrderByDescending(f => f.Length)) Directory.Delete(folder, false);
                Directory.Delete(root, false);
                return true;
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Keep(directory, "访问失败：" + ex.Message, out diagnostic); }
        }

        private static bool Keep(string directory, string reason, out string diagnostic)
        {
            diagnostic = "已保留标准包目录（" + reason + "），如不再需要请手动删除：" + directory;
            return false;
        }

        private static bool IsLink(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ------------------------------------------------------------------ helpers

        private GbtPackCache NewCache(Version pluginVersion) => new GbtPackCache(_cacheRoot, pluginVersion);

        private bool IsOwned(string directory) =>
            !string.IsNullOrEmpty(directory) && Path.GetFullPath(directory).StartsWith(WithSeparator(_sourceRoot), StringComparison.OrdinalIgnoreCase)
            && WithSeparator(Path.GetFullPath(directory)).Length > WithSeparator(_sourceRoot).Length;

        private static string WithSeparator(string path) => path.TrimEnd('\\', '/') + "\\";

        private static bool Overlaps(string a, string b)
        {
            string x = WithSeparator(a), y = WithSeparator(b);
            return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Runs possibly slow (UNC) IO with the sync timeout; <paramref name="onLate"/> cleans up after a late worker.</summary>
        private bool TryBounded<T>(Func<T> work, out T result, out string error, Action onLate = null)
        {
            result = default(T);
            error = null;
            Task<T> task = Task.Run(work);
            if (Task.WaitAny(new Task[] { task }, _timeout) < 0)
            {
                task.ContinueWith(t => { var ignored = t.Exception; onLate?.Invoke(); }, TaskScheduler.Default);
                error = "读取标准包超时（" + _timeout.TotalSeconds + " 秒）。";
                return false;
            }
            if (task.IsFaulted)
            {
                Exception ex = task.Exception.GetBaseException();
                if (!GbtPackCache.IsIo(ex)) ExceptionDispatchInfo.Capture(ex).Throw();
                error = "读取标准包失败：" + ex.Message;
                return false;
            }
            result = task.Result;
            return true;
        }

        private static string ManifestSha(string directory) =>
            GbtPackLoader.ComputeSha256(Path.Combine(directory, GbtPackLoader.ManifestFileName));

        private static string PointerSha(byte[] pointer)
        {
            IDictionary<string, object> json;
            string error;
            object value;
            return pointer != null && GbtJson.TryParsePackBytes(pointer, out json, out error) &&
                json.TryGetValue("manifestSha256", out value) ? value as string : null;
        }

        private static string ToBase64(byte[] bytes) => bytes == null ? null : Convert.ToBase64String(bytes);

        private static byte[] FromBase64(string text) => text == null ? null : Convert.FromBase64String(text);
    }
}
