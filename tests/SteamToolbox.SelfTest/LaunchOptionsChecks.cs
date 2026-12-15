using System;
using System.IO;
using SteamToolbox.App;

namespace SteamToolbox.SelfTest
{
    internal static class LaunchOptionsChecks
    {
        public static void Run(Action<string, bool> check)
        {
            // 所有路径仅用于参数运算；不创建目录、不读取私人设置。
            string parent = Path.Combine(Path.GetTempPath(), "SteamToolbox-launch-check");
            string root = Path.Combine(parent, "steam");
            string data = Path.Combine(parent, "data");
            check("普通启动默认不启用模拟模式", !LaunchOptions.Parse(new string[0]).IsSimulation);
            var options = LaunchOptions.Parse(new[]
            {
                "--simulation-root", root, "--simulation-data-root", data
            });
            var settings = options.CreateSettings();
            check("模拟启动只使用显式输入目录", settings.SteamRoot == root && settings.DataRoot == data);
            check("模拟备份根落在模拟数据根 backups 下",
                settings.BackupRoot == Path.Combine(data, "backups")
                && settings.ResolvedBackupRoot == Path.Combine(data, "backups"));
            check("模拟启动不持久化私人设置", !settings.PersistSettings);
            check("缺少模拟数据目录时拒绝启动", Rejects(new[] { "--simulation-root", root }));
            check("重复模拟参数时拒绝启动", Rejects(new[]
            {
                "--simulation-root", root, "--simulation-root", root, "--simulation-data-root", data
            }));
            check("相对路径时拒绝启动", Rejects(new[]
            {
                "--simulation-root", "relative", "--simulation-data-root", data
            }));
            check("盘符相对路径时拒绝启动", Rejects(new[]
            {
                "--simulation-root", "Z:relative", "--simulation-data-root", data
            }));
            check("数据根等于被测目录时拒绝启动", Rejects(new[]
            {
                "--simulation-root", root, "--simulation-data-root", root
            }));
            check("数据根位于被测目录内时拒绝启动", Rejects(new[]
            {
                "--simulation-root", root, "--simulation-data-root", Path.Combine(root, "logs")
            }));
            check("点路径归一后仍拒绝被测目录内写入", Rejects(new[]
            {
                "--simulation-root", root, "--simulation-data-root", Path.Combine(root, "sub", "..", "logs")
            }));
            check("相同前缀的独立目录允许使用", !Rejects(new[]
            {
                "--simulation-root", root, "--simulation-data-root", root + "-data"
            }));
            check("未知参数拒绝启动", Rejects(new[] { "--unexpected" }));
        }

        private static bool Rejects(string[] args)
        {
            try { LaunchOptions.Parse(args); return false; }
            catch (ArgumentException) { return true; }
        }
    }
}
