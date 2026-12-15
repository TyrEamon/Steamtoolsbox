using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// lua 规整（lua-fix.ps1 的等价实现）。
    ///
    /// SteamTools 只解析两参 setManifestid，且遇到未注册函数（setmanifestmode）
    /// 会让整份 lua 解析失败；OST 两参/三参都认。所以统一格式是：
    /// 三参 setManifestid → 两参，删掉 setmanifestmode 行，addappid 原样。
    /// </summary>
    public static class LuaNormalizer
    {
        public const int MaxLuaBytes = 1024 * 1024;

        private static readonly Regex ThreeArgManifestId = new Regex(
            "setManifestid\\s*\\(\\s*([^,()]+?)\\s*,\\s*(\"[^\"]*\")\\s*,\\s*[^()]*?\\)",
            RegexOptions.CultureInvariant);

        private static readonly Regex ManifestModeLine = new Regex(
            "(?im)^[ \\t]*setmanifestmode\\s*\\([^)\\r\\n]*\\)[ \\t]*\\r?\\n?",
            RegexOptions.CultureInvariant);

        private static readonly Regex ThreeArgDetector = new Regex(
            "setManifestid\\s*\\(\\s*[^,()]+?\\s*,\\s*\"[^\"]*\"\\s*,",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// 规整一个 lua 目录。改动前把原文复制为 &lt;file&gt;.bak（已存在则不覆盖）。
        /// 返回被改写的文件数。
        /// </summary>
        public static int NormalizeForSteamTools(string directory, out string message)
        {
            message = null;
            if (!Directory.Exists(directory))
            {
                message = "目录不存在：" + directory;
                return 0;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.lua", SearchOption.TopDirectoryOnly);
            }
            catch (Exception error)
            {
                message = "无法枚举 lua：" + error.Message;
                return 0;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            int changed = 0;
            var failures = new List<string>();
            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetFileName(files[i]);
                if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, "_mode.lua", StringComparison.OrdinalIgnoreCase)) continue;

                string text;
                try
                {
                    var info = new FileInfo(files[i]);
                    if (info.Length > MaxLuaBytes) continue;
                    text = File.ReadAllText(files[i], Encoding.UTF8);
                }
                catch (Exception error)
                {
                    failures.Add(name + "：" + error.Message);
                    continue;
                }

                string converted;
                if (!TryConvert(text, out converted)) continue;

                try
                {
                    string backup = files[i] + ".bak";
                    if (!File.Exists(backup)) File.Copy(files[i], backup, false);
                    File.WriteAllText(files[i], converted, new UTF8Encoding(false));
                    changed++;
                }
                catch (Exception error)
                {
                    failures.Add(name + "：" + error.Message);
                }
            }

            if (failures.Count > 0)
            {
                message = "改 " + changed + " 份；失败 " + failures.Count + " 份（" + failures[0] + "）";
            }
            else
            {
                message = "改 " + changed + " 份";
            }

            return changed;
        }

        /// <summary>该目录里还有多少份 lua 不符合 SteamTools 的两参格式。</summary>
        public static int CountNonCompliant(string directory)
        {
            if (!Directory.Exists(directory)) return 0;
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.lua", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                return 0;
            }

            int bad = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetFileName(files[i]);
                if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, "_mode.lua", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string text = File.ReadAllText(files[i], Encoding.UTF8);
                    if (ThreeArgDetector.IsMatch(text) || ManifestModeLine.IsMatch(text)) bad++;
                }
                catch (Exception)
                {
                    // 读不了就不计入不合规；由调用方的其它检查负责暴露。
                }
            }

            return bad;
        }

        private static bool TryConvert(string text, out string converted)
        {
            converted = text;
            bool hit = false;

            if (ManifestModeLine.IsMatch(text))
            {
                converted = ManifestModeLine.Replace(converted, string.Empty);
                hit = true;
            }

            if (ThreeArgManifestId.IsMatch(converted))
            {
                converted = ThreeArgManifestId.Replace(converted, "setManifestid($1,$2)");
                hit = true;
            }

            if (!hit) return false;
            if (!converted.EndsWith("\n", StringComparison.Ordinal)) converted += "\r\n";
            return true;
        }
    }
}
