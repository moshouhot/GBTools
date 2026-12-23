using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GBToolsPackStudio
{
    /// <summary>Dual entry: no arguments starts the WPF studio; any argument runs the English JSON CLI.</summary>
    internal static class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            args = args ?? new string[0];
            if (args.Length == 0) return RunGui();

            IntPtr stdOut = GetStdHandle(-11);
            if (stdOut == IntPtr.Zero || stdOut == new IntPtr(-1)) AttachConsole(0xFFFFFFFF); // never override redirected pipes
            var utf8 = new UTF8Encoding(false);
            var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
            var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                Environment.Exit(CommandLine.ExitCancelled);
            };
            return CommandLine.Run(args, stdout, stderr);
        }

        private static int RunGui()
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                System.Windows.MessageBox.Show("发生未处理的错误，当前操作已中止：\n\n" + e.Exception.Message, "GBTools 院标管理器",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                e.Handled = true;
            };
            try
            {
                return app.Run(new MainWindow());
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("院标管理器启动失败：\n\n" + ex.Message, "GBTools 院标管理器",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return CommandLine.ExitError;
            }
        }
    }
}
