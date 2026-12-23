using System;
using System.Runtime.CompilerServices;

#if AUTOCAD
using Autodesk.AutoCAD.Runtime;
#else
using Teigha.Runtime;
#endif
using Exception = System.Exception;

[assembly: ExtensionApplication(typeof(GbtTemplates.GbtExtensionApp))]

namespace GbtTemplates
{
    /// <summary>
    /// The only extension entry point. Headless hosts crash natively if a desktop UI assembly is JIT-loaded, so UI
    /// types are reached only through NoInlining methods called after the headless check.
    /// </summary>
    public sealed class GbtExtensionApp : IExtensionApplication
    {
        /// <summary>True only while the desktop UI host is started; read by the self-test without loading UI types.</summary>
        internal static bool IsDesktopUiActive { get; set; }

        public void Initialize()
        {
            if (GbtMappingWizardCore.IsHeadlessHost()) return;
            LogInitialized();
#if AUTOCAD
            try { StartDesktop(); }
            catch (Exception ex) { GbtLog.Error(ex); }
#endif
        }

        public void Terminate()
        {
            if (GbtMappingWizardCore.IsHeadlessHost()) return;
#if AUTOCAD
            try { StopDesktop(); }
            catch (Exception ex) { GbtLog.Error(ex); }
#endif
            GbtLog.Info("GBTools terminated.");
        }

        private static void LogInitialized()
        {
            string location = "";
            string stamp = "";
            try
            {
                location = typeof(GbtExtensionApp).Assembly.Location;
                stamp = System.IO.File.GetLastWriteTime(location).ToString("yyyy-MM-dd HH:mm:ss.fff");
            }
            catch { }
            GbtLog.Info("GBTools initialized. " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                " file=" + location + " modified=" + stamp);
        }

#if AUTOCAD
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartDesktop() { GbtUiHost.Start(); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopDesktop() { GbtUiHost.Stop(); }
#endif
    }
}
