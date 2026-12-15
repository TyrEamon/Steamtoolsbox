using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core
{
    /// <summary>
    /// 输出前脱敏。只用于日志/报告/剪贴板，绝不用于恢复来源文件——
    /// 脱敏后的内容无法还原原始字节，哈希必然不一致。
    /// </summary>
    public static class Redactor
    {
        private static readonly Regex SteamId64 = new Regex(@"\b7656\d{13}\b", RegexOptions.Compiled);
        private static readonly Regex UserProfile = new Regex(@"[A-Za-z]:\\Users\\[^\\\s""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // JSON/双引号内路径可含空格和单引号；先整段替换，避免暴露路径尾部。
        private static readonly Regex QuotedDrivePath = new Regex(@"(?<="")[A-Za-z]:\\{1,2}[^""\r\n]*(?="")", RegexOptions.Compiled);
        private static readonly Regex QuotedPathMask = new Regex(@"(?<="")<PATH>[^""\r\n]*(?="")", RegexOptions.Compiled);
        // 普通文本路径覆盖空格，保守脱敏到行尾或报告/引号分隔符。
        private static readonly Regex DrivePath = new Regex(@"\b[A-Za-z]:\\{1,2}[^""'\r\n|<>]*", RegexOptions.Compiled);
        private static readonly Regex Jwt = new Regex(@"eyJ[A-Za-z0-9_\-\.]{20,}", RegexOptions.Compiled);
        private static readonly Regex LongBlob = new Regex(@"\b[A-Za-z0-9+/=_\-]{40,}\b", RegexOptions.Compiled);
        private static readonly Regex AccountId = new Regex(@"\bAU[0-9]{6,}\b", RegexOptions.Compiled);

        private static readonly List<string> Extra = new List<string>();

        /// <summary>登记额外敏感词（账号名等无法用正则识别的），只在本进程内生效。</summary>
        public static void AddSensitive(string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !Extra.Contains(value)) Extra.Add(value);
        }

        public static string Clean(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            string s = input;
            s = QuotedDrivePath.Replace(s, "<PATH>");
            s = QuotedPathMask.Replace(s, "<PATH>");
            s = SteamId64.Replace(s, "<STEAMID64>");
            s = Jwt.Replace(s, "<TOKEN>");
            s = DrivePath.Replace(s, "<PATH>");
            s = UserProfile.Replace(s, @"%USERPROFILE%");
            s = AccountId.Replace(s, "<ACCOUNT_ID>");
            s = LongBlob.Replace(s, "<BLOB>");

            foreach (var e in Extra)
                s = s.Replace(e, "<REDACTED>");

            return s;
        }
    }
}
