using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamToolbox.Core.Steam
{
    /// <summary>loginusers.vdf 里的一个“被记住的账号”。</summary>
    public sealed class SteamLoginAccount
    {
        public string Id;
        public string AccountName;
        public string PersonaName;
        public bool MostRecent;
        public bool AllowAutoLogin;
        public long Timestamp;

        public string Describe()
        {
            string name = !string.IsNullOrEmpty(PersonaName) ? PersonaName : AccountName;
            if (string.IsNullOrEmpty(name)) name = Id;
            string account = string.IsNullOrEmpty(AccountName) ? "无用户名" : AccountName;
            return name + "（" + account + " / " + Id + "）";
        }
    }

    /// <summary>
    /// loginusers.vdf 是 Steam 的“记住的账号”清单：MostRecent=1 决定启动进哪个号，
    /// 注册表 AutoLoginUser 决定自动登录用的用户名。切换大号/小号时两者都要改，
    /// 否则文件切干净了、Steam 起来仍然自动登进原来那个号。
    /// </summary>
    public static class LoginUsersFile
    {
        public const string RelativePath = @"config\loginusers.vdf";

        private const string RegistryPath = @"Software\Valve\Steam";

        private static readonly Regex BlockRegex = new Regex(
            "\"(?<id>\\d{17})\"\\s*\\{(?<body>[^{}]*)\\}", RegexOptions.Compiled);

        private static readonly Regex KeyValueRegex = new Regex(
            "\"(?<key>[A-Za-z]+)\"\\s*\"(?<value>[^\"]*)\"", RegexOptions.Compiled);

        /// <summary>读出全部被记住的账号；文件不存在或读不动时返回空表。</summary>
        public static List<SteamLoginAccount> Read(string steamRoot)
        {
            var list = new List<SteamLoginAccount>();
            string text;
            string reason;
            if (!TryReadText(steamRoot, out text, out reason)) return list;

            foreach (Match block in BlockRegex.Matches(text))
            {
                string body = block.Groups["body"].Value;
                var account = new SteamLoginAccount
                {
                    Id = block.Groups["id"].Value,
                    // 新版 Steam 用 AutoLogin，老版用 MostRecent，两个都要认。
                    MostRecent = string.Equals(ReadField(body, "AutoLogin"), "1", StringComparison.Ordinal)
                        || string.Equals(ReadField(body, "MostRecent"), "1", StringComparison.Ordinal),
                    AllowAutoLogin = string.Equals(ReadField(body, "AllowAutoLogin"), "1", StringComparison.Ordinal),
                    AccountName = ReadField(body, "AccountName"),
                    PersonaName = ReadField(body, "PersonaName")
                };
                long ts;
                string stampText = ReadField(body, "timestamp");
                if (stampText.Length == 0) stampText = ReadField(body, "Timestamp");
                if (long.TryParse(stampText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ts))
                {
                    account.Timestamp = ts;
                }
                list.Add(account);
            }
            return list;
        }

        /// <summary>按 id 找账号；找不到返回 null。</summary>
        public static SteamLoginAccount Find(string steamRoot, string accountId)
        {
            if (string.IsNullOrWhiteSpace(accountId)) return null;
            string wanted = accountId.Trim();
            foreach (var account in Read(steamRoot))
            {
                if (string.Equals(account.Id, wanted, StringComparison.Ordinal)) return account;
            }
            return null;
        }

        /// <summary>
        /// 把 Steam 的“下次启动登录哪个号”指向 accountId：重写 loginusers.vdf 的
        /// MostRecent / AllowAutoLogin / Timestamp，并同步注册表 AutoLoginUser。
        /// 只动这两处，不碰 Steam 的任何游戏配置。
        /// </summary>
        public static bool TrySelect(
            string steamRoot,
            string accountId,
            DateTime nowUtc,
            out SteamLoginAccount selected,
            out string message)
        {
            return TrySelect(steamRoot, accountId, nowUtc, true, out selected, out message);
        }

        /// <summary>
        /// 同上；<paramref name="touchRegistry"/> 为 false 时只改 loginusers.vdf，
        /// 不碰 HKCU（自检与 CI 用，避免动到跑测试的人自己的 Steam 设置）。
        /// </summary>
        public static bool TrySelect(
            string steamRoot,
            string accountId,
            DateTime nowUtc,
            bool touchRegistry,
            out SteamLoginAccount selected,
            out string message)
        {
            selected = null;
            message = null;

            string wanted = accountId == null ? string.Empty : accountId.Trim();
            if (wanted.Length != 17 || !IsAllDigits(wanted))
            {
                message = "大号/小号 SteamID64 必须是 17 位数字，当前是“" + (accountId ?? string.Empty) + "”";
                return false;
            }

            string text;
            string reason;
            if (!TryReadText(steamRoot, out text, out reason))
            {
                message = "读不到 loginusers.vdf：" + reason;
                return false;
            }

            if (!ContainsAccount(text, wanted))
            {
                message = "这台机器的 loginusers.vdf 里没有账号 " + wanted
                    + "（该账号从未在本机登录过）。请先用它登录一次 Steam，记账里才有这条。";
                return false;
            }

            long stamp = ToUnixSeconds(nowUtc);
            var builder = new StringBuilder();
            int cursor = 0;
            foreach (Match block in BlockRegex.Matches(text))
            {
                if (block.Index < cursor) continue;
                builder.Append(text, cursor, block.Index - cursor);

                string body = block.Groups["body"].Value;
                bool isTarget = string.Equals(block.Groups["id"].Value, wanted, StringComparison.Ordinal);
                string flag = isTarget ? "1" : "0";
                // 只改这个文件本来就在用的键：新版 Steam 认 AutoLogin，老版认 MostRecent，
                // 两个都在就一起改；都没有时补 AutoLogin（当前 Steam 的写法）。
                bool touched = false;
                if (HasField(body, "AutoLogin")) { body = WithField(body, "AutoLogin", flag); touched = true; }
                if (HasField(body, "MostRecent")) { body = WithField(body, "MostRecent", flag); touched = true; }
                if (!touched) body = WithField(body, "AutoLogin", flag);

                if (isTarget)
                {
                    if (HasField(body, "AllowAutoLogin")) body = WithField(body, "AllowAutoLogin", "1");
                    if (HasFieldIgnoreCase(body, "timestamp"))
                    {
                        Match stampKey = Regex.Match(body, "\"(?<key>timestamp)\"", RegexOptions.IgnoreCase);
                        body = WithField(body, stampKey.Groups["key"].Value,
                            stamp.ToString(CultureInfo.InvariantCulture));
                    }
                    selected = new SteamLoginAccount
                    {
                        Id = block.Groups["id"].Value,
                        AccountName = ReadField(block.Groups["body"].Value, "AccountName"),
                        PersonaName = ReadField(block.Groups["body"].Value, "PersonaName"),
                        MostRecent = true,
                        AllowAutoLogin = true,
                        Timestamp = stamp
                    };
                }

                int bodyStart = block.Groups["body"].Index - block.Index;
                builder.Append(block.Value, 0, bodyStart);
                builder.Append(body);
                builder.Append(block.Value, bodyStart + block.Groups["body"].Length,
                    block.Value.Length - bodyStart - block.Groups["body"].Length);
                cursor = block.Index + block.Value.Length;
            }
            builder.Append(text, cursor, text.Length - cursor);

            string path = Path.Combine(steamRoot, RelativePath);
            string writeReason;
            if (!TryWriteText(path, builder.ToString(), out writeReason))
            {
                message = "写 loginusers.vdf 失败：" + writeReason;
                return false;
            }

            string registryReason = null;
            if (touchRegistry && selected != null && !string.IsNullOrEmpty(selected.AccountName))
            {
                if (!TrySetAutoLoginName(selected.AccountName, out registryReason))
                {
                    message = "loginusers.vdf 已改，但注册表 AutoLoginUser 写入失败：" + registryReason;
                    return false;
                }
            }

            message = selected == null
                ? "loginusers.vdf 已更新，但没有识别出目标账号信息"
                : "Steam 下次启动将登录 " + selected.Describe();
            return true;
        }

        /// <summary>写注册表 AutoLoginUser / RememberPassword；失败返回 false 与原因。</summary>
        public static bool TrySetAutoLoginName(string accountName, out string message)
        {
            message = null;
            if (string.IsNullOrWhiteSpace(accountName))
            {
                message = "账号名称为空";
                return false;
            }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, true))
                {
                    if (key == null)
                    {
                        message = "注册表路径 HKCU\\" + RegistryPath + " 不存在（Steam 从未在本机运行过？）";
                        return false;
                    }
                    key.SetValue("AutoLoginUser", accountName, RegistryValueKind.String);
                    key.SetValue("RememberPassword", 1, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch (Exception error)
            {
                message = error.GetType().Name + "：" + error.Message;
                return false;
            }
        }

        private static bool TryReadText(string steamRoot, out string text, out string reason)
        {
            text = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                reason = "Steam 根目录为空";
                return false;
            }
            string path = Path.Combine(steamRoot, RelativePath);
            try
            {
                if (!File.Exists(path))
                {
                    reason = "文件不存在：" + path;
                    return false;
                }
                text = File.ReadAllText(path, Encoding.UTF8);
                return true;
            }
            catch (Exception error)
            {
                reason = error.GetType().Name + "：" + error.Message;
                return false;
            }
        }

        private static bool TryWriteText(string path, string text, out string reason)
        {
            reason = null;
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    string backup = path + ".bak-login";
                    File.Copy(path, backup, true);
                    File.Replace(temp, path, null, true);
                }
                else
                {
                    File.Move(temp, path);
                }
                return true;
            }
            catch (Exception error)
            {
                reason = error.GetType().Name + "：" + error.Message;
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                return false;
            }
        }

        private static bool ContainsAccount(string text, string wanted)
        {
            return text.IndexOf("\"" + wanted + "\"", StringComparison.Ordinal) >= 0;
        }

        private static bool HasField(string body, string key)
        {
            return body.IndexOf("\"" + key + "\"", StringComparison.Ordinal) >= 0;
        }

        private static bool HasFieldIgnoreCase(string body, string key)
        {
            return body.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ReadField(string body, string key)        {
            foreach (Match match in KeyValueRegex.Matches(body))
            {
                if (string.Equals(match.Groups["key"].Value, key, StringComparison.Ordinal))
                    return match.Groups["value"].Value;
            }
            return string.Empty;
        }

        /// <summary>只改一个键的值，保留原有的制表符与换行；键不存在时补一行。</summary>
        private static string WithField(string body, string key, string value)
        {
            var regex = new Regex("\"(?<key>" + Regex.Escape(key) + ")\"(?<gap>\\s*)\"[^\"]*\"");
            if (regex.IsMatch(body))
            {
                return regex.Replace(body, delegate(Match match)
                {
                    return "\"" + match.Groups["key"].Value + "\"" + match.Groups["gap"].Value + "\"" + value + "\"";
                }, 1);
            }

            string trimmed = body.TrimEnd();
            string tail = body.Substring(trimmed.Length);
            return trimmed + "\r\n\t\t\"" + key + "\"\t\t\"" + value + "\"" + (tail.Length == 0 ? "\r\n\t\t" : tail);
        }

        private static bool IsAllDigits(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9') return false;
            }
            return true;
        }

        private static long ToUnixSeconds(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }
    }
}
