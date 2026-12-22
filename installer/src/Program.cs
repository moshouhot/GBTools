using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GBToolsInstaller
{
    internal static class Program
    {
        public const int ExitOk = CommandLine.ExitOk;
        public const int ExitError = CommandLine.ExitError;
        public const int ExitUsage = CommandLine.ExitUsage;
        public const int ExitCancelled = CommandLine.ExitCancelled;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            args = args ?? new string[0];
            if (TryParseGuiLaunch(args, out string demoDir, out string guiError))
                return RunGui(demoDir);

            IntPtr stdOut = GetStdHandle(-11);
            bool consoleAvailable = !(stdOut == IntPtr.Zero || stdOut == new IntPtr(-1)) || AttachConsole(0xFFFFFFFF); // never override redirected pipes
            var utf8 = new UTF8Encoding(false);
            var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
            var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                if (CommandLine.InApply) { stderr.WriteLine("warning: cancellation deferred until the running transaction completes."); return; }
                Environment.Exit(ExitCancelled); // nothing has been written yet
            };
            // registry/exeValidator null: live mode uses the native registry store; --demo-dir uses <dir>\registry.json.
            // An invalid GUI "--demo-dir <dir>" also lands here: CommandLine.Parse applies the same ValidateDemoDir and
            // returns ExitUsage (2) with a JSON error before any InstallerService / NativeRegistryStore is created.
            int code = CommandLine.Run(args, AppDomain.CurrentDomain.BaseDirectory, stdout, stderr);
            if (guiError != null && !consoleAvailable)
                System.Windows.MessageBox.Show("无效的 --demo-dir 参数，安装器未启动：\n\n" + guiError, "GBTools 安装器",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            return code;
        }

        /// <summary>GUI launch detection. True: no arguments (demoDir = null, live) or exactly "--demo-dir &lt;valid dir&gt;" (demo).
        /// False with error: "--demo-dir &lt;invalid&gt;" — never coerced to live. False with error = null: not a GUI launch (CLI).</summary>
        internal static bool TryParseGuiLaunch(string[] args, out string demoDir, out string error)
        {
            demoDir = null;
            error = null;
            args = args ?? new string[0];
            if (args.Length == 0) return true;
            if (args.Length != 2 || args[0] != "--demo-dir") return false;
            error = InstallerService.ValidateDemoDir(args[1]);
            if (error != null) return false;
            demoDir = args[1];
            return true;
        }

        /// <summary>WPF entry: no arguments (live HKCU) or exactly "--demo-dir &lt;dir&gt;" (isolated file registry).</summary>
        private static int RunGui(string demoDir)
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                System.Windows.MessageBox.Show("发生未处理的错误，当前操作已中止：\n\n" + e.Exception.Message, "GBTools 安装器",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                e.Handled = true;
            };
            try
            {
                return app.Run(new MainWindow(new InstallerService(AppDomain.CurrentDomain.BaseDirectory, demoDir)));
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("安装器启动失败：\n\n" + ex.Message, "GBTools 安装器",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return ExitError;
            }
        }

        /// <summary>Test/diagnostic entry point (kept for S1a1 DiscoveryTests): a plain read-only registry supports info/list only.</summary>
        internal static int RunCli(string[] args, string baseDir, IReadOnlyRegistry registry, Func<string, bool> exeValidator, TextWriter stdout, TextWriter stderr)
            => CommandLine.Run(args, baseDir, stdout, stderr, registry, exeValidator);
    }
}
