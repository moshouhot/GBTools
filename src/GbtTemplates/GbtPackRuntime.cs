using System;
using System.Threading;
using System.Threading.Tasks;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S1b: process-wide owner of the active standard pack. <see cref="Current"/> only changes on the
    /// calling (command/UI) thread through explicit user actions or <see cref="TryApplyPendingResult"/>;
    /// background syncs only produce data. A generation counter plus a per-sync commit gate makes sure a
    /// superseded or timed-out sync can never publish into the runtime or the selection.
    /// </summary>
    internal sealed class GbtPackRuntime
    {
        private static readonly Lazy<GbtPackRuntime> DefaultInstance = new Lazy<GbtPackRuntime>(
            () => new GbtPackRuntime(new GbtPackCache(GbtPackCache.DefaultCacheRoot)), LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly object _lock = new object();
        private long _generation;
        private bool _initialized;
        private GbtPackSelection _selection = GbtPackSelection.CreateBuiltin();
        private GbtStandardPack _current;
        /// <summary>R1-03: snapshot id behind <see cref="_current"/> (null for builtin-gb).</summary>
        private string _currentSnapshotId;
        private string _kind = GbtPackSyncResult.SourceBuiltin;
        private Task<GbtPackSyncResult> _inflight;
        private GbtPackCommitGate _inflightGate;
        private GbtPackSyncResult _pending;
        private long _pendingGeneration;
        private GbtPackSyncResult _lastSync;
        private string _lastError;

        public GbtPackRuntime(GbtPackCache cache)
        {
            if (cache == null) throw new ArgumentNullException("cache");
            Cache = cache;
            _current = GbtStandardPack.CreateBuiltin();
        }

        public static GbtPackRuntime Default { get { return DefaultInstance.Value; } }

        // V15-S1c: per-async-flow override (self-test, unit tests). Never shared across parallel test flows.
        private static readonly AsyncLocal<GbtStandardPack> ScopeOverride = new AsyncLocal<GbtStandardPack>();

        /// <summary>
        /// V15-S1c: the pack the static catalogs/settings/drawing code should use right now: the innermost
        /// <see cref="UsePackScope"/> override of this async flow, else <see cref="Default"/>.Current.
        /// </summary>
        internal static GbtStandardPack EffectivePack
        {
            get
            {
                GbtStandardPack scoped = ScopeOverride.Value;
                return scoped ?? Default.Current;
            }
        }

        /// <summary>
        /// V15-S1c: makes <paramref name="pack"/> the <see cref="EffectivePack"/> of the current async flow until the
        /// returned scope is disposed; disposal restores the previous (possibly outer) override. Nested scopes and
        /// exception exits unwind correctly; parallel flows (xUnit) do not see each other's scopes.
        /// </summary>
        internal static IDisposable UsePackScope(GbtStandardPack pack)
        {
            if (pack == null) throw new ArgumentNullException("pack");
            GbtStandardPack previous = ScopeOverride.Value;
            ScopeOverride.Value = pack;
            return new PackScope(previous);
        }

        private sealed class PackScope : IDisposable
        {
            private readonly GbtStandardPack _previous;
            private int _disposed;

            public PackScope(GbtStandardPack previous) { _previous = previous; }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                ScopeOverride.Value = _previous;
            }
        }

        /// <summary>
        /// Raised after the pack or its sync state changed, outside the lock and possibly on a worker thread.
        /// </summary>
        public event Action StateChanged;

        private void RaiseStateChanged()
        {
            Action handlers = StateChanged;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                try { handler(); }
                catch (Exception ex) { GbtLog.Warn("标准包状态通知失败：" + ex.Message); }
            }
        }

        public GbtPackCache Cache { get; private set; }
        public GbtStandardPack Current { get { lock (_lock) return _current; } }
        /// <summary>"builtin", "cache" or "synced".</summary>
        public string ActiveSourceKind { get { lock (_lock) return _kind; } }
        public string ActivePackId { get { lock (_lock) return _selection.ActivePackId; } }
        public string ConfiguredSourceRoot { get { lock (_lock) return _selection.SourceRoot; } }
        public string BoundPackId { get { lock (_lock) return _selection.BoundPackId; } }
        public GbtPackSyncResult LastSyncResult { get { lock (_lock) return _lastSync; } }
        public string LastError { get { lock (_lock) return _lastError; } }
        public bool IsInitialized { get { lock (_lock) return _initialized; } }
        internal bool HasPendingResult { get { lock (_lock) return _pending != null; } }
        internal bool IsSyncRunning { get { lock (_lock) return _inflight != null && !_inflight.IsCompleted; } }

        /// <summary>Loads selection.json and the active cached snapshot (local disk only; never touches the source).</summary>
        public void EnsureInitialized()
        {
            lock (_lock)
            {
                if (_initialized) return;
                _initialized = true;
                GbtPackSelection sel; string err;
                if (!Cache.TryLoadSelection(out sel, out err)) _lastError = err;
                _selection = sel;
                if (sel.IsBuiltin) return;

                GbtStandardPack pack; string sid; bool fellBack;
                if (Cache.TryLoadCurrent(sel.ActivePackId, out pack, out sid, out fellBack, out err))
                {
                    _current = pack;
                    _currentSnapshotId = sid;
                    _kind = GbtPackSyncResult.SourceCache;
                    if (fellBack) _lastError = err;
                }
                else _lastError = err + "；已使用内置标准包。";
            }
        }

        /// <summary>
        /// Single-flight background sync of the bound source (only while the bound pack is active). An Updated
        /// result is parked as pending for <see cref="TryApplyPendingResult"/>; Current is never touched here.
        /// </summary>
        public bool StartBackgroundSyncIfConfigured(TimeSpan timeout, out Task completion)
        {
            EnsureInitialized();
            lock (_lock)
            {
                if (_inflight != null && !_inflight.IsCompleted) { completion = _inflight; return false; }
                if (!IsSyncConfiguredLocked()) { completion = Task.FromResult(0); return false; }
                long gen;
                Task<GbtPackSyncResult> task = StartLocked(timeout, CancellationToken.None, out gen);
                completion = task.ContinueWith(t =>
                    {
                        lock (_lock) CompleteLocked(t, gen, false);
                        RaiseStateChanged();
                    },
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            RaiseStateChanged();
            return true;
        }

        /// <summary>Applies a parked Updated result if it still belongs to the current generation (else discards it).</summary>
        public bool TryApplyPendingResult(out GbtPackSyncResult applied)
        {
            applied = null;
            lock (_lock)
            {
                if (_pending == null) return false;
                GbtPackSyncResult p = _pending;
                _pending = null;
                if (_pendingGeneration == _generation && _selection.ActivePackId == p.Pack.Manifest.Id)
                {
                    _current = p.Pack;
                    _currentSnapshotId = p.SnapshotId;
                    _kind = GbtPackSyncResult.SourceSynced;
                    applied = p;
                }
            }
            RaiseStateChanged();
            return applied != null;
        }

        public bool TryActivateBuiltin(out string error)
        {
            EnsureInitialized();
            lock (_lock)
            {
                SupersedeLocked();
                var sel = new GbtPackSelection(GbtStandardPack.BuiltinId, _selection.SourceRoot, _selection.BoundPackId);
                // R1-02: a refused/failed save (e.g. corrupt selection.json) changes no runtime state.
                if (!Cache.TrySaveSelection(sel, out error)) return false;
                _selection = sel;
                _current = GbtStandardPack.CreateBuiltin();
                _currentSnapshotId = null;
                _kind = GbtPackSyncResult.SourceBuiltin;
                _lastError = null;
            }
            RaiseStateChanged();
            return true;
        }

        /// <summary>Validates the cached pack first; switching away from the bound pack forgets the source binding.</summary>
        public bool TryActivateCached(string packId, out string error)
        {
            EnsureInitialized();
            if (packId == GbtStandardPack.BuiltinId) return TryActivateBuiltin(out error);
            GbtStandardPack pack; string sid; bool fellBack;
            if (!GbtPackLoader.IsValidPackId(packId)) { error = "标准包 id“" + packId + "”无效。"; return false; }
            if (!Cache.TryLoadCurrent(packId, out pack, out sid, out fellBack, out error)) return false;
            string warning = fellBack ? error : null;
            lock (_lock)
            {
                SupersedeLocked();
                var sel = packId == _selection.BoundPackId
                    ? new GbtPackSelection(packId, _selection.SourceRoot, _selection.BoundPackId)
                    : new GbtPackSelection(packId, "", "");
                if (!Cache.TrySaveSelection(sel, out error)) return false; // R1-02: no state change on failure
                _selection = sel;
                _current = pack;
                _currentSnapshotId = sid;
                _kind = GbtPackSyncResult.SourceCache;
                _lastError = warning;
                error = warning;
            }
            RaiseStateChanged();
            return true;
        }

        /// <summary>
        /// Synchronously binds a (possibly UNC) source. Only a successful sync persists the selection and replaces
        /// Current; any failure leaves both untouched and returns the runtime's current pack.
        /// </summary>
        public GbtPackSyncResult BindAndSyncSource(string sourceRoot, TimeSpan timeout, CancellationToken cancellationToken)
        {
            GbtPackSyncResult result = BindAndSyncCore(sourceRoot, timeout, cancellationToken);
            RaiseStateChanged();
            return result;
        }

        private GbtPackSyncResult BindAndSyncCore(string sourceRoot, TimeSpan timeout, CancellationToken cancellationToken)
        {
            EnsureInitialized();
            long gen;
            var gate = new GbtPackCommitGate();
            lock (_lock)
            {
                SupersedeLocked();
                gen = _generation;
                _inflightGate = gate;
            }
            GbtPackSyncResult r = Cache.SyncAsync(sourceRoot, null, timeout, cancellationToken, gate).GetAwaiter().GetResult();
            lock (_lock)
            {
                if (_inflightGate == gate) _inflightGate = null;
                if (gen != _generation) return r.WithPack(_current, _kind); // superseded by a newer user action
                if (r.Succeeded)
                {
                    string id = r.Pack.Manifest.Id, err;
                    var sel = new GbtPackSelection(id, sourceRoot.Trim(), id);
                    if (!Cache.TrySaveSelection(sel, out err))
                    {
                        // R1-02: the pack is NOT activated; selection/current/kind stay as they were.
                        r = new GbtPackSyncResult(GbtPackSyncStatus.Failed, _current, _kind, err, r.CopiedFiles, r.ReusedFiles,
                            r.SnapshotId, r.PreviousVersion, r.NewVersion);
                        _lastSync = r;
                        _lastError = err;
                        return r;
                    }
                    _selection = sel;
                    _current = r.Pack;
                    _currentSnapshotId = r.SnapshotId;
                    _kind = GbtPackSyncResult.SourceSynced;
                    _lastSync = r;
                    _lastError = null;
                    return r;
                }
                r = r.WithPack(_current, _kind);
                _lastSync = r;
                _lastError = r.Error;
                return r;
            }
        }

        /// <summary>
        /// Single-flight sync of the bound source (expectedPackId = BoundPackId). Applies an Updated result on the
        /// completion thread only if no user action happened meanwhile; prefer background sync + pending at command boundaries.
        /// </summary>
        public async Task<GbtPackSyncResult> SyncConfiguredAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            EnsureInitialized();
            Task<GbtPackSyncResult> task;
            long gen;
            lock (_lock)
            {
                if (_inflight != null && !_inflight.IsCompleted)
                    return new GbtPackSyncResult(GbtPackSyncStatus.Busy, _current, _kind, "已有同步任务在进行中。", 0, 0, null, null, null);
                if (!IsSyncConfiguredLocked())
                {
                    GbtPackSyncStatus s = _kind == GbtPackSyncResult.SourceBuiltin ? GbtPackSyncStatus.UsingBuiltin : GbtPackSyncStatus.UsingCached;
                    return new GbtPackSyncResult(s, _current, _kind, "当前标准包未绑定源目录。", 0, 0, null, null, null);
                }
                task = StartLocked(timeout, cancellationToken, out gen);
            }
            RaiseStateChanged();
            try { await task.ConfigureAwait(false); }
            catch (Exception) { /* surfaced by CompleteLocked */ }
            GbtPackSyncResult result;
            lock (_lock) result = CompleteLocked(task, gen, true);
            RaiseStateChanged();
            return result;
        }

        /// <summary>
        /// V15-S1c (GBTPACKSYNC): bounded synchronous sync of the bound source. The sync itself runs on a worker,
        /// but the result is applied to Current on the CALLING (command) thread after the bounded wait, so no
        /// background thread ever publishes. Unconfigured/busy cases return without starting anything.
        /// </summary>
        public GbtPackSyncResult SyncConfiguredAndApply(TimeSpan timeout, CancellationToken cancellationToken)
        {
            EnsureInitialized();
            Task<GbtPackSyncResult> task;
            long gen;
            lock (_lock)
            {
                if (_inflight != null && !_inflight.IsCompleted)
                    return new GbtPackSyncResult(GbtPackSyncStatus.Busy, _current, _kind, "已有同步任务在进行中。", 0, 0, null, null, null);
                if (!IsSyncConfiguredLocked())
                {
                    GbtPackSyncStatus s = _kind == GbtPackSyncResult.SourceBuiltin ? GbtPackSyncStatus.UsingBuiltin : GbtPackSyncStatus.UsingCached;
                    return new GbtPackSyncResult(s, _current, _kind, "当前标准包未绑定源目录。", 0, 0, null, null, null);
                }
                task = StartLocked(timeout, cancellationToken, out gen);
            }
            try { task.Wait(); }
            catch (AggregateException) { /* surfaced by CompleteLocked */ }
            GbtPackSyncResult result;
            lock (_lock) result = CompleteLocked(task, gen, true);
            RaiseStateChanged();
            return result;
        }

        // ------------------------------------------------------------------ internals (call under _lock)

        private bool IsSyncConfiguredLocked()
        {
            return !_selection.IsBuiltin && _selection.SourceRoot.Length > 0 && _selection.ActivePackId == _selection.BoundPackId;
        }

        private Task<GbtPackSyncResult> StartLocked(TimeSpan timeout, CancellationToken ct, out long gen)
        {
            gen = _generation;
            _inflightGate = new GbtPackCommitGate();
            _inflight = Cache.SyncAsync(_selection.SourceRoot, _selection.BoundPackId, timeout, ct, _inflightGate);
            return _inflight;
        }

        private GbtPackSyncResult CompleteLocked(Task<GbtPackSyncResult> task, long gen, bool applyNow)
        {
            if (_inflight == task) { _inflight = null; _inflightGate = null; }
            GbtPackSyncResult r = task.Status == TaskStatus.RanToCompletion
                ? task.Result
                : new GbtPackSyncResult(GbtPackSyncStatus.Failed, null, null,
                    "同步任务异常：" + (task.Exception != null ? task.Exception.GetBaseException().Message : "已取消"), 0, 0, null, null, null);
            if (gen != _generation) return r.WithPack(_current, _kind); // superseded: never publish
            if (r.Succeeded && r.Pack != null && r.Pack.Manifest.Id == _selection.ActivePackId)
            {
                // R1-03: "Unchanged" only means the CACHE already holds the source version. If another process
                // published it, this runtime still runs an older snapshot: converge as an effective update.
                bool runtimeChanged = _current.IsBuiltin
                    || !string.Equals(r.SnapshotId, _currentSnapshotId, StringComparison.Ordinal)
                    || r.Pack.Manifest.Version != _current.Manifest.Version;
                if (r.Status == GbtPackSyncStatus.Updated || runtimeChanged)
                {
                    var effective = new GbtPackSyncResult(GbtPackSyncStatus.Updated, r.Pack, GbtPackSyncResult.SourceSynced, null,
                        r.CopiedFiles, r.ReusedFiles, r.SnapshotId, _current.IsBuiltin ? null : _current.Manifest.Version,
                        r.Pack.Manifest.Version);
                    if (applyNow)
                    {
                        _current = effective.Pack;
                        _currentSnapshotId = effective.SnapshotId;
                        _kind = GbtPackSyncResult.SourceSynced;
                        _pending = null;
                    }
                    else
                    {
                        _pending = effective;
                        _pendingGeneration = gen;
                    }
                    _lastSync = effective;
                    _lastError = null;
                    return effective;
                }
            }
            r = r.WithPack(_current, _kind);
            _lastSync = r;
            if (!r.Succeeded) _lastError = r.Error;
            return r;
        }

        /// <summary>A user action invalidates every older sync: bump the generation, fence the commit, drop pending.</summary>
        private void SupersedeLocked()
        {
            _generation++;
            if (_inflightGate != null) _inflightGate.TrySealTimeout();
            _pending = null;
        }
    }
}
