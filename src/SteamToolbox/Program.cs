using System;
using System.Windows.Forms;
using SteamToolbox.App;
using SteamToolbox.Core;
using SteamToolbox.Core.Diag;
using SteamToolbox.Core.Log;
using SteamToolbox.UI;

namespace SteamToolbox
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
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

                AppSettings settings;
                LaunchOptions options;
                try
                {
                    options = LaunchOptions.Parse(args);
                    settings = options.CreateSettings();
                    LaunchOptions.ValidateDataRoot(settings.SteamRoot, settings.DataRoot);
                    DiagnosticLog.ValidateLocation(settings.DataRoot, settings.SteamRoot);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Redactor.Clean(ex.Message), "启动配置无效",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                OpLog log;
                try { log = new OpLog(settings.DataRoot); }
                catch (Exception ex)
                {
                    MessageBox.Show("无法创建运行日志目录：" + Redactor.Clean(ex.Message), "启动失败",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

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
                    "mode", options.IsSimulation ? "simulation" : "read-only");

                // 正常 UI 显式使用 Live；模拟模式使用不查询本机进程/模块的 Simulation 来源。
                IProcessFactSource processFacts = ProcessFactSources.ForUi(options.IsSimulation);
                IModuleFactSource moduleFacts = ModuleFactSources.ForUi(options.IsSimulation);
                Application.Run(new MainForm(settings, log, processFacts, moduleFacts));
                log.Write("app.exit", "reason", "user");
            }
        }
    }
}
