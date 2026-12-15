using System;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Diag
{
    /// <summary>目录计数探测结果；Count 为空表示无法确定，不能用 0 冒充失败。</summary>
    public sealed class DirectoryCountResult
    {
        public CheckItem Item;
        public int? Count;
    }

    /// <summary>
    /// C3/C6 的只读目录计数。只枚举直接子项，不递归、不读取文件内容、不写盘。
    /// 不使用 Exists 类 API，以免把权限或 IO 失败误当成目录不存在。
    /// </summary>
    public static class DirectoryCountProbe
    {
        public const string C3ItemId = "C3";
        public const string C3ItemName = @"config\st-plug-in 条目数";
        public const string C3RelativePath = @"config\st-plug-in";

        public const string C6ItemId = "C6";
        public const string C6ItemName = "userdata 下 accountId 目录数";
        public const string C6RelativePath = "userdata";

        private const string Group = "配置与痕迹";

        public static DirectoryCountResult ProbeC3(string steamRoot)
        {
            DirectoryCountResult result = NewResult(C3ItemId, C3ItemName);
            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return Unknown(result, rootReason);
            }

            string configPath;
            string pathReason;
            if (!TryCombine(steamRoot, "config", out configPath, out pathReason))
            {
                return Unknown(result, pathReason);
            }

            DirectoryFact config = InspectDirectory(configPath, steamRoot);
            if (config.State == DirectoryState.File)
            {
                return Unknown(result, "config 不是目录");
            }
            if (config.State == DirectoryState.Missing)
            {
                result.Count = 0;
                return Verified(result, CheckResult.Present, "目录不存在，条目 0 个");
            }
            if (config.State == DirectoryState.Unavailable)
            {
                return Unknown(result, "配置目录不可用：" + config.Detail);
            }

            string targetPath;
            if (!TryCombine(steamRoot, C3RelativePath, out targetPath, out pathReason))
            {
                return Unknown(result, pathReason);
            }

            DirectoryFact target = InspectDirectory(targetPath, steamRoot);
            if (target.State == DirectoryState.File)
            {
                return Unknown(result, "st-plug-in 不是目录");
            }
            if (target.State == DirectoryState.Missing)
            {
                result.Count = 0;
                return Verified(result, CheckResult.Present, "目录不存在，条目 0 个");
            }
            if (target.State == DirectoryState.Unavailable)
            {
                return Unknown(result, "st-plug-in 目录不可用：" + target.Detail);
            }

            int count;
            string reason;
            if (!TryCountEntries(targetPath, steamRoot, false, out count, out reason))
            {
                return Unknown(result, "st-plug-in 目录不可用：" + reason);
            }

            result.Count = count;
            // STATES：0 个条目 -> Present；有插件条目 -> Absent。
            return Verified(result,
                count == 0 ? CheckResult.Present : CheckResult.Absent,
                "目录条目 " + count + " 个");
        }

        public static DirectoryCountResult ProbeC6(string steamRoot)
        {
            DirectoryCountResult result = NewResult(C6ItemId, C6ItemName);
            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return Unknown(result, rootReason);
            }

            string userDataPath;
            string pathReason;
            if (!TryCombine(steamRoot, C6RelativePath, out userDataPath, out pathReason))
            {
                return Unknown(result, pathReason);
            }

            DirectoryFact userData = InspectDirectory(userDataPath, steamRoot);
            if (userData.State == DirectoryState.File)
            {
                return Unknown(result, "userdata 不是目录");
            }
            if (userData.State == DirectoryState.Missing)
            {
                result.Count = 0;
                return Verified(result, CheckResult.Absent,
                    "userdata 不存在，数字账号目录 0 个");
            }
            if (userData.State == DirectoryState.Unavailable)
            {
                return Unknown(result, "userdata 不可用：" + userData.Detail);
            }

            int count;
            string reason;
            if (!TryCountEntries(userDataPath, steamRoot, true, out count, out reason))
            {
                return Unknown(result, "userdata 不可用：" + reason);
            }

            result.Count = count;
            return Verified(result,
                count > 0 ? CheckResult.Present : CheckResult.Absent,
                "数字账号目录 " + count + " 个");
        }

        private static DirectoryCountResult NewResult(string id, string name)
        {
            var item = new CheckItem(id, name, Group, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;
            return new DirectoryCountResult { Item = item, Count = null };
        }

        private static DirectoryCountResult Verified(
            DirectoryCountResult result, CheckResult check, string basis)
        {
            result.Item.Result = check;
            result.Item.Evi = Evidence.Verified;
            result.Item.Basis = basis;
            return result;
        }

        private static DirectoryCountResult Unknown(DirectoryCountResult result, string reason)
        {
            result.Count = null;
            result.Item.Result = CheckResult.Unknown;
            result.Item.Evi = Evidence.Unknown;
            result.Item.Basis = "无法计数：" + reason;
            return result;
        }

        private static DirectoryFact InspectDirectory(string path, string steamRoot)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    return new DirectoryFact { State = DirectoryState.File };
                }
                return new DirectoryFact { State = DirectoryState.Directory };
            }
            catch (FileNotFoundException)
            {
                return MissingOrRootUnavailable(steamRoot);
            }
            catch (DirectoryNotFoundException)
            {
                return MissingOrRootUnavailable(steamRoot);
            }
            catch (UnauthorizedAccessException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "无权限读取目录（UnauthorizedAccessException）"
                };
            }
            catch (PathTooLongException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "探测路径过长（PathTooLongException）"
                };
            }
            catch (IOException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "读取目录失败（IOException）"
                };
            }
            catch (NotSupportedException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "路径格式不受支持（NotSupportedException）"
                };
            }
            catch (SecurityException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "无权限读取目录（SecurityException）"
                };
            }
            catch (ArgumentException)
            {
                return new DirectoryFact
                {
                    State = DirectoryState.Unavailable,
                    Detail = "探测路径无效（ArgumentException）"
                };
            }
        }

        private static DirectoryFact MissingOrRootUnavailable(string steamRoot)
        {
            string reason;
            if (TryCheckRoot(steamRoot, out reason))
            {
                return new DirectoryFact { State = DirectoryState.Missing };
            }
            return new DirectoryFact { State = DirectoryState.Unavailable, Detail = reason };
        }

        private static bool TryCountEntries(
            string path, string steamRoot, bool numericOnly, out int count, out string reason)
        {
            count = 0;
            reason = null;
            try
            {
                string[] entries = numericOnly
                    ? Directory.GetDirectories(path)
                    : Directory.GetFileSystemEntries(path);

                if (numericOnly)
                {
                    foreach (string entry in entries)
                    {
                        if (IsAsciiDigits(Path.GetFileName(entry))) count++;
                    }
                }
                else
                {
                    count = entries.Length;
                }
                return true;
            }
            catch (FileNotFoundException)
            {
                return MissingDuringEnumeration(steamRoot, out count, out reason);
            }
            catch (DirectoryNotFoundException)
            {
                return MissingDuringEnumeration(steamRoot, out count, out reason);
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限枚举目录（UnauthorizedAccessException）";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "探测路径过长（PathTooLongException）";
                return false;
            }
            catch (IOException)
            {
                reason = "枚举目录失败（IOException）";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "路径格式不受支持（NotSupportedException）";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限枚举目录（SecurityException）";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "探测路径无效（ArgumentException）";
                return false;
            }
        }

        private static bool MissingDuringEnumeration(
            string steamRoot, out int count, out string reason)
        {
            count = 0;
            reason = null;
            string rootReason;
            if (TryCheckRoot(steamRoot, out rootReason))
            {
                // 根目录仍有效，说明只是目标子目录在探测时明确不存在。
                return true;
            }
            reason = rootReason;
            return false;
        }

        private static bool IsAsciiDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        private static bool TryCheckRoot(string root, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(root))
            {
                reason = "Steam 根路径为空";
                return false;
            }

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
                reason = "Steam 根目录不存在或路径无效";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限访问 Steam 根目录（UnauthorizedAccessException）";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长（PathTooLongException）";
                return false;
            }
            catch (IOException)
            {
                reason = "读取 Steam 根目录失败（IOException）";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持（NotSupportedException）";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限访问 Steam 根目录（SecurityException）";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效（ArgumentException）";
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

        private enum DirectoryState
        {
            Missing,
            Directory,
            File,
            Unavailable
        }

        private sealed class DirectoryFact
        {
            public DirectoryState State;
            public string Detail;
        }
    }
}
