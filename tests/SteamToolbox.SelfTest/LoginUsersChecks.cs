using System;
using System.IO;
using System.Text;
using SteamToolbox.Core.Steam;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// loginusers.vdf 的账号切换：老版 Steam 认 MostRecent、新版认 AutoLogin，
    /// 两种格式都要能切；只改这几个标志与时间戳，其它账号的字段原样保留。
    /// </summary>
    internal static class LoginUsersChecks
    {
        private const string BigId = "76561190000000001";
        private const string SmallId = "76561190000000002";
        private static readonly DateTime Moment = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        private const string MomentStamp = "1767323045";

        public static void Run(Action<string, bool> check)
        {
            string root = Path.Combine(Path.GetTempPath(), "st-loginusers-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "config"));

                // 1) 老格式：MostRecent + AllowAutoLogin + Timestamp
                Write(root, Legacy(mostRecent: SmallId));
                bool ok = LoginUsersFile.TrySelect(
                    root, BigId, Moment, false, out SteamLoginAccount account, out string message);
                string legacyAfter = Text(root);

                check("loginusers（老格式）：切大号把 MostRecent 换成大号，其它账号清零",
                    ok && account != null && account.Id == BigId && account.AccountName == "bigaccount"
                    && FieldOf(legacyAfter, BigId, "MostRecent") == "1"
                    && FieldOf(legacyAfter, SmallId, "MostRecent") == "0"
                    && legacyAfter.Contains("\"PersonaName\"\t\t\"Big\"")
                    && legacyAfter.Contains("\"PersonaName\"\t\t\"Small\"")
                    && !string.IsNullOrEmpty(message));

                check("loginusers：目标账号 TimeStamp 写成传入时刻（UTC 秒）",
                    FieldOf(legacyAfter, BigId, "Timestamp") == MomentStamp);

                var reread = LoginUsersFile.Find(root, BigId);
                check("loginusers：改完能重新解析出大号且标记为最近登录",
                    reread != null && reread.MostRecent && reread.AccountName == "bigaccount"
                    && reread.PersonaName == "Big");

                check("loginusers：其它账号字段原样保留",
                    FieldOf(legacyAfter, SmallId, "RememberPassword") == "1"
                    && FieldOf(legacyAfter, SmallId, "PersonaName") == "Small"
                    && CountOf(legacyAfter, "\"AccountName\"") == 2);

                // 2) 新格式：AutoLogin + 小写 timestamp，不许额外塞进 MostRecent
                Write(root, Current(autoLogin: SmallId));
                bool currentOk = LoginUsersFile.TrySelect(
                    root, BigId, Moment, false, out SteamLoginAccount currentAccount, out string currentMessage);
                string currentAfter = Text(root);

                check("loginusers（新格式）：切大号把 AutoLogin 换到大号",
                    currentOk && currentAccount != null && currentAccount.Id == BigId
                    && FieldOf(currentAfter, BigId, "AutoLogin") == "1"
                    && FieldOf(currentAfter, SmallId, "AutoLogin") == "0"
                    && FieldOf(currentAfter, BigId, "timestamp") == MomentStamp
                    && !currentAfter.Contains("\"MostRecent\"")
                    && !string.IsNullOrEmpty(currentMessage));

                // 3) 两个标志键都没有时，补当前 Steam 用的 AutoLogin
                Write(root, "\"users\"\r\n{\r\n\t\"" + BigId + "\"\r\n\t{\r\n"
                    + "\t\t\"AccountName\"\t\t\"bigaccount\"\r\n"
                    + "\t\t\"PersonaName\"\t\t\"Big\"\r\n"
                    + "\t}\r\n}\r\n");
                bool patched = LoginUsersFile.TrySelect(
                    root, BigId, Moment, false, out SteamLoginAccount patchedAccount, out string patchedMessage);
                string patchedText = Text(root);
                check("loginusers：缺登录标志时补写 AutoLogin",
                    patched && patchedAccount != null && !string.IsNullOrEmpty(patchedMessage)
                    && FieldOf(patchedText, BigId, "AutoLogin") == "1"
                    && !patchedText.Contains("\"MostRecent\""));

                // 4) 目标账号不在清单里（本机从未登录过）时不许动文件
                Write(root, Current(autoLogin: SmallId));
                string before = Text(root);
                bool missing = LoginUsersFile.TrySelect(
                    root, "76561190000000009", Moment, false, out SteamLoginAccount none, out string missingMessage);
                check("loginusers：清单里没有该账号时失败且不改文件",
                    !missing && none == null && Text(root) == before && !string.IsNullOrEmpty(missingMessage));

                bool badId = LoginUsersFile.TrySelect(
                    root, "12345", Moment, false, out SteamLoginAccount badAccount, out string badMessage);
                check("loginusers：非 17 位 id 直接拒绝",
                    !badId && badAccount == null && !string.IsNullOrEmpty(badMessage));

                check("loginusers：没有 loginusers.vdf 时失败而不是抛异常",
                    !LoginUsersFile.TrySelect(
                        Path.Combine(root, "nope"), BigId, Moment, false,
                        out SteamLoginAccount _, out string noFileMessage)
                    && !string.IsNullOrEmpty(noFileMessage));

                var list = LoginUsersFile.Read(root);
                check("loginusers：Read 能列出全部账号（当前文件 2 个）", list.Count == 2);
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception) { }
            }
        }

        private static string Legacy(string mostRecent)
        {
            var sb = new StringBuilder();
            sb.AppendLine("\"users\"");
            sb.AppendLine("{");
            sb.AppendLine("\t\"" + BigId + "\"");
            sb.AppendLine("\t{");
            sb.AppendLine("\t\t\"AccountName\"\t\t\"bigaccount\"");
            sb.AppendLine("\t\t\"PersonaName\"\t\t\"Big\"");
            sb.AppendLine("\t\t\"RememberPassword\"\t\t\"1\"");
            sb.AppendLine("\t\t\"Timestamp\"\t\t\"1700000000\"");
            sb.AppendLine("\t\t\"MostRecent\"\t\t\"" + (mostRecent == BigId ? "1" : "0") + "\"");
            sb.AppendLine("\t\t\"AllowAutoLogin\"\t\t\"1\"");
            sb.AppendLine("\t}");
            sb.AppendLine("\t\"" + SmallId + "\"");
            sb.AppendLine("\t{");
            sb.AppendLine("\t\t\"AccountName\"\t\t\"smallaccount\"");
            sb.AppendLine("\t\t\"PersonaName\"\t\t\"Small\"");
            sb.AppendLine("\t\t\"RememberPassword\"\t\t\"1\"");
            sb.AppendLine("\t\t\"Timestamp\"\t\t\"1700000000\"");
            sb.AppendLine("\t\t\"MostRecent\"\t\t\"" + (mostRecent == SmallId ? "1" : "0") + "\"");
            sb.AppendLine("\t\t\"AllowAutoLogin\"\t\t\"1\"");
            sb.AppendLine("\t}");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string Current(string autoLogin)
        {
            var sb = new StringBuilder();
            sb.AppendLine("\"users\"");
            sb.AppendLine("{");
            sb.AppendLine("\t\"" + BigId + "\"");
            sb.AppendLine("\t{");
            sb.AppendLine("\t\t\"AccountName\"\t\t\"bigaccount\"");
            sb.AppendLine("\t\t\"PersonaName\"\t\t\"Big\"");
            sb.AppendLine("\t\t\"RememberPassword\"\t\t\"1\"");
            sb.AppendLine("\t\t\"AutoLogin\"\t\t\"" + (autoLogin == BigId ? "1" : "0") + "\"");
            sb.AppendLine("\t\t\"timestamp\"\t\t\"1797372379\"");
            sb.AppendLine("\t}");
            sb.AppendLine("\t\"" + SmallId + "\"");
            sb.AppendLine("\t{");
            sb.AppendLine("\t\t\"AccountName\"\t\t\"smallaccount\"");
            sb.AppendLine("\t\t\"PersonaName\"\t\t\"Small\"");
            sb.AppendLine("\t\t\"RememberPassword\"\t\t\"1\"");
            sb.AppendLine("\t\t\"AutoLogin\"\t\t\"" + (autoLogin == SmallId ? "1" : "0") + "\"");
            sb.AppendLine("\t\t\"timestamp\"\t\t\"1797372379\"");
            sb.AppendLine("\t}");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static void Write(string root, string text)
        {
            string directory = Path.Combine(root, "config");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "loginusers.vdf"), text, new UTF8Encoding(false));
        }

        private static string Text(string root)
        {
            return File.ReadAllText(Path.Combine(root, LoginUsersFile.RelativePath));
        }

        private static string FieldOf(string text, string id, string key)
        {
            int start = text.IndexOf("\"" + id + "\"", StringComparison.Ordinal);
            if (start < 0) return null;
            int open = text.IndexOf('{', start);
            int close = text.IndexOf('}', open < 0 ? start : open);
            if (open < 0 || close < 0) return null;

            int keyAt = text.IndexOf("\"" + key + "\"", open, StringComparison.Ordinal);
            if (keyAt < 0 || keyAt > close) return null;

            int firstQuote = text.IndexOf('"', keyAt + key.Length + 2);
            if (firstQuote < 0 || firstQuote > close) return null;
            int secondQuote = text.IndexOf('"', firstQuote + 1);
            if (secondQuote < 0 || secondQuote > close) return null;
            return text.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
        }

        private static int CountOf(string text, string token)
        {
            int count = 0;
            int at = 0;
            while ((at = text.IndexOf(token, at, StringComparison.Ordinal)) >= 0)
            {
                count++;
                at += token.Length;
            }
            return count;
        }
    }
}
