using System;
using System.Globalization;
using System.IO;

namespace SteamToolbox.Core.Manifest
{
    public enum AppInfoPresence
    {
        /// <summary>没有 appcache\appinfo.vdf，或读不了，判断不了。</summary>
        Unknown = 0,

        /// <summary>文件里几乎没有这个 appid 的痕迹，Steam 还没为它拉过档案。</summary>
        Missing = 1,

        /// <summary>有档案痕迹，lua 写进去能被 Steam 认。</summary>
        Present = 2
    }

    /// <summary>
    /// 只读判断“本机 Steam 有没有这个 appid 的档案”。
    /// 依据是 appinfo.vdf 里该 appid 的 4 字节小端出现次数 ≥ 2（导入脚本的经验阈值）；
    /// 不解析 vdf 结构，避免被版本差异卡住。
    /// </summary>
    public static class AppInfoIndex
    {
        public const int PresentThreshold = 2;
        private const int ChunkSize = 1024 * 1024;

        public static string PathFor(string steamRoot)
        {
            return Path.Combine(steamRoot ?? string.Empty, "appcache", "appinfo.vdf");
        }

        public static AppInfoPresence Probe(string steamRoot, int appId, out int occurrences, out string message)
        {
            occurrences = 0;
            message = string.Empty;

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                message = "还没设置 Steam 目录";
                return AppInfoPresence.Unknown;
            }

            string path = PathFor(steamRoot);
            if (!File.Exists(path))
            {
                message = "没有 appcache\\appinfo.vdf，Steam 还没建过缓存";
                return AppInfoPresence.Unknown;
            }

            try
            {
                occurrences = CountOccurrences(path, appId, PresentThreshold);
                if (occurrences >= PresentThreshold) return AppInfoPresence.Present;

                message = "appinfo.vdf 里只有 " + occurrences.ToString(CultureInfo.InvariantCulture) +
                          " 处该 appid 的痕迹，Steam 还没为它拉过档案";
                return AppInfoPresence.Missing;
            }
            catch (Exception ex)
            {
                message = "读 appinfo.vdf 失败：" + ex.Message;
                return AppInfoPresence.Unknown;
            }
        }

        /// <summary>流式统计 4 字节小端整数出现次数；达到 limit 就提前返回。</summary>
        public static int CountOccurrences(string path, int appId, int limit)
        {
            byte b0 = (byte)(appId & 0xFF);
            byte b1 = (byte)((appId >> 8) & 0xFF);
            byte b2 = (byte)((appId >> 16) & 0xFF);
            byte b3 = (byte)((appId >> 24) & 0xFF);

            int found = 0;
            var buffer = new byte[ChunkSize + 3];
            int carry = 0;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                while (true)
                {
                    int read = stream.Read(buffer, carry, ChunkSize);
                    if (read <= 0) break;

                    int total = carry + read;
                    int limitIndex = total - 3;
                    for (int i = 0; i < limitIndex; i++)
                    {
                        if (buffer[i] != b0 || buffer[i + 1] != b1 || buffer[i + 2] != b2 || buffer[i + 3] != b3) continue;
                        found++;
                        if (found >= limit) return found;
                    }

                    // 末 3 字节可能与下一块拼成命中，留到下一轮。
                    carry = total >= 3 ? 3 : total;
                    Buffer.BlockCopy(buffer, total - carry, buffer, 0, carry);
                }
            }
            return found;
        }
    }
}
