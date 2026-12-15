using System;
using System.IO;
using SteamToolbox.Core;

namespace SteamToolbox.App
{
    /// <summary>显式模拟目录启动：跳过私人配置，设置仅在本次进程内生效。</summary>
    public sealed class LaunchOptions
    {
        public string SimulationRoot { get; private set; }
        public string SimulationDataRoot { get; private set; }
        public bool IsSimulation { get { return SimulationRoot != null; } }

        public static LaunchOptions Parse(string[] args)
        {
            var options = new LaunchOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string option = args[i];
                if (option != "--simulation-root" && option != "--simulation-data-root")
                    throw new ArgumentException("无法识别启动参数。");
                if (++i >= args.Length || !IsAbsolute(args[i]))
                    throw new ArgumentException("模拟目录参数需要完整绝对路径。");
                string path = Path.GetFullPath(args[i]);
                if (option == "--simulation-root")
                {
                    if (options.SimulationRoot != null) throw new ArgumentException("模拟目录参数重复。");
                    options.SimulationRoot = path;
                }
                else
                {
                    if (options.SimulationDataRoot != null) throw new ArgumentException("模拟数据目录参数重复。");
                    options.SimulationDataRoot = path;
                }
            }
            if ((options.SimulationRoot == null) != (options.SimulationDataRoot == null))
                throw new ArgumentException("模拟目录和模拟数据目录必须同时提供。");
            if (options.IsSimulation)
                ValidateDataRoot(options.SimulationRoot, options.SimulationDataRoot);
            return options;
        }

        public AppSettings CreateSettings()
        {
            if (!IsSimulation) return AppSettings.Load();
            return new AppSettings
            {
                SteamRoot = SimulationRoot,
                DataRoot = SimulationDataRoot,
                // 模拟模式的备份根固定在本次模拟数据根下，绝不继承真实用户设置。
                BackupRoot = Path.Combine(SimulationDataRoot, "backups"),
                PersistSettings = false
            };
        }

        public static void ValidateDataRoot(string steamRoot, string dataRoot)
        {
            if (!IsAbsolute(dataRoot))
                throw new ArgumentException("数据目录必须为完整绝对路径。");
            if (string.IsNullOrWhiteSpace(steamRoot)) return;
            if (!IsAbsolute(steamRoot)) throw new ArgumentException("Steam 目录必须为完整绝对路径。");
            string root = Path.GetFullPath(steamRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string data = Path.GetFullPath(dataRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (data.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("数据目录必须位于 Steam 目录之外。");
        }

        private static bool IsAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
            if (path.Length > 1 && path[1] == ':')
                return path.Length > 2 && (path[2] == '\\' || path[2] == '/');
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }
    }
}
