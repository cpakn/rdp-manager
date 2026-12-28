using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RdpManagerSetup
{
    internal static class Program
    {
        /// <summary>
        ///   RDP_Manager_Setup.exe                      — install / update (window)
        ///   RDP_Manager_Setup.exe /uninstall           — uninstall (window; used by Settings → Apps)
        ///   add /silent for no UI; /nodesktop (install) or /removedata (uninstall) as options.
        ///   /en or /ru forces the language.
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool Has(string a) => args.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));
            bool uninstall = Has("/uninstall");
            if (Has("/en")) L.English = true;
            if (Has("/ru")) L.English = false;

            if (Has("/silent"))
            {
                try
                {
                    if (SetupCore.IsAppRunning()) return 2;
                    if (uninstall) SetupCore.Uninstall(Has("/removedata"));
                    else SetupCore.Install(!Has("/nodesktop"), null);
                    return 0;
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "RdpManagerSetup.log"), ex.ToString()); } catch { }
                    return 1;
                }
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(uninstall));
            return 0;
        }
    }
}
