using System;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// C1/C4/A1/A3 的只读配置探测。只读取传入根目录下的 config 文件，不解析外部引用。
    /// </summary>
    public static class ConfigFileProbe
    {
        public const int MaxBytes = 4 * 1024 * 1024;
        public const string C1ItemId = "C1";
        public const string C1ItemName = "config.vdf 可解析（VDF 语法）";
        public const string C4ItemId = "C4";
        public const string C4ItemName = "loginusers.vdf 账号记录数";
        public const string A1ItemId = "A1";
        public const string A1ItemName = "当前登录身份（SteamID / 账号名）";
        public const string A3ItemId = "A3";
        public const string A3ItemName = "最近登录时间";

        private const string Group = "配置与痕迹";
        private const string AccountGroup = "账号态";
        private const string ConfigRelative = @"config\config.vdf";
        private const string LoginUsersRelative = @"config\loginusers.vdf";

        public static CheckItem ProbeC1(string steamRoot)
        {
            return Probe(steamRoot, ConfigRelative, false, C1ItemId, C1ItemName);
        }

        public static CheckItem ProbeC4(string steamRoot)
        {
            return Probe(steamRoot, LoginUsersRelative, true, C4ItemId, C4ItemName);
        }

        /// <summary>
        /// A1：只判断是否存在唯一的“最近记录身份候选”，不返回账号名、SteamID、原值或路径。
        /// 即使 MostRecent 与 Timestamp 都有效，这里也只能给出 Inferred，不能证明当前会话身份。
        /// </summary>
        public static CheckItem ProbeA1(string steamRoot)
        {
            var item = new CheckItem(A1ItemId, A1ItemName, AccountGroup, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;

            VdfReadResult result = ReadFile(steamRoot, LoginUsersRelative);
            switch (result.Status)
            {
                case VdfReadStatus.Ok:
                    if (result.UsersShapeInvalid)
                    {
                        Unknown(item, "users 结构无法识别");
                    }
                    else if (!result.UsersFound || result.UserCount == 0)
                    {
                        Inferred(item, CheckResult.Absent, "没有可用的账号记录");
                    }
                    else if (result.MostRecentShapeInvalid)
                    {
                        Unknown(item, "最近记录标识无法识别");
                    }
                    else if (result.MostRecentAccountCount > 1)
                    {
                        Unknown(item, "最近记录身份候选不唯一");
                    }
                    else if (result.MostRecentAccountCount == 1)
                    {
                        if (result.MostRecentWithoutTimestamp)
                        {
                            Unknown(item, "最近记录候选缺少有效时间");
                        }
                        else
                        {
                            Inferred(item, CheckResult.Present,
                                "存在最近记录中的身份候选；不能证明当前会话身份");
                        }
                    }
                    else if (!result.MostRecentFound)
                    {
                        Unknown(item, "没有最近记录标识");
                    }
                    else
                    {
                        Inferred(item, CheckResult.Absent, "没有可用的最近记录身份候选");
                    }
                    break;

                case VdfReadStatus.Missing:
                    Unknown(item, "loginusers.vdf 不存在");
                    break;

                case VdfReadStatus.Malformed:
                    Unknown(item, "loginusers.vdf 语法损坏");
                    break;

                case VdfReadStatus.Unsupported:
                    Unknown(item, "未支持指令（#base/#include/条件）");
                    break;

                case VdfReadStatus.TooLarge:
                    Unknown(item, "文件超过读取上限");
                    break;

                case VdfReadStatus.TooDeep:
                    Unknown(item, "嵌套深度超过上限");
                    break;

                case VdfReadStatus.RootUnavailable:
                    Unknown(item, "根目录不可用");
                    break;

                default:
                    Unknown(item, "读取失败");
                    break;
            }

            return item;
        }

        /// <summary>
        /// A3：只从 users 下纯数字账号对象的 Timestamp 标量取最近的有效 Unix 秒。
        /// MostRecent 不参与判定；不返回账号名、SteamID、原值或路径。
        /// </summary>
        public static LastLoginProbeResult ProbeA3(string steamRoot)
        {
            var item = new CheckItem(A3ItemId, A3ItemName, AccountGroup, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;

            VdfReadResult result = ReadFile(steamRoot, LoginUsersRelative);
            switch (result.Status)
            {
                case VdfReadStatus.Ok:
                    if (result.UsersShapeInvalid)
                    {
                        Unknown(item, "users 结构无法识别");
                    }
                    else if (!result.LatestTimestamp.HasValue)
                    {
                        Unknown(item, "无有效 Timestamp");
                    }
                    else
                    {
                        return LatestTimestamp(item, result.LatestTimestamp.Value);
                    }
                    break;

                case VdfReadStatus.Missing:
                    Unknown(item, "loginusers.vdf 不存在");
                    break;

                case VdfReadStatus.Malformed:
                    Unknown(item, "loginusers.vdf 语法损坏");
                    break;

                case VdfReadStatus.Unsupported:
                    Unknown(item, "未支持指令（#base/#include/条件）");
                    break;

                case VdfReadStatus.TooLarge:
                    Unknown(item, "文件超过读取上限");
                    break;

                case VdfReadStatus.TooDeep:
                    Unknown(item, "嵌套深度超过上限");
                    break;

                case VdfReadStatus.RootUnavailable:
                    Unknown(item, "根目录不可用");
                    break;

                default:
                    Unknown(item, "读取失败");
                    break;
            }

            return new LastLoginProbeResult(item, null);
        }

        private static LastLoginProbeResult LatestTimestamp(CheckItem item, long seconds)
        {
            DateTimeOffset utc;
            DateTimeOffset local;
            try
            {
                utc = DateTimeOffset.FromUnixTimeSeconds(seconds);
                local = utc.ToLocalTime();
            }
            catch (ArgumentOutOfRangeException)
            {
                Unknown(item, "Timestamp 超出可转换范围");
                return new LastLoginProbeResult(item, null);
            }

            item.Result = CheckResult.Present;
            item.Evi = Evidence.Verified;
            item.Basis = "最近历史登录时间："
                + local.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            return new LastLoginProbeResult(item, utc);
        }

        private static CheckItem Probe(
            string steamRoot, string relativePath, bool countUsers, string id, string name)
        {
            var item = new CheckItem(id, name, Group, true);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;

            VdfReadResult result = ReadFile(steamRoot, relativePath);
            switch (result.Status)
            {
                case VdfReadStatus.Ok:
                    if (countUsers)
                    {
                        if (result.UsersShapeInvalid)
                        {
                            Unknown(item, "语法有效；users 不是对象");
                        }
                        else if (!result.UsersFound)
                        {
                            Verified(item, CheckResult.Absent,
                                "语法有效；users 对象不存在，账号对象 0 个");
                        }
                        else if (result.UserCount > 0)
                        {
                            Verified(item, CheckResult.Present,
                                "语法有效；users 下账号对象 " + result.UserCount + " 个");
                        }
                        else
                        {
                            Verified(item, CheckResult.Absent,
                                "语法有效；users 下账号对象 0 个");
                        }
                    }
                    else
                    {
                        Verified(item, CheckResult.Present, "VDF 语法有效");
                    }
                    break;

                case VdfReadStatus.Missing:
                    Verified(item, CheckResult.Absent,
                        countUsers ? "loginusers.vdf 不存在" : "config.vdf 不存在");
                    break;

                case VdfReadStatus.Malformed:
                    if (countUsers)
                    {
                        Unknown(item, "loginusers.vdf 语法损坏");
                    }
                    else
                    {
                        Verified(item, CheckResult.Absent, "VDF 语法损坏");
                    }
                    break;

                case VdfReadStatus.Unsupported:
                    Unknown(item, "未支持指令（#base/#include/条件），无法安全判定");
                    break;

                case VdfReadStatus.TooLarge:
                    Unknown(item, "文件超过读取上限");
                    break;

                case VdfReadStatus.TooDeep:
                    Unknown(item, "嵌套深度超过上限");
                    break;

                case VdfReadStatus.RootUnavailable:
                    Unknown(item, "根目录不可用：" + result.Reason);
                    break;

                default:
                    Unknown(item, "读取失败：" + result.Reason);
                    break;
            }

            return item;
        }

        private static void Inferred(CheckItem item, CheckResult result, string basis)
        {
            item.Result = result;
            item.Evi = Evidence.Inferred;
            item.Basis = basis;
        }

        private static void Verified(CheckItem item, CheckResult result, string basis)
        {
            item.Result = result;
            item.Evi = Evidence.Verified;
            item.Basis = basis;
        }

        private static void Unknown(CheckItem item, string basis)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = basis;
        }

        private static VdfReadResult ReadFile(string steamRoot, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Fail(VdfReadStatus.RootUnavailable, "Steam 根路径为空");
            }

            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return Fail(VdfReadStatus.RootUnavailable, rootReason);
            }

            string path;
            string pathReason;
            if (!TryCombine(steamRoot, relativePath, out path, out pathReason))
            {
                return Fail(VdfReadStatus.RootUnavailable, pathReason);
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return Fail(VdfReadStatus.IoError, "同名路径是目录而非文件");
                }

                long length = new FileInfo(path).Length;
                if (length > MaxBytes)
                {
                    return Fail(VdfReadStatus.TooLarge, "文件超过读取上限");
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(
                    stream, new UTF8Encoding(false, true), true))
                {
                    return VdfParser.Parse(reader, MaxBytes);
                }
            }
            catch (FileNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(VdfReadStatus.Missing, null);
                }
                return Fail(VdfReadStatus.RootUnavailable, reason);
            }
            catch (DirectoryNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(VdfReadStatus.Missing, null);
                }
                return Fail(VdfReadStatus.RootUnavailable, reason);
            }
            catch (DecoderFallbackException)
            {
                return Fail(VdfReadStatus.IoError, "文件不是有效 UTF-8");
            }
            catch (UnauthorizedAccessException)
            {
                return Fail(VdfReadStatus.IoError, "无权限读取文件");
            }
            catch (SecurityException)
            {
                return Fail(VdfReadStatus.IoError, "无权限读取文件");
            }
            catch (PathTooLongException)
            {
                return Fail(VdfReadStatus.IoError, "探测路径过长");
            }
            catch (NotSupportedException)
            {
                return Fail(VdfReadStatus.IoError, "路径格式不受支持");
            }
            catch (IOException)
            {
                return Fail(VdfReadStatus.IoError, "读取文件失败");
            }
            catch (ArgumentException)
            {
                return Fail(VdfReadStatus.IoError, "路径无效");
            }
        }

        /// <summary>
        /// 有界读取配置原文，供 C5 用独立 VDF 扫描器定位键值；不解析外部引用。
        /// 文件缺失与存在但不可读分别返回 Missing / IoError。
        /// </summary>
        internal static VdfReadResult ReadText(
            string steamRoot, string relativePath, out string text)
        {
            text = null;
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Fail(VdfReadStatus.RootUnavailable, "Steam 根路径为空");
            }

            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return Fail(VdfReadStatus.RootUnavailable, rootReason);
            }

            string path;
            string pathReason;
            if (!TryCombine(steamRoot, relativePath, out path, out pathReason))
            {
                return Fail(VdfReadStatus.RootUnavailable, pathReason);
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return Fail(VdfReadStatus.IoError, "同名路径是目录而非文件");
                }

                long length = new FileInfo(path).Length;
                if (length > MaxBytes)
                {
                    return Fail(VdfReadStatus.TooLarge, "文件超过读取上限");
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(
                    stream, new UTF8Encoding(false, true), true))
                {
                    var textBuilder = new StringBuilder(
                        (int)Math.Min(length, 4096L));
                    var buffer = new char[8192];
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (textBuilder.Length > MaxBytes - read)
                        {
                            return Fail(VdfReadStatus.TooLarge, "文件超过读取上限");
                        }
                        textBuilder.Append(buffer, 0, read);
                    }
                    text = textBuilder.ToString();
                    return new VdfReadResult { Status = VdfReadStatus.Ok };
                }
            }
            catch (FileNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(VdfReadStatus.Missing, null);
                }
                return Fail(VdfReadStatus.RootUnavailable, reason);
            }
            catch (DirectoryNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(VdfReadStatus.Missing, null);
                }
                return Fail(VdfReadStatus.RootUnavailable, reason);
            }
            catch (DecoderFallbackException)
            {
                return Fail(VdfReadStatus.IoError, "文件不是有效 UTF-8");
            }
            catch (UnauthorizedAccessException)
            {
                return Fail(VdfReadStatus.IoError, "无权限读取文件");
            }
            catch (SecurityException)
            {
                return Fail(VdfReadStatus.IoError, "无权限读取文件");
            }
            catch (PathTooLongException)
            {
                return Fail(VdfReadStatus.IoError, "探测路径过长");
            }
            catch (NotSupportedException)
            {
                return Fail(VdfReadStatus.IoError, "路径格式不受支持");
            }
            catch (IOException)
            {
                return Fail(VdfReadStatus.IoError, "读取文件失败");
            }
            catch (ArgumentException)
            {
                return Fail(VdfReadStatus.IoError, "路径无效");
            }
        }

        private static bool TryCheckRoot(string root, out string reason)
        {
            reason = null;
            try
            {
                FileAttributes attributes = File.GetAttributes(root);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    reason = "Steam 根路径不是目录";
                    return false;
                }
                return true;
            }
            catch (FileNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限读取 Steam 根目录";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限读取 Steam 根目录";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持";
                return false;
            }
            catch (IOException)
            {
                reason = "读取 Steam 根目录失败";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效";
                return false;
            }
        }

        private static bool TryCombine(
            string root, string relativePath, out string path, out string reason)
        {
            path = null;
            reason = null;
            try
            {
                path = Path.Combine(root, relativePath);
                return true;
            }
            catch (ArgumentException)
            {
                reason = "探测路径无效";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "探测路径格式不受支持";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "探测路径过长";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限构造探测路径";
                return false;
            }
        }

        private static VdfReadResult Fail(VdfReadStatus status, string reason)
        {
            return new VdfReadResult { Status = status, Reason = reason };
        }
    }

    /// <summary>A3 的强类型结果；LatestUtc 为空表示无法确定，非空时保持 UTC 偏移。</summary>
    public sealed class LastLoginProbeResult
    {
        public CheckItem Item { get; private set; }
        public DateTimeOffset? LatestUtc { get; private set; }

        public LastLoginProbeResult(CheckItem item, DateTimeOffset? latestUtc)
        {
            Item = item;
            LatestUtc = latestUtc;
        }
    }
}
