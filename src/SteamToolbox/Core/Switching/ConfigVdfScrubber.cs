using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// config.vdf 的假入库痕迹计数与摘除（st_scrub.py 的等价实现），
    /// 以及小号配置快照的几个固定位置。
    ///
    /// 读写全程用 ISO-8859-1 逐字节往返：正则只匹配 ASCII 结构，
    /// 未被改动的字节必须原样保留（Steam 的 vdf 里可能有非法 UTF-8 片段）。
    /// </summary>
    public static class ConfigVdfScrubber
    {
        public const string ParkRootRelative = @"config\_st_parked";
        public const string SmallSnapshotRelative = @"config\_st_parked\snapshot_small_config.vdf";
        public const string ConfigVdfRelative = @"config\config.vdf";
        public const string LoginUsersRelative = @"config\loginusers.vdf";

        public const int MaxConfigBytes = 64 * 1024 * 1024;

        private static readonly Encoding ByteEncoding = Encoding.GetEncoding(28591);

        private static readonly Regex FlatEntryRegex = new Regex(
            "^(\\t+)\"([^\"]+)\"[ \\t]+\"[^\"]*\"[ \\t]*\\r?\\n?$",
            RegexOptions.CultureInvariant);

        private static readonly Regex BlockHeaderRegex = new Regex(
            "^(\\t+)\"([^\"]+)\"[ \\t]*\\r?\\n?$",
            RegexOptions.CultureInvariant);

        private static readonly Regex AddAppIdRegex = new Regex(
            "\\baddappid\\s*\\(\\s*(\\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex AutoLoginRegex = new Regex(
            "\"(\\d{17})\"\\s*\\{([^}]*)\\}",
            RegexOptions.CultureInvariant);

        private static readonly Regex AutoLoginFlagRegex = new Regex(
            "\"AutoLogin\"\\s*\"1\"",
            RegexOptions.CultureInvariant);

        /// <summary>该目录里的 lua 引用了哪些 appid（去重、升序）。看不全就返回已能读到的部分。</summary>
        public static string[] ReadFakeAppIds(string steamRoot)
        {
            var ids = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            string[] directories =
            {
                Path.Combine(steamRoot, SwitchOperationPlanner.StLuaRelative),
                Path.Combine(steamRoot, SwitchOperationPlanner.AlternateStLuaRelative),
                Path.Combine(steamRoot, SwitchOperationPlanner.ParkLuaRelative)
            };

            foreach (string directory in directories)
            {
                string[] files;
                try
                {
                    if (!Directory.Exists(directory)) continue;
                    files = Directory.GetFiles(directory, "*.lua", SearchOption.TopDirectoryOnly);
                }
                catch (Exception)
                {
                    continue;
                }

                for (int i = 0; i < files.Length; i++)
                {
                    string text;
                    try
                    {
                        var info = new FileInfo(files[i]);
                        if (info.Length > ManifestCandidateScanner.MaxLuaBytes) continue;
                        text = File.ReadAllText(files[i], Encoding.UTF8);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    foreach (Match match in AddAppIdRegex.Matches(text))
                    {
                        ids[match.Groups[1].Value] = true;
                    }
                }
            }

            var result = new string[ids.Count];
            ids.Keys.CopyTo(result, 0);
            return result;
        }

        /// <summary>当前 AutoLogin=1 的 SteamID64；读不到返回空串。</summary>
        public static string ReadAutoLoginSteamId(string steamRoot)
        {
            string path = Path.Combine(steamRoot, LoginUsersRelative);
            try
            {
                if (!File.Exists(path)) return string.Empty;
                string text = File.ReadAllText(path, Encoding.UTF8);
                foreach (Match match in AutoLoginRegex.Matches(text))
                {
                    if (AutoLoginFlagRegex.IsMatch(match.Groups[2].Value))
                    {
                        return match.Groups[1].Value;
                    }
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }

            return string.Empty;
        }

        /// <summary>数 depots 段里带钥匙的区块个数（着色器缓存路径不算痕迹）。</summary>
        public static int CountDepotTraces(string steamRoot, ICollection<string> appIds)
        {
            string path = Path.Combine(steamRoot, ConfigVdfRelative);
            string text;
            string reason;
            if (!TryReadText(path, out text, out reason)) return 0;
            return CountDepotTracesInText(text, appIds);
        }

        public static int CountDepotTracesInText(string text, ICollection<string> appIds)
        {
            if (string.IsNullOrEmpty(text) || appIds == null || appIds.Count == 0) return 0;

            int index = text.IndexOf("\"depots\"", StringComparison.Ordinal);
            if (index < 0) return 0;
            int start = text.IndexOf('{', index);
            if (start < 0) return 0;

            int depth = 0;
            int end = -1;
            for (int i = start; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    depth++;
                }
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = i;
                        break;
                    }
                }
            }

            if (end < 0) return 0;
            string block = text.Substring(start, end - start + 1);

            int count = 0;
            foreach (string appId in appIds)
            {
                count += Regex.Matches(
                    block,
                    "\"" + Regex.Escape(appId) + "\"\\s*\\{",
                    RegexOptions.CultureInvariant).Count;
            }

            return count;
        }

        /// <summary>
        /// 从 config.vdf 摘掉指定 appid 的区块与扁平条目。
        /// 返回 false 时 <paramref name="reason"/> 写明原因，文件未被修改。
        /// </summary>
        public static bool TryScrub(
            string steamRoot,
            ICollection<string> appIds,
            out int blocksRemoved,
            out int flatsRemoved,
            out string reason)
        {
            blocksRemoved = 0;
            flatsRemoved = 0;
            reason = null;

            string path = Path.Combine(steamRoot, ConfigVdfRelative);
            if (appIds == null || appIds.Count == 0)
            {
                reason = "没有需要摘除的 appid";
                return false;
            }

            string text;
            if (!TryReadText(path, out text, out reason)) return false;

            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (string appId in appIds) targets.Add(appId);

            string cleaned = RemoveAppIds(text, targets, out blocksRemoved, out flatsRemoved);
            if (blocksRemoved == 0 && flatsRemoved == 0)
            {
                reason = "config.vdf 里没有这些 appid 的条目";
                return false;
            }

            return TryWriteText(path, cleaned, out reason);
        }

        private static string RemoveAppIds(
            string text,
            ICollection<string> targets,
            out int blocks,
            out int flats)
        {
            blocks = 0;
            flats = 0;
            List<string> lines = SplitLinesKeepEnds(text);
            var kept = new List<string>(lines.Count);
            int i = 0;
            while (i < lines.Count)
            {
                string line = lines[i];

                Match flat = FlatEntryRegex.Match(line);
                if (flat.Success && targets.Contains(flat.Groups[2].Value))
                {
                    flats++;
                    i++;
                    continue;
                }

                Match header = BlockHeaderRegex.Match(line);
                if (header.Success && targets.Contains(header.Groups[2].Value))
                {
                    string indent = header.Groups[1].Value;
                    if (i + 1 < lines.Count)
                    {
                        string next = lines[i + 1];
                        string nextTrim = next.TrimEnd('\r', '\n').TrimEnd(' ', '\t');
                        if (string.Equals(nextTrim, indent + "{", StringComparison.Ordinal))
                        {
                            int depth = 0;
                            int end = -1;
                            for (int j = i + 1; j < lines.Count; j++)
                            {
                                string trimmed = lines[j].Trim();
                                if (trimmed == "{")
                                {
                                    depth++;
                                }
                                else if (trimmed == "}")
                                {
                                    depth--;
                                    if (depth == 0)
                                    {
                                        end = j;
                                        break;
                                    }
                                }
                            }

                            if (end > 0)
                            {
                                blocks++;
                                i = end + 1;
                                continue;
                            }
                        }
                    }
                }

                kept.Add(line);
                i++;
            }

            var builder = new StringBuilder(text.Length);
            for (int k = 0; k < kept.Count; k++) builder.Append(kept[k]);
            return builder.ToString();
        }

        private static List<string> SplitLinesKeepEnds(string text)
        {
            var lines = new List<string>();
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    lines.Add(text.Substring(start, i - start + 1));
                    start = i + 1;
                }
            }

            if (start < text.Length) lines.Add(text.Substring(start));
            return lines;
        }

        public static bool TryReadText(string path, out string text, out string reason)
        {
            text = null;
            reason = null;
            try
            {
                if (!File.Exists(path))
                {
                    reason = "文件不存在：" + path;
                    return false;
                }

                var info = new FileInfo(path);
                if (info.Length > MaxConfigBytes)
                {
                    reason = "文件超过上限：" + info.Length + " 字节";
                    return false;
                }

                text = ByteEncoding.GetString(File.ReadAllBytes(path));
                return true;
            }
            catch (Exception error)
            {
                reason = "读取失败：" + error.Message;
                return false;
            }
        }

        public static bool TryWriteText(string path, string text, out string reason)
        {
            reason = null;
            string temp = path + ".tmp-scrub";
            try
            {
                byte[] bytes = ByteEncoding.GetBytes(text);
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }

                return true;
            }
            catch (Exception error)
            {
                reason = "写入失败：" + error.Message;
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                return false;
            }
        }
    }
}
