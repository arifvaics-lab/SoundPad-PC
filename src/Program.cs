using System;
using System.Windows.Forms;

namespace SoundpadApp
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--install-apo", StringComparison.OrdinalIgnoreCase))
                {
                    try { return ApoInstaller.InstallElevated(ApoInstaller.GetExpectedDllPath()); }
                    catch { return 1; }
                }
                if (string.Equals(args[0], "--uninstall-apo", StringComparison.OrdinalIgnoreCase))
                {
                    try { return ApoInstaller.UninstallElevated(ApoInstaller.GetExpectedDllPath()); }
                    catch { return 1; }
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
