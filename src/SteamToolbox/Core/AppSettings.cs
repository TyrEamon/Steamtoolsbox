using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SteamToolbox.Core
{
    /// <summary>
    /// 首次使用由用户选择 Steam 根；配置与运行数据默认属于当前 Windows 用户。
    /// 数据根与备份根可配置，不依赖特定盘符或开发者机器。
    /// </summary>
    public sealed class AppSettings
    {
        public const string DefaultSteamRoot = "";

        public string SteamRoot = DefaultSteamRoot;
        public string DataRoot = DefaultDataRoot();
        public string BackupRoot;
        public bool ConfirmEveryWrite = true;
        public int SnapshotKeep = 10;
        public bool DiagnosticsOnStart = true;
        public bool PersistSettings = true;

        // 真实切换需要的三个外部位置：SteamTools.exe、OST 注入源、小号 SteamID64。
        public string SteamToolsExe;
        public string OstSourceRoot;
        public string SmallAccountId;

        /// <summary>Hubcap Manifest 的 API 密钥。只落在本机 settings.ini，绝不进仓库。</summary>
        public string HubcapKey;

        /// <summary>听雨的蛙云清单要 Steam 登录，这里存浏览器发下来的整串 Cookie。只落本机。</summary>
        public string TingyuCookie;

        /// <summary>配 Cookie 一起用的 UA（Cloudflare 的凭证绑 UA），不填就退回默认那串。</summary>
        public string TingyuUserAgent;
        public bool StopSteamBeforeSwitch = true;
        public bool LaunchAfterSwitch = true;

        public static string DefaultDataRoot()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamToolbox");
        }

        public static string PointerPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamToolbox", "settings.ini");
            }
        }

        public string ResolvedBackupRoot
        {
            get { return string.IsNullOrWhiteSpace(BackupRoot) ? Path.Combine(DataRoot, "backups") : BackupRoot; }
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(PointerPath)) return s;
                foreach (var raw in File.ReadAllLines(PointerPath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "steamroot": s.SteamRoot = v; break;
                        case "dataroot": if (v.Length > 0) s.DataRoot = v; break;
                        case "backuproot": s.BackupRoot = v; break;
                        case "confirmeverywrite": s.ConfirmEveryWrite = ParseBool(v, true); break;
                        case "snapshotkeep": s.SnapshotKeep = ParseInt(v, 10); break;
                        case "diagnosticsonstart": s.DiagnosticsOnStart = ParseBool(v, true); break;
                        case "steamtoolsexe": s.SteamToolsExe = v; break;
                        case "ostsourceroot": s.OstSourceRoot = v; break;
                        case "smallaccountid": s.SmallAccountId = v; break;
                        case "hubcapkey": s.HubcapKey = v; break;
                        case "tingyucookie": s.TingyuCookie = v; break;
                case "tingyuua": s.TingyuUserAgent = v; break;
                        case "stopsteambeforeswitch": s.StopSteamBeforeSwitch = ParseBool(v, true); break;
                        case "launchafterswitch": s.LaunchAfterSwitch = ParseBool(v, true); break;
                    }
                }
            }
            catch (Exception) { /* 配置损坏回退默认值，不阻断启动 */ }
            return s;
        }

        public bool Save()
        {
            if (!PersistSettings) return true;
            try
            {
                var dir = Path.GetDirectoryName(PointerPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("# SteamToolbox 启动配置（指针文件，不含敏感信息）");
                sb.AppendLine("steamroot=" + SteamRoot);
                sb.AppendLine("dataroot=" + DataRoot);
                sb.AppendLine("backuproot=" + BackupRoot);
                sb.AppendLine("confirmeverywrite=" + (ConfirmEveryWrite ? "1" : "0"));
                sb.AppendLine("snapshotkeep=" + SnapshotKeep.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("diagnosticsonstart=" + (DiagnosticsOnStart ? "1" : "0"));
                sb.AppendLine("steamtoolsexe=" + (SteamToolsExe ?? string.Empty));
                sb.AppendLine("ostsourceroot=" + (OstSourceRoot ?? string.Empty));
                sb.AppendLine("smallaccountid=" + (SmallAccountId ?? string.Empty));
                sb.AppendLine("hubcapkey=" + (HubcapKey ?? string.Empty));
                sb.AppendLine("tingyucookie=" + (TingyuCookie ?? string.Empty));
            sb.AppendLine("tingyuua=" + (TingyuUserAgent ?? string.Empty));
                sb.AppendLine("stopsteambeforeswitch=" + (StopSteamBeforeSwitch ? "1" : "0"));
                sb.AppendLine("launchafterswitch=" + (LaunchAfterSwitch ? "1" : "0"));
                File.WriteAllText(PointerPath, sb.ToString(), Encoding.UTF8);
                return true;
            }
            catch (Exception) { return false; }
        }

        private static bool ParseBool(string v, bool fallback)
        {
            if (string.IsNullOrEmpty(v)) return fallback;
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "on") return true;
            if (v == "0" || v == "false" || v == "no" || v == "off") return false;
            return fallback;
        }

        private static int ParseInt(string v, int fallback)
        {
            int n;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0 ? n : fallback;
        }
    }
}


