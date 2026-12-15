using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SteamToolbox.Core
{
    /// <summary>
    /// 启动配置指针固定放 %LOCALAPPDATA%，运行数据（data/logs/backups）默认放 E 盘，
    /// 避免继续占用 C 盘（C 盘当前仅剩约 2.3 GB）。
    /// </summary>
    public sealed class AppSettings
    {
        public const string DefaultSteamRoot = @"D:\steam";

        public string SteamRoot = DefaultSteamRoot;
        public string DataRoot = DefaultDataRoot();
        public string BackupRoot;
        public bool ConfirmEveryWrite = true;
        public int SnapshotKeep = 10;
        public bool DiagnosticsOnStart = true;

        public static string DefaultDataRoot()
        {
            try
            {
                if (Directory.Exists(@"E:\")) return @"E:\SteamToolbox";
            }
            catch (Exception) { }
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
                    }
                }
            }
            catch (Exception) { /* 配置损坏回退默认值，不阻断启动 */ }
            return s;
        }

        public void Save()
        {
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
                File.WriteAllText(PointerPath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception) { }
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
