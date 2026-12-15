using System;
using System.Windows.Forms;
using SteamToolbox.App;
using SteamToolbox.Core;
using SteamToolbox.UI;

namespace SteamToolbox
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            using (var guard = SingleInstanceGuard.Acquire())
            {
                if (guard == null)
                {
                    MessageBox.Show("SteamToolbox 已在运行。", "SteamToolbox",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var settings = AppSettings.Load();
                var log = new OpLog(settings.DataRoot);

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    log.Write("app.crash", "error", (e.ExceptionObject as Exception) != null
                        ? e.ExceptionObject.ToString()
                        : "unknown");
                };

                log.Write("app.start",
                    "version", typeof(Program).Assembly.GetName().Version.ToString(),
                    "steamRoot", settings.SteamRoot,
                    "dataRoot", settings.DataRoot,
                    "mode", "w1-preview");

                Application.Run(new MainForm(settings, log));
                log.Write("app.exit", "reason", "user");
            }
        }
    }
}
