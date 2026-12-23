using System;
using System.Collections.Generic;
using System.IO;

namespace GBToolsPackStudio
{
    /// <summary>English JSON CLI. Exit codes: 0 ok, 1 business failure, 2 invalid arguments, 130 cancelled.
    /// Everything except --help writes exactly one JSON object to stdout; diagnostics go to stderr.</summary>
    internal static class CommandLine
    {
        public const int ExitOk = 0;
        public const int ExitError = 1;
        public const int ExitUsage = 2;
        public const int ExitCancelled = 130;

        public const string StudioVersion = "1.5.0";

        public const string Usage =
@"GBTools pack studio (GBTools院标管理器.exe)

Usage:
  GBTools院标管理器.exe                                         Start the graphical pack studio.
  GBTools院标管理器.exe --new-project --id <id> --name <name> --out <dir>
  GBTools院标管理器.exe --validate <project-or-release-or-gbtpack>
  GBTools院标管理器.exe --export-xlsx <project> --out <file.xlsx>
  GBTools院标管理器.exe --import-xlsx <file.xlsx> --project <project> --out <new-dir>
  GBTools院标管理器.exe --inspect-dwg <snapshot-dir>
  GBTools院标管理器.exe --import-dwg <snapshot-dir> --project <project> --out <new-dir> [--text-style <name>] [--dim-style <name>] [--discipline <name>]
  GBTools院标管理器.exe --build-pack <project> [--out <release-dir>] [--archive <file.gbtpack>]
  GBTools院标管理器.exe --version | --help

Each command writes one UTF-8 JSON object to stdout. Existing outputs are never overwritten.

Exit codes: 0 = success, 1 = operation failed, 2 = invalid arguments, 130 = cancelled.";

        /// <summary>Parsed CLI options. Command is the command option without the leading dashes (e.g. "build-pack").</summary>
        internal sealed class Options
        {
            public string Command;
            public string Input;
            public string Id, Name, Out, Project, Archive, TextStyle, DimStyle, Discipline;
        }

        private sealed class CommandSpec
        {
            public bool TakesInput;
            public string[] Required;
            public string[] Allowed;
        }

        private static readonly Dictionary<string, CommandSpec> Commands = new Dictionary<string, CommandSpec>(StringComparer.Ordinal)
        {
            ["new-project"] = new CommandSpec { TakesInput = false, Required = new[] { "--id", "--name", "--out" }, Allowed = new[] { "--id", "--name", "--out" } },
            ["validate"] = new CommandSpec { TakesInput = true, Required = new string[0], Allowed = new string[0] },
            ["export-xlsx"] = new CommandSpec { TakesInput = true, Required = new[] { "--out" }, Allowed = new[] { "--out" } },
            ["import-xlsx"] = new CommandSpec { TakesInput = true, Required = new[] { "--project", "--out" }, Allowed = new[] { "--project", "--out" } },
            ["inspect-dwg"] = new CommandSpec { TakesInput = true, Required = new string[0], Allowed = new string[0] },
            ["import-dwg"] = new CommandSpec { TakesInput = true, Required = new[] { "--project", "--out" }, Allowed = new[] { "--project", "--out", "--text-style", "--dim-style", "--discipline" } },
            ["build-pack"] = new CommandSpec { TakesInput = true, Required = new string[0], Allowed = new[] { "--out", "--archive" } },
        };

        private static readonly string[] ValueOptions = { "--id", "--name", "--out", "--project", "--archive", "--text-style", "--dim-style", "--discipline" };

        internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
        {
            args = args ?? new string[0];
            if (args.Length == 1)
            {
                string a = (args[0] ?? "").ToLowerInvariant();
                if (a == "--help" || a == "-h" || a == "/?") { stdout.WriteLine(Usage); return ExitOk; }
                if (a == "--version") { Write(stdout, new StudioResult { Ok = true, Command = "version", Version = StudioVersion }); return ExitOk; }
            }

            string error = Parse(args, out Options o);
            if (error != null)
            {
                stderr.WriteLine("error: " + error);
                Write(stdout, StudioResult.Fail(o.Command, "invalid_arguments", error));
                return ExitUsage;
            }

            try
            {
                StudioResult r = Dispatch(o);
                Write(stdout, r);
                return r.Ok ? ExitOk : ExitError;
            }
            catch (Exception ex)
            {
                stderr.WriteLine("error: " + ex.Message);
                Write(stdout, StudioResult.Fail(o.Command, "operation_failed", ex.Message));
                return ExitError;
            }
        }

        private static StudioResult Dispatch(Options o)
        {
            switch (o.Command)
            {
                case "new-project":
                    return StudioService.NewProject(new NewProjectRequest { Id = o.Id, Name = o.Name, OutputDirectory = o.Out });
                case "validate":
                    return StudioService.Validate(o.Input);
                case "export-xlsx":
                    return StudioService.ExportXlsx(o.Input, o.Out);
                case "import-xlsx":
                    return StudioService.ImportXlsx(o.Input, o.Project, o.Out);
                case "inspect-dwg":
                    return StudioService.InspectDwg(o.Input);
                case "import-dwg":
                    return StudioService.ImportDwg(new DwgImportRequest
                    {
                        SnapshotRoot = o.Input, ProjectRoot = o.Project, OutputProjectDir = o.Out,
                        TextStyleName = o.TextStyle, DimStyleName = o.DimStyle, TargetDiscipline = o.Discipline,
                    });
                case "build-pack":
                    return StudioService.BuildPack(new PackBuildRequest { ProjectRoot = o.Input, OutputDirectory = o.Out, ArchivePath = o.Archive });
                default:
                    return StudioResult.Fail(o.Command, "not_implemented", "Command --" + o.Command + " is not implemented in this build.");
            }
        }

        /// <summary>Returns null when valid; otherwise an English error message (exit code 2). <paramref name="o"/> is never null.</summary>
        internal static string Parse(string[] args, out Options o)
        {
            o = new Options();
            args = args ?? new string[0];
            if (args.Length == 0) return "No command specified. Use --help.";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            CommandSpec spec = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a == "--help" || a == "-h" || a == "/?" || a == "--version")
                    return "Option " + a + " must be used on its own.";
                if (a.StartsWith("--", StringComparison.Ordinal) && Commands.ContainsKey(a.Substring(2)))
                {
                    if (o.Command != null) return "Only one command may be specified (got --" + o.Command + " and " + a + ").";
                    if (i != 0) return "The command " + a + " must be the first argument.";
                    o.Command = a.Substring(2);
                    spec = Commands[o.Command];
                    if (spec.TakesInput)
                    {
                        if (!HasValue(args, i)) return "Command " + a + " requires a path argument.";
                        o.Input = args[++i];
                    }
                    continue;
                }
                if (Array.IndexOf(ValueOptions, a) >= 0)
                {
                    if (o.Command == null) return "No command specified before " + a + ". Use --help.";
                    if (Array.IndexOf(spec.Allowed, a) < 0) return "Option " + a + " is not valid with --" + o.Command + ".";
                    if (!seen.Add(a)) return "Duplicate option: " + a + ".";
                    if (!HasValue(args, i)) return "Option " + a + " requires a value.";
                    Assign(o, a, args[++i]);
                    continue;
                }
                if (a.StartsWith("-", StringComparison.Ordinal) || a.StartsWith("/", StringComparison.Ordinal)) return "Unknown option: " + a;
                return o.Command == null ? "Unknown command: " + a + ". Use --help." : "Unexpected argument: " + a;
            }
            foreach (string req in spec.Required)
                if (!seen.Contains(req)) return "Command --" + o.Command + " requires " + req + ".";
            if (o.Command == "build-pack" && o.Out == null && o.Archive == null)
                return "Command --build-pack requires --out and/or --archive.";
            return null;
        }

        private static bool HasValue(string[] args, int i)
            => i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith("-", StringComparison.Ordinal);

        private static void Assign(Options o, string option, string value)
        {
            switch (option)
            {
                case "--id": o.Id = value; break;
                case "--name": o.Name = value; break;
                case "--out": o.Out = value; break;
                case "--project": o.Project = value; break;
                case "--archive": o.Archive = value; break;
                case "--text-style": o.TextStyle = value; break;
                case "--dim-style": o.DimStyle = value; break;
                case "--discipline": o.Discipline = value; break;
            }
        }

        internal static void Write(TextWriter stdout, StudioResult result)
        {
            stdout.WriteLine(StudioJson.Serialize(result.ToJson()));
        }
    }
}
