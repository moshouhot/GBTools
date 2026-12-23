using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GBToolsInstaller
{
    /// <summary>English JSON CLI. Exit codes: 0 ok, 1 runtime/operation failure, 2 invalid arguments, 130 cancelled (Ctrl+C before any write).
    /// Every command except --help/--version writes exactly one JSON object to stdout; diagnostics go to stderr.</summary>
    internal static class CommandLine
    {
        public const int ExitOk = 0;
        public const int ExitError = 1;
        public const int ExitUsage = 2;
        public const int ExitCancelled = 130;

        /// <summary>True while an --apply transaction runs; Ctrl+C is deferred instead of tearing the transaction.</summary>
        public static volatile bool InApply;

        public const string Usage =
@"GBTools installer (GBTools安装器.exe)

Usage:
  GBTools安装器.exe [--demo-dir <dir>]                     Start the graphical installer (enabled in S1b).
  GBTools安装器.exe [--demo-dir <dir>] info                Inspect bundled plugin DLLs (no registry access).
  GBTools安装器.exe [--demo-dir <dir>] list | status       Discover AutoCAD 2015-2026 instances, plugin and receipt state.
  GBTools安装器.exe [--demo-dir <dir>] install <id>... [--apply] [--replace] [--pack <path>]
  GBTools安装器.exe [--demo-dir <dir>] uninstall <id>... [--apply]
  GBTools安装器.exe [--demo-dir <dir>] recover [--apply]
  GBTools安装器.exe --demo-dir <dir> demo-init             Create an isolated demo registry in <dir>.
  GBTools安装器.exe --version | --help

Instance IDs look like R24.3/ACAD-7101:804 (see list). Without --apply, install/uninstall/recover only preview
(read-only). --replace explicitly overwrites an unreceipted conflicting registration (the original is backed up and
restored on uninstall); a receipted registration that was modified externally (drift) is never overwritten. --demo-dir uses <dir>\registry.json and <dir>\state.json instead of the Windows registry.
--pack (install only) binds a standards pack (release directory, UNC directory or .gbtpack file) for the current Windows
user; all managed instances share it, and uninstalling the last one restores the previous selection.

Exit codes: 0 = success, 1 = operation failed, 2 = invalid arguments, 130 = cancelled.";

        private sealed class Options
        {
            public string Command;
            public List<string> Ids = new List<string>();
            public string DemoDir;
            public string PackPath { get; set; }
            public bool Apply, Replace;
            public string Mode => DemoDir != null ? "demo" : "live";
        }

        /// <param name="registry">Optional injected registry for live mode. A plain read-only registry only supports info/list (tests).</param>
        /// <param name="exeValidator">Optional acad.exe validator for live mode; demo mode always uses the demo validator.</param>
        internal static int Run(string[] args, string baseDir, TextWriter stdout, TextWriter stderr,
            IReadOnlyRegistry registry = null, Func<string, bool> exeValidator = null)
        {
            args = args ?? new string[0];
            if (args.Length == 1)
            {
                string a = (args[0] ?? "").ToLowerInvariant();
                if (a == "--help" || a == "-h" || a == "/?") { stdout.WriteLine(Usage); return ExitOk; }
                if (a == "--version") { stdout.WriteLine(ManagedPayload.InstallerVersion); return ExitOk; }
            }

            string error = Parse(args, out Options o);
            if (error != null)
            {
                stderr.WriteLine("error: " + error);
                Write(stdout, new Dictionary<string, object> { ["ok"] = false, ["command"] = o.Command, ["error"] = "invalid_arguments", ["message"] = error });
                return ExitUsage;
            }

            try
            {
                switch (o.Command)
                {
                    case "info":
                        Dictionary<string, object> info = Envelope(o, baseDir);
                        info["targets"] = Targets(ManagedPayload.Inventory(baseDir)); // payload only: zero registry/state access
                        return Write(stdout, info);
                    case "demo-init":
                        string registryPath = DemoEnvironment.Seed(o.DemoDir);
                        Dictionary<string, object> init = Envelope(o, baseDir);
                        init["registryPath"] = registryPath;
                        init["instanceCount"] = DemoEnvironment.InstanceCount;
                        return Write(stdout, init);
                    case "list": case "status":
                        return List(o, baseDir, registry, exeValidator, stdout);
                    default:
                        return Operation(o, Service(o, baseDir, registry, exeValidator), baseDir, stdout);
                }
            }
            catch (Exception ex)
            {
                stderr.WriteLine("error: " + ex.Message);
                Write(stdout, new Dictionary<string, object> { ["ok"] = false, ["command"] = o.Command, ["mode"] = o.Mode, ["error"] = "operation_failed", ["message"] = ex.Message });
                return ExitError;
            }
        }

        private static string Parse(string[] args, out Options o)
        {
            o = new Options();
            var positional = new List<string>();
            bool demoSeen = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                switch (a)
                {
                    case "--demo-dir":
                        if (demoSeen) return "Duplicate option: --demo-dir.";
                        demoSeen = true;
                        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("-"))
                            return "Option --demo-dir requires a directory value.";
                        o.DemoDir = args[++i];
                        string badDemo = InstallerService.ValidateDemoDir(o.DemoDir); // shared with GUI launch and the service ctor
                        if (badDemo != null) return badDemo;
                        break;
                    case "--apply":
                        if (o.Apply) return "Duplicate option: --apply.";
                        o.Apply = true;
                        break;
                    case "--replace":
                        if (o.Replace) return "Duplicate option: --replace.";
                        o.Replace = true;
                        break;
                    case "--pack":
                        if (o.PackPath != null) return "Duplicate option: --pack.";
                        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("-"))
                            return "Option --pack requires a path value.";
                        o.PackPath = args[++i];
                        break;
                    default:
                        if (a.StartsWith("-") || a.StartsWith("/")) return "Unknown option: " + a;
                        positional.Add(a);
                        break;
                }
            }
            if (positional.Count == 0) return "No command specified. Use --help.";
            o.Command = positional[0].ToLowerInvariant();
            o.Ids = positional.Skip(1).ToList();
            bool takesIds = o.Command == "install" || o.Command == "uninstall";
            if (!takesIds && !new[] { "info", "list", "status", "recover", "demo-init" }.Contains(o.Command))
                return "Unknown command: " + positional[0];
            if (o.Replace && o.Command != "install") return "Option --replace is only valid with install.";
            if (o.PackPath != null && o.Command != "install") return "Option --pack is only valid with install.";
            if (o.Apply && !takesIds && o.Command != "recover") return "Option --apply is not valid with " + o.Command + ".";
            if (!takesIds && o.Ids.Count > 0) return "Unexpected argument for " + o.Command + ": " + o.Ids[0];
            if (takesIds && o.Ids.Count == 0) return o.Command + " requires at least one instance ID (it never defaults to all instances).";
            if (takesIds && o.Ids.Any(string.IsNullOrWhiteSpace)) return "Instance IDs must not be empty.";
            string dup = o.Ids.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).FirstOrDefault();
            if (dup != null) return "Duplicate instance ID: " + dup;
            if (o.Command == "demo-init" && o.DemoDir == null) return "demo-init requires --demo-dir <dir>.";
            return null;
        }

        private static InstallerService Service(Options o, string baseDir, IReadOnlyRegistry registry, Func<string, bool> exeValidator)
        {
            if (o.DemoDir != null)
            {
                if (!File.Exists(Path.Combine(Path.GetFullPath(o.DemoDir), "registry.json")))
                    throw new InvalidOperationException("Demo directory is not initialized; run: --demo-dir <dir> demo-init");
                return new InstallerService(baseDir, o.DemoDir); // file registry + demo acad.exe validator; injected live hooks ignored
            }
            if (registry != null && !(registry is IRegistryStore))
                throw new InvalidOperationException("The injected registry is read-only; " + o.Command + " is not available.");
            return new InstallerService(baseDir, null, (IRegistryStore)registry, exeValidator);
        }

        private static int List(Options o, string baseDir, IReadOnlyRegistry registry, Func<string, bool> exeValidator, TextWriter stdout)
        {
            List<PayloadInfo> payloads;
            List<CadInstance> instances;
            bool recoveryRequired = false;
            PackBindingRecord binding = null;
            if (o.DemoDir == null && registry != null && !(registry is IRegistryStore))
            {
                // Injected read-only registry (tests/diagnostics): plain discovery, no receipts.
                payloads = ManagedPayload.Inventory(baseDir);
                instances = CadDiscovery.Discover(registry, payloads, exeValidator);
                foreach (CadInstance i in instances)
                {
                    PayloadInfo p = payloads.FirstOrDefault(x => string.Equals(x.TargetId, i.TargetId, StringComparison.OrdinalIgnoreCase));
                    i.PayloadPath = p?.Path;
                    i.PayloadVersion = p != null && p.Valid ? p.Version : null;
                }
            }
            else
            {
                InstallerService svc = Service(o, baseDir, registry, exeValidator);
                payloads = svc.GetInfo();
                instances = svc.DiscoverInstances();
                recoveryRequired = svc.State.PendingExists;
                binding = svc.GetPackBinding();
            }
            Dictionary<string, object> json = Envelope(o, baseDir);
            json["recoveryRequired"] = recoveryRequired;
            json["targets"] = Targets(payloads);
            json["instances"] = instances.Select(i =>
            {
                Dictionary<string, object> j = i.ToJson();
                j["sourceVersion"] = i.PayloadVersion;    // live payload DLL next to the installer
                // registeredVersion: live LOADER file on disk; receiptVersion: state.json only (never substituted for disk versions)
                return (object)j;
            }).ToList();
            if (binding != null)
                json["packBinding"] = new Dictionary<string, object>
                {
                    ["packId"] = binding.PackId, ["packName"] = binding.PackName, ["version"] = binding.Version,
                    ["sourceKind"] = binding.SourceKind, ["boundSourceRoot"] = binding.BoundSourceRoot,
                    ["managedInstanceIds"] = binding.ManagedInstanceIds,
                };
            return Write(stdout, json);
        }

        private static int Operation(Options o, InstallerService svc, string baseDir, TextWriter stdout)
        {
            Dictionary<string, object> json = Envelope(o, baseDir);
            if (!o.Apply)
            {
                OperationPlan plan = o.Command == "install" ? svc.PlanInstall(o.Ids, o.Replace, o.PackPath)
                    : o.Command == "uninstall" ? svc.PlanUninstall(o.Ids) : svc.PlanRecover();
                json["applied"] = false;
                json["canApply"] = plan.Ok;
                json["recoveryRequired"] = plan.RecoveryRequired || svc.State.PendingExists;
                json["targets"] = plan.Targets.Select(TargetJson).ToList();
                json["errors"] = Errors(plan.Error, plan.Targets);
                if (plan.Pack != null) json["pack"] = plan.Pack.ToJson();
                return Write(stdout, json);
            }

            OperationResult r;
            InApply = true;
            try
            {
                r = o.Command == "install" ? svc.ApplyInstall(o.Ids, o.Replace, o.PackPath)
                    : o.Command == "uninstall" ? svc.ApplyUninstall(o.Ids) : svc.ApplyRecover();
            }
            finally { InApply = false; }
            json["ok"] = r.Ok;
            json["applied"] = r.Ok;
            json["canApply"] = r.Targets.All(t => t.Allowed) && (o.Command == "recover" || r.Targets.Count > 0)
                && (r.Pack == null || r.Pack.Allowed);
            json["recoveryRequired"] = r.RecoveryRequired;
            json["rolledBack"] = r.RolledBack;
            json["transactionId"] = r.TransactionId;
            json["targets"] = r.Targets.Select(TargetJson).ToList();
            json["errors"] = Errors(r.Error, r.Targets);
            if (r.Pack != null) json["pack"] = r.Pack.ToJson();
            Write(stdout, json);
            return r.Ok ? ExitOk : ExitError;
        }

        private static Dictionary<string, object> Envelope(Options o, string baseDir)
        {
            var json = new Dictionary<string, object>
            {
                ["ok"] = true, ["command"] = o.Command, ["mode"] = o.Mode,
                ["installerVersion"] = ManagedPayload.InstallerVersion, ["baseDirectory"] = baseDir,
            };
            if (o.DemoDir != null) json["demoDirectory"] = Path.GetFullPath(o.DemoDir);
            return json;
        }

        private static List<object> Targets(List<PayloadInfo> payloads)
        {
            var list = new List<object>();
            foreach (TargetSpec t in ManagedPayload.Manifest.Targets)
            {
                PayloadInfo p = payloads.First(x => x.TargetId == t.Id);
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = t.Id, ["artifact"] = t.Artifact, ["expectedFramework"] = t.Framework, ["path"] = p.Path,
                    ["exists"] = p.Exists, ["valid"] = p.Valid, ["assemblyName"] = p.AssemblyName, ["version"] = p.Version,
                    ["targetFramework"] = p.TargetFramework, ["reason"] = p.Reason,
                });
            }
            return list;
        }

        private static object TargetJson(PlanTarget t) => new Dictionary<string, object>
        {
            ["instanceId"] = t.InstanceId, ["registryPath"] = t.RegistryPath, ["status"] = t.Status, ["action"] = t.Action,
            ["allowed"] = t.Allowed, ["reason"] = t.Reason, ["targetId"] = t.TargetId, ["loader"] = t.Loader,
            ["payloadVersion"] = t.PayloadVersion, ["registeredVersion"] = t.RegisteredVersion,
        };

        private static List<object> Errors(string error, IEnumerable<PlanTarget> targets)
        {
            var list = new List<object>();
            if (!string.IsNullOrEmpty(error)) list.Add(error);
            foreach (PlanTarget t in targets.Where(t => !t.Allowed)) list.Add(t.InstanceId + ": " + t.Reason);
            return list;
        }

        private static int Write(TextWriter stdout, Dictionary<string, object> obj)
        {
            stdout.WriteLine(InstallerState.Serializer().Serialize(obj));
            return ExitOk;
        }
    }
}
