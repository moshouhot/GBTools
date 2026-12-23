using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GbtTemplates
{
    internal enum GbtPackSyncStatus { Updated, Unchanged, UsingCached, UsingBuiltin, Busy, TimedOut, InvalidSource, Failed }

    /// <summary>V15-S1b: outcome of a sync request plus the pack that is effectively in use afterwards.</summary>
    internal sealed class GbtPackSyncResult
    {
        public const string SourceBuiltin = "builtin";
        public const string SourceCache = "cache";
        public const string SourceSynced = "synced";

        internal GbtPackSyncResult(GbtPackSyncStatus status, GbtStandardPack pack, string effectiveSource, string error,
            int copiedFiles, int reusedFiles, string snapshotId, Version previousVersion, Version newVersion)
        {
            Status = status;
            Pack = pack ?? GbtStandardPack.CreateBuiltin();
            EffectiveSource = pack == null ? SourceBuiltin : effectiveSource;
            Error = error;
            CopiedFiles = copiedFiles;
            ReusedFiles = reusedFiles;
            SnapshotId = snapshotId;
            PreviousVersion = previousVersion;
            NewVersion = newVersion;
        }

        public GbtPackSyncStatus Status { get; private set; }
        public bool Succeeded { get { return Status == GbtPackSyncStatus.Updated || Status == GbtPackSyncStatus.Unchanged; } }
        public GbtStandardPack Pack { get; private set; }
        public string EffectiveSource { get; private set; }
        public string Error { get; private set; }
        public int CopiedFiles { get; private set; }
        public int ReusedFiles { get; private set; }
        public string SnapshotId { get; private set; }
        public Version PreviousVersion { get; private set; }
        public Version NewVersion { get; private set; }

        /// <summary>Same outcome, different effective pack (runtime keeps its own Current on failure).</summary>
        internal GbtPackSyncResult WithPack(GbtStandardPack pack, string effectiveSource)
        {
            return new GbtPackSyncResult(Status, pack, effectiveSource, Error, CopiedFiles, ReusedFiles, SnapshotId, PreviousVersion, NewVersion);
        }
    }

    /// <summary>V15-S1b: persisted pack selection (selection.json).</summary>
    internal sealed class GbtPackSelection
    {
        public GbtPackSelection(string activePackId, string sourceRoot, string boundPackId)
        {
            ActivePackId = string.IsNullOrEmpty(activePackId) ? GbtStandardPack.BuiltinId : activePackId;
            SourceRoot = sourceRoot ?? "";
            BoundPackId = boundPackId ?? "";
        }

        public string ActivePackId { get; private set; }
        public string SourceRoot { get; private set; }
        public string BoundPackId { get; private set; }
        public bool IsBuiltin { get { return ActivePackId == GbtStandardPack.BuiltinId; } }

        public static GbtPackSelection CreateBuiltin() { return new GbtPackSelection(GbtStandardPack.BuiltinId, "", ""); }
    }

    /// <summary>V15-S1c: one cached pack directory as seen by <see cref="GbtPackCache.ListCacheEntries"/>.</summary>
    internal sealed class GbtPackCacheEntry
    {
        public GbtPackCacheEntry(string packId, GbtPackManifest manifest, string snapshotId, string error)
        {
            PackId = packId;
            Manifest = manifest;
            SnapshotId = snapshotId;
            Error = error;
        }

        public string PackId { get; private set; }
        /// <summary>Null when the entry is unusable.</summary>
        public GbtPackManifest Manifest { get; private set; }
        public string SnapshotId { get; private set; }
        /// <summary>Reason when unusable, or the fallback warning when the previous snapshot is used; else null.</summary>
        public string Error { get; private set; }
        public bool IsUsable { get { return Manifest != null; } }
    }

    /// <summary>
    /// V15-S1b: timeout/commit fence. Sealing (timeout, superseded) and entering the commit are mutually
    /// exclusive: whichever wins under the lock decides whether the pointer may still be published.
    /// </summary>
    internal sealed class GbtPackCommitGate
    {
        private readonly object _lock = new object();
        private int _state; // 0 open, 1 sealed, 2 committing

        public bool IsSealed { get { lock (_lock) return _state == 1; } }

        public bool TrySealTimeout()
        {
            lock (_lock)
            {
                if (_state == 0) _state = 1;
                return _state == 1;
            }
        }

        public bool TryEnterCommit()
        {
            lock (_lock)
            {
                if (_state == 0) _state = 2;
                return _state == 2;
            }
        }
    }

    /// <summary>
    /// V15-S1b: local versioned pack cache. Snapshots are immutable, verified with S1a's
    /// <see cref="GbtPackLoader"/>, published by Directory.Move + atomic pointer replace; corrupt pointer
    /// or selection files are reported but never overwritten or deleted.
    /// </summary>
    internal sealed class GbtPackCache
    {
        private const string SelectionFile = "selection.json";
        private const string CurrentFile = "current.json";
        internal const string SelectionCorruptRefusal = "检测到 selection.json 已损坏，已保留原文件未覆盖，请人工检查或移除后再切换标准包：";
        private static readonly TimeSpan MutexWait = TimeSpan.FromSeconds(30);

        private readonly Version _pluginVersion;
        private readonly HashSet<string> _runningSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Test seam: (sourceRootFull, relativePath) -> bytes; replaces the actual source read.</summary>
        internal Func<string, string, byte[]> SourceFileReaderOverride { get; set; }
        /// <summary>Test seam: invoked with the pack id inside the publish mutex before the commit fence/pointer write.</summary>
        internal Action<string> BeforeCommitPointerHook { get; set; }
        /// <summary>Test seam: the worker task of the latest <see cref="SyncAsync"/> call (may outlive a timeout).</summary>
        internal Task<GbtPackSyncResult> LastWorkerTask { get; private set; }
        /// <summary>Test seam: replaces Task.Delay(timeout, token) so tests can fire the timeout deterministically.</summary>
        internal Func<TimeSpan, CancellationToken, Task> TimeoutDelayOverride { get; set; }

        public GbtPackCache(string cacheRoot, Version pluginVersion = null)
        {
            if (string.IsNullOrWhiteSpace(cacheRoot)) throw new ArgumentException("缓存目录不能为空。", "cacheRoot");
            CacheRoot = Path.GetFullPath(cacheRoot);
            _pluginVersion = pluginVersion ?? GbtStandardPack.CurrentPluginVersion;
        }

        public static string DefaultCacheRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GBTools", "packs"); }
        }

        public string CacheRoot { get; private set; }

        private sealed class Pointer
        {
            public string PackId, CurrentSnapshotId, PreviousSnapshotId, ManifestSha256;
            public Version Version;
        }

        private sealed class SyncFailure : Exception
        {
            public SyncFailure(GbtPackSyncStatus status, string message) : base(message) { Status = status; }
            public GbtPackSyncStatus Status { get; private set; }
        }

        // ------------------------------------------------------------------ selection.json

        public bool TryLoadSelection(out GbtPackSelection selection, out string error)
        {
            return TryReadSelectionFile(Path.Combine(CacheRoot, SelectionFile), out selection, out error);
        }

        /// <summary>Parses selection.json at <paramref name="path"/>; a missing file is the builtin selection.</summary>
        private static bool TryReadSelectionFile(string path, out GbtPackSelection selection, out string error)
        {
            selection = GbtPackSelection.CreateBuiltin();
            error = null;
            try
            {
                if (!File.Exists(path)) return true;
                IDictionary<string, object> o = ReadJson(path);
                string active = Str(o, "activePackId"), source = Str(o, "sourceRoot"), bound = Str(o, "boundPackId");
                if (!IsSchema1(o) || active == null || source == null || bound == null)
                    throw new InvalidDataException("字段缺失或类型错误。");
                if (active != GbtStandardPack.BuiltinId && !GbtPackLoader.IsValidPackId(active)) throw new InvalidDataException("activePackId 无效。");
                if (bound.Length > 0 && !GbtPackLoader.IsValidPackId(bound)) throw new InvalidDataException("boundPackId 无效。");
                selection = new GbtPackSelection(active, source, bound);
                return true;
            }
            catch (Exception ex) when (IsIo(ex))
            {
                selection = GbtPackSelection.CreateBuiltin();
                error = SelectionFile + " 已损坏或不可读（文件保持原样，暂用内置标准包）：" + ex.Message;
                return false;
            }
        }

        public bool TrySaveSelection(GbtPackSelection selection, out string error)
        {
            error = null;
            if (selection == null) { error = "selection 不能为空。"; return false; }
            var sb = new StringBuilder("{\"schemaVersion\":1,\"activePackId\":").Append(Quote(selection.ActivePackId))
                .Append(",\"sourceRoot\":").Append(Quote(selection.SourceRoot))
                .Append(",\"boundPackId\":").Append(Quote(selection.BoundPackId)).Append('}');
            try
            {
                Directory.CreateDirectory(CacheRoot);
                using (Mutex m = AcquireMutex("|selection"))
                {
                    if (m == null) { error = "其他进程正在写入 " + SelectionFile + "。"; return false; }
                    try
                    {
                        // R1-02: fail closed. A corrupt/unreadable selection.json is never replaced, so the
                        // user's evidence survives and a switch is refused instead of silently resetting it.
                        string path = Path.Combine(CacheRoot, SelectionFile);
                        GbtPackSelection existing; string parseErr;
                        if (File.Exists(path) && !TryReadSelectionFile(path, out existing, out parseErr))
                        {
                            error = SelectionCorruptRefusal + parseErr;
                            return false;
                        }
                        AtomicWrite(path, sb.ToString());
                    }
                    finally { m.ReleaseMutex(); }
                }
                return true;
            }
            catch (Exception ex) when (IsIo(ex)) { error = "保存 " + SelectionFile + " 失败：" + ex.Message; return false; }
        }

        // ------------------------------------------------------------------ current snapshot

        public IReadOnlyList<GbtPackManifest> ListCached()
        {
            var list = new List<GbtPackManifest>();
            try
            {
                if (!Directory.Exists(CacheRoot)) return list;
                string[] dirs = Directory.GetDirectories(CacheRoot);
                Array.Sort(dirs, StringComparer.Ordinal);
                foreach (string dir in dirs)
                {
                    GbtStandardPack pack; string sid, err; bool fb;
                    if (TryLoadCurrent(Path.GetFileName(dir), out pack, out sid, out fb, out err)) list.Add(pack.Manifest);
                }
            }
            catch (Exception ex) when (IsIo(ex)) { }
            return list;
        }

        /// <summary>
        /// V15-S1c (GBTPACK 列表): every pack directory that has a current.json, including unusable ones
        /// (corrupt pointer or no loadable snapshot) so the UI can mark them as unavailable. Read-only: nothing
        /// is repaired, rewritten or deleted. Directories without a pointer or with an invalid id are skipped.
        /// </summary>
        public IReadOnlyList<GbtPackCacheEntry> ListCacheEntries()
        {
            var list = new List<GbtPackCacheEntry>();
            try
            {
                if (!Directory.Exists(CacheRoot)) return list;
                string[] dirs = Directory.GetDirectories(CacheRoot);
                Array.Sort(dirs, StringComparer.Ordinal);
                foreach (string dir in dirs)
                {
                    string id = Path.GetFileName(dir);
                    if (!GbtPackLoader.IsValidPackId(id) || !File.Exists(Path.Combine(dir, CurrentFile))) continue;
                    GbtStandardPack pack; string sid, err; bool fb;
                    if (TryLoadCurrent(id, out pack, out sid, out fb, out err))
                        list.Add(new GbtPackCacheEntry(id, pack.Manifest, sid, fb ? err : null));
                    else
                        list.Add(new GbtPackCacheEntry(id, null, null, err));
                }
            }
            catch (Exception ex) when (IsIo(ex)) { }
            return list;
        }

        public bool TryLoadCurrent(string packId, out GbtStandardPack pack, out string snapshotId, out bool fellBackToPrevious, out string error)
        {
            pack = null; snapshotId = null; fellBackToPrevious = false;
            Pointer p;
            if (!TryReadPointer(packId, out p, out error)) return false;
            if (p == null) { error = "本地缓存中没有标准包“" + packId + "”。"; return false; }
            string curErr;
            if (TryLoadSnapshot(packId, p.CurrentSnapshotId, p.ManifestSha256, p.Version, out pack, out curErr))
            {
                snapshotId = p.CurrentSnapshotId;
                return true;
            }
            string prevErr = "没有上一快照。";
            if (p.PreviousSnapshotId.Length > 0 && TryLoadSnapshot(packId, p.PreviousSnapshotId, null, null, out pack, out prevErr))
            {
                snapshotId = p.PreviousSnapshotId;
                fellBackToPrevious = true;
                error = "当前快照 " + p.CurrentSnapshotId + " 不可用（" + curErr + "），已降级使用上一快照 " + p.PreviousSnapshotId + "（v" + pack.Manifest.Version + "）。";
                return true;
            }
            pack = null;
            error = "标准包“" + packId + "”的本地快照均不可用：当前快照 " + curErr + "；上一快照 " + prevErr;
            return false;
        }

        // ------------------------------------------------------------------ sync

        public GbtPackSyncResult Sync(string sourceRoot, string expectedPackId, CancellationToken cancellationToken)
        {
            return SyncCore(sourceRoot, expectedPackId, cancellationToken, new GbtPackCommitGate());
        }

        public Task<GbtPackSyncResult> SyncAsync(string sourceRoot, string expectedPackId, TimeSpan timeout, CancellationToken cancellationToken)
        {
            return SyncAsync(sourceRoot, expectedPackId, timeout, cancellationToken, new GbtPackCommitGate());
        }

        /// <summary>Gate-aware overload: the runtime seals <paramref name="gate"/> to supersede an in-flight sync.</summary>
        internal Task<GbtPackSyncResult> SyncAsync(string sourceRoot, string expectedPackId, TimeSpan timeout,
            CancellationToken cancellationToken, GbtPackCommitGate gate)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<GbtPackSyncResult> worker = Task.Run(() => SyncCore(sourceRoot, expectedPackId, cts.Token, gate));
            LastWorkerTask = worker;
            return AwaitBounded(worker, gate, cts, timeout, cancellationToken, expectedPackId);
        }

        private async Task<GbtPackSyncResult> AwaitBounded(Task<GbtPackSyncResult> worker, GbtPackCommitGate gate,
            CancellationTokenSource cts, TimeSpan timeout, CancellationToken external, string expectedPackId)
        {
            if (timeout != Timeout.InfiniteTimeSpan && timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
            if (timeout.TotalMilliseconds > int.MaxValue) timeout = Timeout.InfiniteTimeSpan;
            using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(external))
            {
                Func<TimeSpan, CancellationToken, Task> delayOverride = TimeoutDelayOverride;
                Task delay = delayOverride != null ? delayOverride(timeout, delayCts.Token) : Task.Delay(timeout, delayCts.Token);
                Task first = await Task.WhenAny(worker, delay).ConfigureAwait(false);
                if (first != worker && gate.TrySealTimeout())
                {
                    cts.Cancel();
                    Task observer = worker.ContinueWith(t => { var ignored = t.Exception; cts.Dispose(); }, TaskScheduler.Default);
                    if (external.IsCancellationRequested)
                        return Fallback(GbtPackSyncStatus.Failed, "同步已取消，未发布任何变更。", expectedPackId, null, null);
                    return Fallback(GbtPackSyncStatus.TimedOut, "同步超时（" + timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) +
                        " 秒），未发布任何变更。", expectedPackId, null, null);
                }
                delayCts.Cancel();
            }
            // Worker finished first, or it already entered the (short, local) commit: its result is authoritative.
            try { return await worker.ConfigureAwait(false); }
            finally { cts.Dispose(); }
        }

        private GbtPackSyncResult SyncCore(string sourceRoot, string expectedPackId, CancellationToken ct, GbtPackCommitGate gate)
        {
            string packId = string.IsNullOrEmpty(expectedPackId) ? null : expectedPackId;
            string sourceKey = null, stagingDir = null, ownSnapshotDir = null;
            Version prevVersion = null, newVersion = null;
            int copied = 0, reused = 0;
            try
            {
                if (string.IsNullOrWhiteSpace(sourceRoot)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "标准包源目录不能为空。");
                string src = Path.GetFullPath(sourceRoot);
                lock (_runningSources)
                {
                    if (!_runningSources.Add(src)) return Fallback(GbtPackSyncStatus.Busy, "该源的同步任务仍在进行中。", packId, null, null);
                    sourceKey = src;
                }
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(src)) throw new SyncFailure(GbtPackSyncStatus.Failed, "无法访问标准包源目录：" + src);

                // 1-2) manifest from the exact raw bytes; identity check.
                byte[] manifestBytes = ReadSource(src, GbtPackLoader.ManifestFileName, GbtPackLoader.MaxJsonBytes);
                string manifestSha = GbtPackLoader.ComputeSha256(manifestBytes);
                GbtPackManifest m; string err;
                if (!GbtPackLoader.TryParseManifestBytes(manifestBytes, _pluginVersion, out m, out err)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, err);
                newVersion = m.Version;
                if (packId != null && !string.Equals(m.Id, packId, StringComparison.Ordinal))
                    throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源目录中的标准包为“" + m.Id + "”，与已绑定的“" + packId + "”不一致；如需换包请重新选择源。");
                packId = m.Id;
                string packDir = Path.Combine(CacheRoot, packId);

                // 3) compare with the local pointer.
                Pointer start;
                if (!TryReadPointer(packId, out start, out err)) throw new SyncFailure(GbtPackSyncStatus.Failed, err);
                GbtStandardPack verifiedPack = null;
                string verifiedId = null;
                if (start != null)
                {
                    prevVersion = start.Version;
                    if (m.Version < start.Version)
                        throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源版本 " + m.Version + " 低于本地缓存版本 " + start.Version + "，自动同步不降级。");
                    if (m.Version == start.Version && manifestSha != start.ManifestSha256)
                        throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源与本地缓存版本同为 " + m.Version + " 但内容不同；请递增标准包版本后重新发布。");
                    string e2;
                    if (TryLoadSnapshot(packId, start.CurrentSnapshotId, start.ManifestSha256, start.Version, out verifiedPack, out e2))
                    {
                        verifiedId = start.CurrentSnapshotId;
                        if (m.Version == start.Version)
                            return new GbtPackSyncResult(GbtPackSyncStatus.Unchanged, verifiedPack, GbtPackSyncResult.SourceSynced, null, 0, 0, verifiedId, prevVersion, newVersion);
                    }
                    else if (start.PreviousSnapshotId.Length > 0 && TryLoadSnapshot(packId, start.PreviousSnapshotId, null, null, out verifiedPack, out e2))
                        verifiedId = start.PreviousSnapshotId;
                }

                // 4) stage into an exclusive run directory.
                stagingDir = Path.Combine(packDir, "staging", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingDir);
                File.WriteAllBytes(Path.Combine(stagingDir, GbtPackLoader.ManifestFileName), manifestBytes);
                string verifiedDir = verifiedId == null ? null : SnapshotDir(packId, verifiedId);
                foreach (GbtPackFile f in m.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    string target;
                    if (!GbtPackLoader.TryResolveFile(stagingDir, f.Path, out target, out err)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, err);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    string local;
                    if (CanReuse(verifiedPack, verifiedDir, f, out local))
                    {
                        File.Copy(local, target, false);
                        reused++;
                    }
                    else
                    {
                        long cap = Array.IndexOf(GbtPackLoader.CoreFiles, f.Path) >= 0 ? GbtPackLoader.MaxJsonBytes : GbtPackLoader.MaxResourceBytes;
                        File.WriteAllBytes(target, ReadSource(src, f.Path, cap));
                        copied++;
                    }
                    if (GbtPackLoader.ComputeSha256(target) != f.Sha256)
                        throw new SyncFailure(GbtPackSyncStatus.InvalidSource, f.Path + "：SHA-256 校验失败（源文件已被修改或损坏）。");
                }
                GbtStandardPack staged;
                if (!GbtPackLoader.TryLoad(stagingDir, _pluginVersion, out staged, out err)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, err);
                if (GbtPackLoader.ComputeSha256(ReadSource(src, GbtPackLoader.ManifestFileName, GbtPackLoader.MaxJsonBytes)) != manifestSha)
                    throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源 manifest.json 在同步期间发生变化，已放弃本轮同步。");

                // 5) publish: fence, move, mutex, pointer.
                ct.ThrowIfCancellationRequested();
                if (gate.IsSealed) throw new OperationCanceledException();
                string snapshotId = NewSnapshotId(m.Version);
                ownSnapshotDir = SnapshotDir(packId, snapshotId);
                Directory.CreateDirectory(Path.GetDirectoryName(ownSnapshotDir));
                Directory.Move(stagingDir, ownSnapshotDir);
                stagingDir = null;

                using (Mutex mutex = AcquireMutex("|" + packId))
                {
                    if (mutex == null) throw new SyncFailure(GbtPackSyncStatus.Busy, "其他进程正在发布标准包“" + packId + "”。");
                    try
                    {
                        Action<string> hook = BeforeCommitPointerHook;
                        if (hook != null) hook(packId);
                        if (!gate.TryEnterCommit()) throw new OperationCanceledException();

                        Pointer now;
                        if (!TryReadPointer(packId, out now, out err))
                            throw new SyncFailure(GbtPackSyncStatus.Failed, err + "（不会覆盖损坏的指针文件）");
                        if (now != null && now.Version >= m.Version && !(start != null && now.CurrentSnapshotId == start.CurrentSnapshotId && now.Version == m.Version))
                        {
                            if (now.Version == m.Version && now.ManifestSha256 == manifestSha)
                            {
                                TryDeleteDir(ownSnapshotDir);
                                ownSnapshotDir = null;
                                // V15-S2b: bind to the surviving winner snapshot, never to our deleted candidate.
                                GbtStandardPack winner; string e4;
                                if (!TryLoadSnapshot(packId, now.CurrentSnapshotId, now.ManifestSha256, now.Version, out winner, out e4))
                                    throw new SyncFailure(GbtPackSyncStatus.Failed, "其他任务发布的快照无法校验：" + e4);
                                return new GbtPackSyncResult(GbtPackSyncStatus.Unchanged, winner, GbtPackSyncResult.SourceSynced, null, copied, reused, now.CurrentSnapshotId, prevVersion, newVersion);
                            }
                            throw new SyncFailure(now.Version == m.Version ? GbtPackSyncStatus.InvalidSource : GbtPackSyncStatus.Failed,
                                "本地缓存已由其他任务发布版本 " + now.Version + "，本轮不回退指针。");
                        }

                        string previous = "";
                        GbtStandardPack ignored; string e3;
                        if (now != null && TryLoadSnapshot(packId, now.CurrentSnapshotId, now.ManifestSha256, now.Version, out ignored, out e3)) previous = now.CurrentSnapshotId;
                        else if (now != null && now.PreviousSnapshotId.Length > 0 && TryLoadSnapshot(packId, now.PreviousSnapshotId, null, null, out ignored, out e3)) previous = now.PreviousSnapshotId;

                        string json = "{\"schemaVersion\":1,\"packId\":" + Quote(packId) + ",\"currentSnapshotId\":" + Quote(snapshotId) +
                            ",\"previousSnapshotId\":" + Quote(previous) + ",\"version\":" + Quote(m.Version.ToString(3)) +
                            ",\"manifestSha256\":" + Quote(manifestSha) + "}";
                        AtomicWrite(Path.Combine(packDir, CurrentFile), json);
                        ownSnapshotDir = null; // published
                    }
                    finally { mutex.ReleaseMutex(); }
                }
                return new GbtPackSyncResult(GbtPackSyncStatus.Updated, staged.WithSnapshotRoot(SnapshotDir(packId, snapshotId)),
                    GbtPackSyncResult.SourceSynced, null, copied, reused, snapshotId, prevVersion, newVersion);
            }
            catch (SyncFailure ex) { return Fallback(ex.Status, ex.Message, packId, prevVersion, newVersion); }
            catch (OperationCanceledException)
            {
                return gate.IsSealed
                    ? Fallback(GbtPackSyncStatus.TimedOut, "同步已超时或被取代，未发布任何变更。", packId, prevVersion, newVersion)
                    : Fallback(GbtPackSyncStatus.Failed, "同步已取消，未发布任何变更。", packId, prevVersion, newVersion);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Fallback(GbtPackSyncStatus.Failed, "同步失败（已保留现有缓存）：" + ex.Message, packId, prevVersion, newVersion);
            }
            finally
            {
                if (stagingDir != null) TryDeleteDir(stagingDir);
                if (ownSnapshotDir != null) TryDeleteDir(ownSnapshotDir); // own, never-published candidate
                if (sourceKey != null) lock (_runningSources) _runningSources.Remove(sourceKey);
            }
        }

        private static bool CanReuse(GbtStandardPack verified, string verifiedDir, GbtPackFile f, out string local)
        {
            local = null;
            if (verified == null) return false;
            bool listed = false;
            foreach (GbtPackFile old in verified.Manifest.Files)
                if (old.Path == f.Path && old.Sha256 == f.Sha256) listed = true;
            string err;
            return listed && GbtPackLoader.TryResolveFile(verifiedDir, f.Path, out local, out err) && File.Exists(local)
                && GbtPackLoader.ComputeSha256(local) == f.Sha256;
        }

        private byte[] ReadSource(string src, string relativePath, long cap)
        {
            string full, err;
            if (!GbtPackLoader.TryResolveFile(src, relativePath, out full, out err)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, err);
            Func<string, string, byte[]> reader = SourceFileReaderOverride;
            byte[] bytes;
            if (reader != null) bytes = reader(src, relativePath);
            else
            {
                if (!File.Exists(full)) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源缺少文件：" + relativePath);
                if (new FileInfo(full).Length > cap) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, relativePath + "：文件超过大小上限。");
                bytes = File.ReadAllBytes(full);
            }
            if (bytes == null) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, "源缺少文件：" + relativePath);
            if (bytes.LongLength > cap) throw new SyncFailure(GbtPackSyncStatus.InvalidSource, relativePath + "：文件超过大小上限。");
            return bytes;
        }

        private GbtPackSyncResult Fallback(GbtPackSyncStatus status, string error, string packId, Version prev, Version next)
        {
            GbtStandardPack pack = null; string sid = null, e; bool fb;
            if (packId != null && GbtPackLoader.IsValidPackId(packId) && TryLoadCurrent(packId, out pack, out sid, out fb, out e))
                return new GbtPackSyncResult(status, pack, GbtPackSyncResult.SourceCache, error, 0, 0, sid, prev, next);
            return new GbtPackSyncResult(status, null, GbtPackSyncResult.SourceBuiltin, error, 0, 0, null, prev, next);
        }

        // ------------------------------------------------------------------ pointer & snapshots

        /// <summary>true + null pointer when current.json does not exist; false when it is corrupt (left untouched).</summary>
        private bool TryReadPointer(string packId, out Pointer pointer, out string error)
        {
            pointer = null;
            error = null;
            if (packId == null || !GbtPackLoader.IsValidPackId(packId)) { error = "标准包 id“" + packId + "”无效。"; return false; }
            string path = Path.Combine(CacheRoot, packId, CurrentFile);
            try
            {
                if (!File.Exists(path)) return true;
                IDictionary<string, object> o = ReadJson(path);
                var p = new Pointer
                {
                    PackId = Str(o, "packId"), CurrentSnapshotId = Str(o, "currentSnapshotId"),
                    PreviousSnapshotId = Str(o, "previousSnapshotId"), ManifestSha256 = Str(o, "manifestSha256"),
                };
                string v = Str(o, "version");
                Version parsed;
                if (!IsSchema1(o) || p.PackId != packId || !IsSafeSnapshotId(p.CurrentSnapshotId) || p.PreviousSnapshotId == null ||
                    (p.PreviousSnapshotId.Length > 0 && !IsSafeSnapshotId(p.PreviousSnapshotId)) || !IsLowerSha(p.ManifestSha256) ||
                    v == null || v.Split('.').Length != 3 || !Version.TryParse(v, out parsed))
                    throw new InvalidDataException("字段缺失、类型错误或快照 ID 不安全。");
                p.Version = parsed;
                pointer = p;
                return true;
            }
            catch (Exception ex) when (IsIo(ex))
            {
                error = packId + "\\" + CurrentFile + " 已损坏或不可读（文件保持原样）：" + ex.Message;
                return false;
            }
        }

        private bool TryLoadSnapshot(string packId, string snapshotId, string manifestSha, Version version, out GbtStandardPack pack, out string error)
        {
            pack = null;
            error = null;
            try
            {
                if (!IsSafeSnapshotId(snapshotId)) { error = "快照 ID 不安全。"; return false; }
                string dir = SnapshotDir(packId, snapshotId);
                if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) { error = "快照目录不存在或是链接。"; return false; }
                if (manifestSha != null && GbtPackLoader.ComputeSha256(Path.Combine(dir, GbtPackLoader.ManifestFileName)) != manifestSha)
                { error = "manifest.json 摘要与指针不符。"; return false; }
                if (!GbtPackLoader.TryLoad(dir, _pluginVersion, out pack, out error)) return false;
                if (pack.Manifest.Id != packId || (version != null && pack.Manifest.Version != version))
                { pack = null; error = "快照的包 ID 或版本与指针不符。"; return false; }
                pack = pack.WithSnapshotRoot(dir); // V15-S2b: resources resolve only inside this verified snapshot
                return true;
            }
            catch (Exception ex) when (IsIo(ex)) { pack = null; error = ex.Message; return false; }
        }

        private string SnapshotDir(string packId, string snapshotId) { return Path.Combine(CacheRoot, packId, "snapshots", snapshotId); }

        private static string NewSnapshotId(Version v)
        {
            return "v" + v.ToString(3) + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        internal static bool IsSafeSnapshotId(string id)
        {
            // Same single-segment charset/device-name rule as pack ids (1-64 chars), plus no trailing dot.
            return id != null && !id.EndsWith(".", StringComparison.Ordinal) && GbtPackLoader.IsValidPackId(id);
        }

        // ------------------------------------------------------------------ raw snapshot/restore (installer transactions)

        internal string SelectionPath { get { return Path.Combine(CacheRoot, SelectionFile); } }

        internal string PointerPath(string packId)
        {
            if (!GbtPackLoader.IsValidPackId(packId)) throw new ArgumentException("标准包 id“" + packId + "”无效。", "packId");
            return Path.Combine(CacheRoot, packId, CurrentFile);
        }

        /// <summary>Exact bytes of selection.json; false when it is corrupt, unreadable or a link.</summary>
        internal bool TrySnapshotRawSelection(out bool existed, out byte[] rawBytes, out string error)
        {
            GbtPackSelection ignored;
            if (TryReadRaw(SelectionPath, out existed, out rawBytes, out error) && TryLoadSelection(out ignored, out error)) return true;
            existed = false;
            rawBytes = null;
            return false;
        }

        /// <summary>Exact bytes of &lt;packId&gt;\current.json; false when it is corrupt, unreadable or behind a link.</summary>
        internal bool TrySnapshotRawPointer(string packId, out bool existed, out byte[] rawBytes, out string error)
        {
            existed = false;
            rawBytes = null;
            Pointer ignored;
            if (!TryReadPointer(packId, out ignored, out error)) return false;
            return TryReadRaw(PointerPath(packId), out existed, out rawBytes, out error);
        }

        internal bool TryRestoreRawSelection(bool shouldExist, byte[] targetBytes, byte[] expectedCurrentBytes, out bool drifted, out string error)
        {
            return TryRestoreRaw(SelectionPath, "|selection", shouldExist, targetBytes, expectedCurrentBytes, out drifted, out error);
        }

        internal bool TryRestoreRawPointer(string packId, bool shouldExist, byte[] targetBytes, byte[] expectedCurrentBytes, out bool drifted, out string error)
        {
            return TryRestoreRaw(PointerPath(packId), "|" + packId, shouldExist, targetBytes, expectedCurrentBytes, out drifted, out error);
        }

        /// <summary>null stands for "file absent".</summary>
        internal static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool TryReadRaw(string path, out bool existed, out byte[] bytes, out string error)
        {
            existed = false;
            bytes = null;
            error = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (Directory.Exists(path) || (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) ||
                    (Path.GetFileName(path) == CurrentFile && Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0))
                { error = path + " 是目录、链接或挂载点，拒绝接管。"; return false; }
                if (!File.Exists(path)) return true;
                if (new FileInfo(path).Length > 64 * 1024) { error = path + " 文件过大。"; return false; }
                bytes = File.ReadAllBytes(path);
                existed = true;
                return true;
            }
            catch (Exception ex) when (IsIo(ex)) { error = "读取 " + path + " 失败：" + ex.Message; return false; }
        }

        /// <summary>
        /// Puts the target state back only while the file still holds <paramref name="expectedCurrentBytes"/>; a file
        /// already in the target state is success, anything else is drift and is left untouched.
        /// </summary>
        private bool TryRestoreRaw(string path, string mutexSuffix, bool shouldExist, byte[] targetBytes, byte[] expectedCurrentBytes,
            out bool drifted, out string error)
        {
            drifted = false;
            error = null;
            if (shouldExist && targetBytes == null) { error = "缺少 " + path + " 的还原内容。"; return false; }
            try
            {
                using (Mutex m = AcquireMutex(mutexSuffix))
                {
                    if (m == null) { error = "其他进程正在写入 " + path + "。"; return false; }
                    try
                    {
                        bool existed; byte[] current;
                        if (!TryReadRaw(path, out existed, out current, out error)) return false;
                        byte[] target = shouldExist ? targetBytes : null;
                        if (SameBytes(current, target)) return true;
                        if (!SameBytes(current, expectedCurrentBytes))
                        {
                            drifted = true;
                            error = path + " 已被其他程序或用户修改，保留现状未覆盖。";
                            return false;
                        }
                        if (target == null) File.Delete(path);
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(path));
                            AtomicWrite(path, target);
                        }
                        return true;
                    }
                    finally { m.ReleaseMutex(); }
                }
            }
            catch (Exception ex) when (IsIo(ex)) { error = "还原 " + path + " 失败：" + ex.Message; return false; }
        }

        // ------------------------------------------------------------------ IO helpers

        private Mutex AcquireMutex(string suffix)
        {
            string key = GbtPackLoader.ComputeSha256(Encoding.UTF8.GetBytes(CacheRoot.TrimEnd('\\', '/').ToUpperInvariant() + suffix));
            var mutex = new Mutex(false, @"Local\GBTools.Pack." + key);
            bool acquired;
            try { acquired = mutex.WaitOne(MutexWait); }
            catch (AbandonedMutexException) { acquired = true; }
            if (acquired) return mutex;
            mutex.Dispose();
            return null;
        }

        private static void AtomicWrite(string path, string content)
        {
            AtomicWrite(path, new UTF8Encoding(false).GetBytes(content));
        }

        private static void AtomicWrite(string path, byte[] bytes)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch
            {
                try { File.Delete(tmp); } catch (Exception ex) when (IsIo(ex)) { }
                throw;
            }
        }

        private static IDictionary<string, object> ReadJson(string path)
        {
            if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("文件过大。");
            IDictionary<string, object> o; string err;
            if (!GbtJson.TryParsePackBytes(File.ReadAllBytes(path), out o, out err)) throw new InvalidDataException(err);
            return o;
        }

        private static bool IsSchema1(IDictionary<string, object> o)
        {
            object v;
            return o.TryGetValue("schemaVersion", out v) && v is long && (long)v == 1;
        }

        private static string Str(IDictionary<string, object> o, string key)
        {
            object v;
            return o.TryGetValue(key, out v) ? v as string : null;
        }

        private static bool IsLowerSha(string s)
        {
            if (s == null || s.Length != 64) return false;
            foreach (char c in s) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        internal static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) when (IsIo(ex)) { }
        }

        internal static bool IsIo(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException ||
                ex is System.Security.SecurityException || ex is InvalidDataException;
        }
    }
}
