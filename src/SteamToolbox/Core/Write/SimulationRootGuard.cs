using System;
using System.IO;

namespace SteamToolbox.Core.Write
{
    /// <summary>写入模拟目录前要求显式标记，并拒绝可识别的 Steam 安装根。</summary>
    public static class SimulationRootGuard
    {
        public const string MarkerFileName = ".steamtoolbox-simulation-root";
        public const string MarkerText = "SteamToolbox-Simulation-Root/1";

        public static bool IsMarked(string root)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(root)) return false;
                string full = Path.GetFullPath(root);
                if (!Directory.Exists(full)
                    || File.Exists(Path.Combine(full, "steam.exe")))
                    return false;

                string marker = Path.Combine(full, MarkerFileName);
                if (!File.Exists(marker)) return false;
                var info = new FileInfo(marker);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0
                    || info.Length > 64) return false;
                return string.Equals(
                    File.ReadAllText(marker).Trim(), MarkerText,
                    StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
