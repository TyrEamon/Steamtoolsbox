using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core.Manifest
{
    /// <summary>清单脚本要写进哪一套后端。两套的 addappid / setManifestid 形态不同。</summary>
    public enum LuaBackend
    {
        /// <summary>SteamTools：addappid(depot,0,"key") + 两参 setManifestid。</summary>
        SteamTools,

        /// <summary>OpenSteamTool：addappid(depot,1,"key") + 三参 setManifestid(depot,"gid",0)。</summary>
        OpenSteamTool
    }

    /// <summary>一条 depot 定义。AppId 与 DepotId 可能相同（只有一个 addappid 的老格式）。</summary>
    public sealed class LuaEntry
    {
        public int AppId;
        public int DepotId;
        public string Key = string.Empty;
        public string ManifestId = string.Empty;

        /// <summary>OST 三参 setManifestid 的第三个值（原样保留，hubcap 用它写清单大小）。</summary>
        public string ManifestSize = string.Empty;

        /// <summary>原文里本来就有这个 depot 的 addappid 语句（没有的话渲染时也不要凭空加）。</summary>
        public bool HadAddAppId;

        public bool HasKey
        {
            get { return Key.Length > 0 && !IsAllZero(Key); }
        }

        public bool HasManifest
        {
            get { return ManifestId.Length > 0; }
        }

        internal static bool IsAllZero(string s)
        {
            if (s.Length == 0) return true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '0') return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Steam 清单 lua 的解析与重排。只认 addappid / setManifestid 两类语句（大小写不敏感）；
    /// 其余行（注释、空行）按原文保留在 Extra 里，渲染时放到末尾。
    /// </summary>
    public sealed class LuaScript
    {
        private static readonly Regex AddAppIdAlone = new Regex(
            @"^\s*addappid\s*\(\s*(\d{1,10})\s*\)\s*;?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex AddAppIdDepot = new Regex(
            @"^\s*addappid\s*\(\s*(\d{1,10})\s*,\s*([0-9])\s*(?:,\s*""([^""]*)""\s*)?\)\s*;?\s*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex ManifestIdLine = new Regex(
            @"^\s*setmanifestid\s*\(\s*(\d{1,10})\s*,\s*""([^""]*)""\s*(?:,\s*(\d+)\s*)?\)\s*;?\s*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex ManifestModeLine = new Regex(
            @"^\s*setmanifestmode\s*\(\s*(\d{1,10})\s*(?:,\s*[^)]*)?\)\s*;?\s*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        public const int MaxLines = 4000;

        public readonly List<LuaEntry> Entries = new List<LuaEntry>();
        public readonly List<string> Extra = new List<string>();

        /// <summary>原文里出现的第一个 addappid 参数，用于“这份 lua 到底属于谁”的兜底判断。</summary>
        public int DeclaredAppId { get; private set; }

        public int DepotCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Entries.Count; i++) if (Entries[i].HadAddAppId) n++;
                return n;
            }
        }

        public int ManifestCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Entries.Count; i++) if (Entries[i].HasManifest) n++;
                return n;
            }
        }

        public int KeyCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Entries.Count; i++) if (Entries[i].HasKey) n++;
                return n;
            }
        }

        /// <summary>没有任何清单号 = 下游源的空壳占位，写进去也不会有游戏。</summary>
        public bool IsPlaceholder
        {
            get { return Entries.Count == 0 || ManifestCount == 0; }
        }

        /// <summary>解析失败时给出人话原因；成功时 message 为空串。</summary>
        public static bool TryParse(string text, out LuaScript script, out string message)
        {
            script = new LuaScript();
            message = string.Empty;

            if (text == null || text.Trim().Length == 0)
            {
                message = "内容为空";
                return false;
            }

            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length > MaxLines)
            {
                message = "行数异常（" + lines.Length.ToString(CultureInfo.InvariantCulture) + " 行），不像是清单脚本";
                return false;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Trim().Length == 0) continue;

                Match m = AddAppIdAlone.Match(line);
                if (m.Success)
                {
                    int id = ParseInt(m.Groups[1].Value);
                    if (script.DeclaredAppId == 0) script.DeclaredAppId = id;
                    script.Entries.Add(new LuaEntry { AppId = id, DepotId = id, HadAddAppId = true });
                    continue;
                }

                m = AddAppIdDepot.Match(line);
                if (m.Success)
                {
                    int depot = ParseInt(m.Groups[1].Value);
                    string key = m.Groups[3].Success ? m.Groups[3].Value.Trim() : string.Empty;
                    if (key.Length > 0 && !IsHex(key))
                    {
                        message = "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行的密钥不是十六进制串";
                        return false;
                    }
                    if (script.DeclaredAppId == 0) script.DeclaredAppId = depot;
                    script.Entries.Add(new LuaEntry { DepotId = depot, Key = key, HadAddAppId = true });
                    continue;
                }

                m = ManifestIdLine.Match(line);
                if (m.Success)
                {
                    int depot = ParseInt(m.Groups[1].Value);
                    string gid = m.Groups[2].Value.Trim();
                    if (gid.Length > 0 && !IsDigits(gid))
                    {
                        message = "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行的清单号不是数字";
                        return false;
                    }
                    LuaEntry entry = script.FindOrCreate(depot);
                    entry.ManifestId = gid;
                    if (m.Groups[3].Success) entry.ManifestSize = m.Groups[3].Value;
                    continue;
                }

                if (ManifestModeLine.IsMatch(line))
                {
                    // setmanifestmode 只影响 OST 的“钉版本”行为，导入阶段不改写，原样留底。
                    script.Extra.Add(line.Trim());
                    continue;
                }

                if (line.TrimStart().StartsWith("--", StringComparison.Ordinal))
                {
                    script.Extra.Add(line.Trim());
                    continue;
                }

                // 认不出的语句不阻断（不同源会夹带 setappticket 之类），但要留原文。
                script.Extra.Add(line.Trim());
            }

            if (script.Entries.Count == 0)
            {
                message = "没有找到 addappid 语句";
                return false;
            }

            return true;
        }

        /// <summary>按后端渲染。同一份解析结果可以分别写成 ST 与 OST 两种形态。</summary>
        public string Render(LuaBackend backend)
        {
            var sb = new StringBuilder();

            for (int i = 0; i < Entries.Count; i++)
            {
                LuaEntry e = Entries[i];

                // 原文没有 addappid 的 depot（只有清单号）保持不加，避免凭空多出一个要下载的对象。
                if (e.HadAddAppId || e.HasKey)
                {
                    if (e.HasKey)
                    {
                        int flag = backend == LuaBackend.SteamTools ? 0 : 1;
                        sb.AppendLine("addappid(" + Num(e.DepotId) + "," + Num(flag) + ",\"" + e.Key + "\")");
                    }
                    else
                    {
                        sb.AppendLine("addappid(" + Num(e.DepotId) + ")");
                    }
                }

                if (e.HasManifest)
                {
                    if (backend == LuaBackend.SteamTools)
                    {
                        sb.AppendLine("setManifestid(" + Num(e.DepotId) + ",\"" + e.ManifestId + "\")");
                    }
                    else
                    {
                        string size = e.ManifestSize.Length > 0 ? e.ManifestSize : "0";
                        sb.AppendLine("setManifestid(" + Num(e.DepotId) + ",\"" + e.ManifestId + "\"," + size + ")");
                    }
                }
            }

            return sb.ToString();
        }

        public string Summary()
        {
            string head = DeclaredAppId > 0 ? ("appid " + Num(DeclaredAppId)) : "未识别 appid";
            return head + "：" + Num(DepotCount) + " 个 depot、" + Num(ManifestCount) + " 条清单、" + Num(KeyCount) + " 个密钥";
        }

        private LuaEntry FindOrCreate(int depot)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].DepotId == depot) return Entries[i];
            }
            var created = new LuaEntry { DepotId = depot };
            Entries.Add(created);
            return created;
        }

        private static int ParseInt(string s)
        {
            int n;
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            return n;
        }

        private static string Num(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        private static bool IsHex(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsDigits(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }
            return true;
        }
    }
}
