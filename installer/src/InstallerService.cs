using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GBToolsInstaller
{
    /// <summary>Transactional install / update / conflict-replace / uninstall / recover of HKCU ...\Applications\GBTools.
    /// Invariant: pending.json (full Before/After for all targets) exists on disk before the first registry write.</summary>
    internal sealed class InstallerService
    {
        public const string Description = "GBTools 国标标注模板";
        public const string PendingBlockedMessage = "存在未完成事务，请先执行恢复 (recover --apply)。";
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
        private readonly IRegistryStore _registry;
        private readonly Func<string, bool> _exeValidator;
        private PackBindingService _packBinding;

        public InstallerService(string baseDir, string demoDir = null, IRegistryStore registryOverride = null, Func<string, bool> exeValidatorOverride = null)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) throw new ArgumentException("baseDir is required.", nameof(baseDir));
            BaseDir = Path.GetFullPath(baseDir);
            // Only demoDir == null means live. Any non-null value must be a usable directory path (fail closed, never coerced to live).
            if (demoDir != null)
            {
                string bad = ValidateDemoDir(demoDir);
                if (bad != null) throw new ArgumentException(bad, nameof(demoDir));
                DemoDir = Path.GetFullPath(demoDir);
            }
            _registry = registryOverride ?? (DemoDir != null ? (IRegistryStore)new FileRegistryStore(DemoDir) : new NativeRegistryStore());
            _exeValidator = exeValidatorOverride ?? (DemoDir != null ? DemoEnvironment.IsDemoExecutable : (Func<string, bool>)null);
            State = new InstallerState(DemoDir);
        }

        /// <summary>Test seam: a pack service with injected IO.</summary>
        internal InstallerService(string baseDir, string demoDir, IRegistryStore registryOverride,
            Func<string, bool> exeValidatorOverride, PackBindingService packBindingOverride)
            : this(baseDir, demoDir, registryOverride, exeValidatorOverride)
        {
            _packBinding = packBindingOverride;
        }

        public string BaseDir { get; }
        public string DemoDir { get; }
        public InstallerState State { get; }
        internal IRegistryStore Registry => _registry;

        /// <summary>Test seam: runs right before the commit point.</summary>
        internal Action BeforeSaveStateHook { get; set; }

        // Created on first use: operations without a pack never touch pack roots. The roots follow demoDir.
        private PackBindingService Packs =>
            _packBinding ?? (_packBinding = new PackBindingService(State.PackCacheRoot, State.PackSourceRoot));

        public PackBindingRecord GetPackBinding() => State.LoadState().PackBinding;

        internal const string EmptyDemoDirMessage = "Demo directory cannot be empty or whitespace.";

        /// <summary>Shared --demo-dir validation (GUI, CLI and service). Returns an error message, or null when the path is usable.</summary>
        internal static string ValidateDemoDir(string demoDir)
        {
            if (string.IsNullOrWhiteSpace(demoDir)) return EmptyDemoDirMessage;
            if (demoDir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "Demo directory contains invalid path characters: " + demoDir;
            string full;
            try { full = Path.GetFullPath(demoDir); }
            catch (Exception ex) { return "Demo directory is not a valid path: " + demoDir + " (" + ex.Message + ")"; }
            if (File.Exists(full)) return "Demo directory points to an existing file, not a directory: " + full;
            return null;
        }

        public static string AppKeyPath(string series, string product) =>
            CadDiscovery.Hkcu + "\\" + CadDiscovery.AutoCadRoot + "\\" + series + "\\" + product + "\\Applications\\" + CadDiscovery.AppKeyName;

        /// <summary>The exact four values GBTools writes.</summary>
        public static RegistryTree BuildRegistration(string loader)
        {
            var t = new RegistryTree();
            t.Values["LOADER"] = RegValue.Sz(loader);
            t.Values["DESCRIPTION"] = RegValue.Sz(Description);
            t.Values["LOADCTRLS"] = RegValue.DWord(2);
            t.Values["MANAGED"] = RegValue.DWord(1);
            return t;
        }

        /// <summary>Payload inventory only; no registry access.</summary>
        public List<PayloadInfo> GetInfo() => ManagedPayload.Inventory(BaseDir);

        /// <summary>Discovery enriched with receipts: not_installed | registered | update_available | conflict | drift | damaged | uninitialized | residual.</summary>
        public List<CadInstance> DiscoverInstances() => Discover(State.LoadState(), GetInfo());

        private List<CadInstance> Discover(InstallerStateData state, List<PayloadInfo> payloads)
        {
            List<CadInstance> list = CadDiscovery.Discover(_registry, payloads, _exeValidator);
            foreach (CadInstance inst in list)
            {
                PayloadInfo p = payloads.FirstOrDefault(x => Eq(x.TargetId, inst.TargetId));
                inst.PayloadPath = p?.Path;
                inst.PayloadVersion = p != null && p.Valid ? p.Version : null;
                state.Records.TryGetValue(inst.Id, out InstallRecord rec);
                inst.HasReceipt = rec != null;
                inst.ReceiptVersion = rec?.InstalledVersion;
                if (inst.Status == "residual" || inst.Status == "uninitialized") continue;
                if (rec == null)
                {
                    if (inst.Registered) { inst.Status = "conflict"; inst.Reason = "Applications\\GBTools 已存在但没有 GBTools 安装回执（可能由其他程序或手工创建）。"; }
                    continue;
                }
                if (!RegistryTree.Same(_registry.Snapshot(AppKeyPath(inst.Series, inst.Product)), rec.Expected))
                { inst.Status = "drift"; inst.Reason = "Applications\\GBTools 已被外部修改，与上次安装写入的内容不一致。"; }
                else if (!inst.RegisteredValid)
                { inst.Status = "damaged"; inst.Reason = "已注册的插件 DLL 缺失或无效：" + inst.RegisteredLoader; }
                else if (inst.Available && (!inst.RegisteredIsCurrentPayload || !string.Equals(inst.RegisteredVersion, inst.PayloadVersion, StringComparison.Ordinal)))
                { inst.Status = "update_available"; inst.Reason = "安装包版本 " + inst.PayloadVersion + "，当前已注册 " + inst.RegisteredVersion + "（" + inst.RegisteredLoader + "）。"; }
                else inst.Status = "registered";
            }
            return list;
        }

        // ---------------------------------------------------------------- install

        /// <param name="packPath">Optional pack directory or archive; blank leaves any pack binding untouched.</param>
        public OperationPlan PlanInstall(IList<string> ids, bool replace, string packPath = null)
        {
            var plan = new OperationPlan { Command = "install" };
            try { BuildInstallPlan(plan, ids, replace, State.LoadState(), packPath); }
            catch (Exception ex) { plan.Ok = false; plan.Error = ex.Message; }
            return plan;
        }

        private void BuildInstallPlan(OperationPlan plan, IList<string> ids, bool replace, InstallerStateData state, string packPath)
        {
            if (!Precheck(plan, ids)) return;
            List<CadInstance> found = Discover(state, GetInfo());
            foreach (string id in ids)
            {
                var t = new PlanTarget { InstanceId = id };
                plan.Targets.Add(t);
                CadInstance inst = found.FirstOrDefault(i => Eq(i.Id, id));
                if (inst == null) { Refuse(t, "未找到该 AutoCAD 实例：" + id); continue; }
                t.InstanceId = inst.Id; t.Status = inst.Status; t.TargetId = inst.TargetId;
                t.RegistryPath = AppKeyPath(inst.Series, inst.Product);
                t.Loader = inst.PayloadPath; t.PayloadVersion = inst.PayloadVersion; t.RegisteredVersion = inst.RegisteredVersion;
                string action;
                switch (inst.Status)
                {
                    case "not_installed": action = "create"; break;
                    case "registered": case "update_available": case "damaged": action = "update"; break;
                    case "conflict": action = replace ? "replace" : null; break; // unreceipted only: replace backs up Original
                    case "drift": // receipted + externally modified: never replaceable, not even with replace=true
                        Refuse(t, inst.Reason + " GBTools 注册项已被外部修改，安装器不会自动覆盖（包括替换），以免丢失外部修改；请人工检查该注册项。");
                        continue;
                    default: Refuse(t, inst.Reason ?? "该实例当前状态不允许安装：" + inst.Status); continue;
                }
                if (action == null) Refuse(t, inst.Reason + " 不会静默覆盖；如确认覆盖请使用替换 (replace)，原注册项将被备份并在卸载时恢复。");
                else if (!inst.Available) Refuse(t, inst.Reason ?? "安装包中对应插件不可用。");
                else { t.Action = action; t.Allowed = true; }
            }
            Finish(plan, "部分目标不允许安装，未做任何修改。");

            if (string.IsNullOrWhiteSpace(packPath)) return;
            List<string> versions = plan.Targets.Where(t => t.Allowed).Select(t => t.PayloadVersion).ToList();
            if (versions.Count > 0) AttachPack(plan, Packs.PlanBind(packPath, MinVersion(versions), state.PackBinding));
        }

        public OperationResult ApplyInstall(IList<string> ids, bool replace, string packPath = null)
        {
            var result = new OperationResult { Command = "install" };
            var handles = new List<FileStream>();
            try
            {
                using (State.AcquireWriteLock(LockTimeout))
                {
                    InstallerStateData state = State.LoadState();
                    var plan = new OperationPlan { Command = "install" };
                    BuildInstallPlan(plan, ids, replace, state, packPath);
                    result.Targets = plan.Targets;
                    result.Pack = plan.Pack;
                    result.RecoveryRequired = plan.RecoveryRequired;
                    if (!plan.Ok) return Fail(result, plan.Error);

                    var tx = NewTransaction("install");
                    foreach (PlanTarget t in plan.Targets)
                    {
                        // Hold the DLL open (read, share-read: no writer/deleter) and re-validate while held.
                        if (!handles.Any(h => Eq(h.Name, t.Loader)))
                            handles.Add(new FileStream(t.Loader, FileMode.Open, FileAccess.Read, FileShare.Read));
                        PayloadInfo live = ManagedPayload.Inspect(t.Loader, ManagedPayload.Manifest.Targets.First(s => Eq(s.Id, t.TargetId)));
                        if (!live.Valid || live.Version != t.PayloadVersion)
                            return Fail(result, "插件 DLL 在安装前发生变化或无效，未做任何修改：" + t.Loader + " " + live.Reason);
                        state.Records.TryGetValue(t.InstanceId, out InstallRecord rec);
                        RegistryTree before = _registry.Snapshot(t.RegistryPath);
                        tx.Targets.Add(new PendingTargetEntry
                        {
                            InstanceId = t.InstanceId, RegistryPath = t.RegistryPath, Action = t.Action,
                            Before = before, After = BuildRegistration(t.Loader),
                            OriginalForRecord = rec != null ? rec.Original : before, // keep FIRST-install original
                            InstalledVersion = live.Version,
                        });
                    }
                    if (!string.IsNullOrWhiteSpace(packPath))
                    {
                        if (!Packs.PrepareBindChange(packPath, MinVersion(tx.Targets.Select(e => e.InstalledVersion)), state.PackBinding,
                                out PendingPackChange change, out string packError))
                            return Fail(result, packError);
                        tx.PackChange = change;
                    }
                    return Execute(tx, state, result);
                }
            }
            catch (Exception ex) { return Fail(result, ex.Message); }
            finally { foreach (FileStream h in handles) h.Dispose(); }
        }

        // ---------------------------------------------------------------- uninstall

        public OperationPlan PlanUninstall(IList<string> ids)
        {
            var plan = new OperationPlan { Command = "uninstall" };
            try { BuildUninstallPlan(plan, ids, State.LoadState()); }
            catch (Exception ex) { plan.Ok = false; plan.Error = ex.Message; }
            return plan;
        }

        private void BuildUninstallPlan(OperationPlan plan, IList<string> ids, InstallerStateData state)
        {
            if (!Precheck(plan, ids)) return;
            foreach (string id in ids)
            {
                var t = new PlanTarget { InstanceId = id };
                plan.Targets.Add(t);
                if (!state.Records.TryGetValue(id, out InstallRecord rec) || rec == null || rec.RegistryPath == null)
                { Refuse(t, "未找到 GBTools 安装回执，拒绝删除（该注册项可能不属于 GBTools 安装器）：" + id); continue; }
                t.RegistryPath = rec.RegistryPath; t.RegisteredVersion = rec.InstalledVersion;
                if (!RegistryTree.Same(_registry.Snapshot(rec.RegistryPath), rec.Expected))
                { t.Status = "drift"; Refuse(t, "Applications\\GBTools 已被外部修改，与安装回执不一致；不静默删除或覆盖。"); continue; }
                t.Status = "registered"; t.Action = "uninstall"; t.Allowed = true;
            }
            Finish(plan, "部分目标不允许卸载，未做任何修改。");

            // Only the last managed instance releases the shared pack.
            List<string> managed = state.PackBinding?.ManagedInstanceIds;
            if (plan.Ok && managed != null && managed.Count > 0 && managed.All(m => ids.Contains(m, StringComparer.OrdinalIgnoreCase)))
                AttachPack(plan, Packs.PlanRestore(state.PackBinding));
        }

        /// <summary>Restores each key to the receipt's Original. Works when the DLL is gone; never deletes DLLs or %AppData%\GBTools.</summary>
        public OperationResult ApplyUninstall(IList<string> ids)
        {
            var result = new OperationResult { Command = "uninstall" };
            try
            {
                using (State.AcquireWriteLock(LockTimeout))
                {
                    InstallerStateData state = State.LoadState();
                    var plan = new OperationPlan { Command = "uninstall" };
                    BuildUninstallPlan(plan, ids, state);
                    result.Targets = plan.Targets;
                    result.RecoveryRequired = plan.RecoveryRequired;
                    result.Pack = plan.Pack;
                    if (!plan.Ok) return Fail(result, plan.Error);
                    var tx = NewTransaction("uninstall");
                    if (plan.Pack != null)
                    {
                        if (!Packs.PrepareRestoreChange(state.PackBinding, out PendingPackChange change, out string packError))
                            return Fail(result, packError);
                        tx.PackChange = change;
                    }
                    foreach (PlanTarget t in plan.Targets)
                    {
                        InstallRecord rec = state.Records[t.InstanceId];
                        tx.Targets.Add(new PendingTargetEntry
                        {
                            InstanceId = t.InstanceId, RegistryPath = t.RegistryPath, Action = "uninstall",
                            Before = _registry.Snapshot(t.RegistryPath), After = rec.Original?.Clone(),
                            InstalledVersion = rec.InstalledVersion,
                        });
                    }
                    return Execute(tx, state, result);
                }
            }
            catch (Exception ex) { return Fail(result, ex.Message); }
        }

        // ---------------------------------------------------------------- transaction core

        private OperationResult Execute(PendingTransaction tx, InstallerStateData state, OperationResult result)
        {
            result.TransactionId = tx.TransactionId;
            State.SavePending(tx); // before any registry write
            State.Log(tx.Command + " begin " + tx.TransactionId + " " + string.Join(",", tx.Targets.Select(e => e.InstanceId)));
            var touched = new List<PendingTargetEntry>();
            bool committed = false;
            try
            {
                foreach (PendingTargetEntry e in tx.Targets)
                {
                    touched.Add(e);
                    if (e.After != null) e.ParentCreated = EnsureApplicationsKey(e.RegistryPath);
                    Transform(e.RegistryPath, e.After);
                    e.Applied = true;
                    State.SavePending(tx);
                }
                if (tx.PackChange != null) ApplyPack(tx);
                foreach (PendingTargetEntry e in tx.Targets)
                {
                    if (tx.Command == "uninstall") { state.Records.Remove(e.InstanceId); continue; }
                    state.Records.TryGetValue(e.InstanceId, out InstallRecord old);
                    state.Records[e.InstanceId] = new InstallRecord
                    {
                        InstanceId = e.InstanceId, RegistryPath = e.RegistryPath,
                        Original = e.OriginalForRecord?.Clone(), Expected = e.After.Clone(), InstalledVersion = e.InstalledVersion,
                        ParentApplicationsCreated = e.ParentCreated || (old != null && old.ParentApplicationsCreated),
                    };
                }
                UpdatePackBinding(tx, state);
                state.LastTransactionId = tx.TransactionId;
                BeforeSaveStateHook?.Invoke();
                State.SaveState(state); // commit point
                committed = true;
                if (tx.PackChange != null)
                {
                    Packs.CompleteRestore(tx.PackChange); // no-op for a bind
                    ReportPackNotes(result);
                }
                State.DeletePending();
                State.Log(tx.Command + " commit " + tx.TransactionId);
                result.Ok = true;
                return result;
            }
            catch (Exception ex)
            {
                if (committed)
                {
                    result.Ok = true;
                    result.RecoveryRequired = true;
                    result.Error = "操作已提交，但清理 pending.json 失败，请执行恢复 (recover --apply)：" + ex.Message;
                    return result;
                }
                string rollbackError = null;
                if (tx.PackChange != null) // pack first: reverse of apply order
                {
                    try { if (!Packs.RollbackBind(tx.PackChange, out _, out string packError)) rollbackError = packError; }
                    catch (Exception pex) { rollbackError = pex.Message; }
                    ReportPackNotes(result);
                }
                for (int i = touched.Count - 1; i >= 0; i--)
                {
                    try { Transform(touched[i].RegistryPath, touched[i].Before); }
                    catch (Exception rex) { rollbackError = rollbackError ?? touched[i].InstanceId + ": " + rex.Message; }
                }
                if (rollbackError == null)
                {
                    try { State.DeletePending(); result.RolledBack = true; }
                    catch (Exception dex) { rollbackError = dex.Message; }
                }
                result.RecoveryRequired = rollbackError != null;
                State.Log(tx.Command + " failed " + tx.TransactionId + " rolledBack=" + result.RolledBack + " " + ex.Message);
                return Fail(result, rollbackError == null
                    ? "操作失败，已回滚全部修改：" + ex.Message
                    : "操作失败且回滚未完成，已保留 pending.json，请执行恢复 (recover --apply)：" + ex.Message + "（回滚错误：" + rollbackError + "）");
            }
        }

        /// <summary>Non-fatal notes such as a kept pack dir: logged and appended to the pack summary. Never throws.</summary>
        private void ReportPackNotes(OperationResult result)
        {
            foreach (string note in Packs.TakeDiagnostics())
            {
                State.Log(note);
                if (result.Pack != null) result.Pack.Reason = result.Pack.Reason == null ? note : result.Pack.Reason + " " + note;
            }
        }

        /// <summary>Binds or restores the pack; throws so that the whole transaction rolls back.</summary>
        private void ApplyPack(PendingTransaction tx)
        {
            Action<PendingPackChange> persist = p => { tx.PackChange = p; State.SavePending(tx); };
            string error;
            bool ok = tx.PackChange.Action == "restore"
                ? Packs.ApplyRestore(tx.PackChange, persist, out _, out error)
                : Packs.ApplyBind(tx.PackChange, MinVersion(tx.Targets.Select(e => e.InstalledVersion)), persist, out error);
            if (!ok) throw new InvalidOperationException(error);
        }

        /// <summary>Receipt changes that commit together with the records.</summary>
        private static void UpdatePackBinding(PendingTransaction tx, InstallerStateData state)
        {
            IEnumerable<string> ids = tx.Targets.Select(e => e.InstanceId);
            PackBindingRecord binding = state.PackBinding;
            if (tx.Command == "uninstall")
            {
                if (binding?.ManagedInstanceIds == null) return;
                var removed = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
                binding.ManagedInstanceIds.RemoveAll(removed.Contains);
                if (binding.ManagedInstanceIds.Count == 0 && tx.PackChange != null) state.PackBinding = null;
            }
            else if (tx.PackChange != null) // install without a pack leaves the receipt alone
                state.PackBinding = tx.PackChange.ToRecord(tx.TransactionId,
                    (binding?.ManagedInstanceIds ?? new List<string>()).Union(ids, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>Diff live -> target, apply, then read back and require an exact (kind-aware) match.</summary>
        private void Transform(string path, RegistryTree target)
        {
            foreach (RegistryOp op in RegistryDiff.Between(path, _registry.Snapshot(path), target)) _registry.Step(op);
            if (!RegistryTree.Same(_registry.Snapshot(path), target))
                throw new InvalidOperationException("写入后回读校验失败：" + path);
        }

        /// <summary>Creates ...\Applications if missing (never &lt;Product&gt;). Returns true when it was created.</summary>
        private bool EnsureApplicationsKey(string appKeyPath)
        {
            string parent = RegPath.Parent(appKeyPath);
            if (_registry.ReadProperties(parent) != null) return false;
            _registry.Step(new RegistryOp { Kind = "create", Path = parent });
            return true;
        }

        // ---------------------------------------------------------------- recover

        public OperationPlan PlanRecover()
        {
            var plan = new OperationPlan { Command = "recover" };
            try
            {
                PendingTransaction tx = State.LoadPending();
                if (tx == null) { plan.Ok = true; return plan; }
                plan.RecoveryRequired = true;
                BuildRecoverPlan(plan, tx, State.LoadState());
            }
            catch (Exception ex) { plan.Ok = false; plan.Error = ex.Message; plan.RecoveryRequired = State.PendingExists; }
            return plan;
        }

        private static bool IsCommitted(PendingTransaction tx, InstallerStateData state) =>
            string.Equals(state.LastTransactionId, tx.TransactionId, StringComparison.Ordinal);

        /// <summary>Checks registry and pack before anything is restored, so recovery is all or nothing.</summary>
        private void BuildRecoverPlan(OperationPlan plan, PendingTransaction tx, InstallerStateData state)
        {
            bool committed = IsCommitted(tx, state);
            foreach (PendingTargetEntry e in tx.Targets)
            {
                var t = new PlanTarget { InstanceId = e.InstanceId, RegistryPath = e.RegistryPath, Allowed = true };
                plan.Targets.Add(t);
                if (committed) { t.Action = "keep"; t.Reason = "事务已提交，仅清理 pending.json。"; continue; }
                RegistryTree live = _registry.Snapshot(e.RegistryPath);
                string foreign = FindForeign(e.RegistryPath, live, e.Before, e.After);
                string deleted = foreign == null ? FindExternalDeletion(e.RegistryPath, live, e.Before, e.After) : null;
                if (foreign != null) Refuse(t, "检测到事务之外的修改，拒绝自动恢复：" + foreign);
                else if (deleted != null) Refuse(t, "检测到事务之外的删除，拒绝自动恢复：" + deleted);
                else t.Action = RegistryTree.Same(live, e.Before) ? "none" : "rollback";
            }
            Finish(plan, "检测到外部修改，已保留 pending.json，请人工检查后再恢复。");
            if (tx.PackChange != null) AttachPack(plan, Packs.PlanRecover(tx.PackChange, committed));
        }

        /// <summary>Case A (state.LastTransactionId == pending id): drop pending. Case B: restore every target to Before unless externally mutated.
        /// RecoveryRequired in the result means pending.json still exists afterwards.</summary>
        public OperationResult ApplyRecover()
        {
            var result = new OperationResult { Command = "recover" };
            try
            {
                using (State.AcquireWriteLock(LockTimeout))
                {
                    PendingTransaction tx = State.LoadPending();
                    if (tx == null) { result.Ok = true; return result; }
                    result.TransactionId = tx.TransactionId;
                    result.RecoveryRequired = true;
                    var plan = new OperationPlan { Command = "recover" };
                    InstallerStateData state = State.LoadState();
                    BuildRecoverPlan(plan, tx, state);
                    result.Targets = plan.Targets;
                    result.Pack = plan.Pack;
                    if (!plan.Ok) return Fail(result, plan.Error);
                    bool committed = IsCommitted(tx, state);
                    PendingPackChange pack = tx.PackChange;
                    bool packTouched = !committed && pack != null &&
                        (pack.SelectionApplying || pack.SelectionApplied || pack.PointerApplying || pack.PointerApplied ||
                         pack.MaterializedCreatedByTx || (pack.EarlierPointers ?? new List<PackPointerHistory>()).Any(h => h.Applied));
                    if (!committed && pack != null && !Packs.RollbackBind(pack, out _, out string packError))
                        return Fail(result, packError);
                    for (int i = tx.Targets.Count - 1; i >= 0; i--)
                        if (plan.Targets[i].Action == "rollback") Transform(tx.Targets[i].RegistryPath, tx.Targets[i].Before);
                    if (committed && pack != null) Packs.CompleteRestore(pack); // no-op for a bind
                    if (pack != null) ReportPackNotes(result);
                    State.DeletePending();
                    State.Log("recover " + tx.TransactionId + " " + string.Join(",", plan.Targets.Select(t => t.InstanceId + "=" + t.Action)));
                    result.RolledBack = packTouched || plan.Targets.Any(t => t.Action == "rollback");
                    result.RecoveryRequired = false;
                    result.Ok = true;
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.RecoveryRequired = State.PendingExists;
                return Fail(result, ex.Message);
            }
        }

        /// <summary>First live key/value that matches neither Before nor After (an external mutation), else null.</summary>
        private static string FindForeign(string path, RegistryTree live, RegistryTree before, RegistryTree after)
        {
            if (live == null) return null;
            if (before == null && after == null) return path;
            foreach (var v in live.Values)
            {
                RegValue b = null, a = null;
                before?.Values.TryGetValue(v.Key, out b);
                after?.Values.TryGetValue(v.Key, out a);
                if (!RegValue.Same(v.Value, b) && !RegValue.Same(v.Value, a)) return path + " [" + v.Key + "]";
            }
            foreach (var c in live.Children)
            {
                RegistryTree b = null, a = null;
                before?.Children.TryGetValue(c.Key, out b);
                after?.Children.TryGetValue(c.Key, out a);
                string f = FindForeign(path + "\\" + c.Key, c.Value ?? new RegistryTree(), b, a);
                if (f != null) return f;
            }
            return null;
        }

        /// <summary>First key/value present in BOTH Before and After but missing from live (an external deletion: the transaction
        /// never removes common items), else null. Skipped when Before or After is null (interrupted create / uninstall).</summary>
        private static string FindExternalDeletion(string path, RegistryTree live, RegistryTree before, RegistryTree after)
        {
            if (before == null || after == null) return null;
            if (live == null) return path + "（注册表项已被外部删除）";
            foreach (var v in before.Values)
                if (after.Values.ContainsKey(v.Key) && !live.Values.ContainsKey(v.Key)) return path + " [" + v.Key + "]（值已被外部删除）";
            foreach (var c in before.Children)
            {
                if (!after.Children.TryGetValue(c.Key, out RegistryTree a)) continue;
                if (!live.Children.TryGetValue(c.Key, out RegistryTree l)) return path + "\\" + c.Key + "（子项已被外部删除）";
                string f = FindExternalDeletion(path + "\\" + c.Key, l ?? new RegistryTree(), c.Value ?? new RegistryTree(), a ?? new RegistryTree());
                if (f != null) return f;
            }
            return null;
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Rejects empty/blank/duplicate IDs (never defaults to all instances) and any pending transaction.</summary>
        private bool Precheck(OperationPlan plan, IList<string> ids)
        {
            if (ids == null || ids.Count == 0) plan.Error = "未指定任何 AutoCAD 实例（不会默认作用于全部实例）。";
            else
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string id in ids)
                {
                    if (string.IsNullOrWhiteSpace(id)) { plan.Error = "实例 ID 不能为空。"; break; }
                    if (!seen.Add(id)) { plan.Error = "实例 ID 重复：" + id; break; }
                }
            }
            if (plan.Error == null && State.PendingExists) { plan.Error = PendingBlockedMessage; plan.RecoveryRequired = true; }
            plan.Ok = false;
            return plan.Error == null;
        }

        private static void Finish(OperationPlan plan, string error)
        {
            plan.Ok = plan.Targets.Count > 0 && plan.Targets.All(t => t.Allowed);
            plan.Error = plan.Ok ? null : error;
        }

        private static void AttachPack(OperationPlan plan, PackPlanSummary pack)
        {
            plan.Pack = pack;
            if (pack.Allowed) return;
            plan.Ok = false;
            plan.Error = pack.Reason;
        }

        /// <summary>The oldest selected plugin decides: every target shares the user's one pack.</summary>
        private static Version MinVersion(IEnumerable<string> versions) => versions.Select(v => new Version(v)).Min();

        private static PendingTransaction NewTransaction(string command) =>
            new PendingTransaction { TransactionId = Guid.NewGuid().ToString("D"), Command = command, StartedUtc = DateTime.UtcNow };

        private static void Refuse(PlanTarget t, string reason) { t.Action = "refuse"; t.Allowed = false; t.Reason = reason; }

        private static OperationResult Fail(OperationResult r, string error) { r.Ok = false; r.Error = error; return r; }

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
