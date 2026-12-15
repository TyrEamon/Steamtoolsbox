using System;
using System.Globalization;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// S2 的只读结果。FreeBytes 为空表示无法确定；0 是有效的已知数值，不能当成失败。
    /// </summary>
    public sealed class StorageSpaceResult
    {
        public CheckItem Item;
        public long? FreeBytes;
    }

    /// <summary>
    /// S2 目标盘剩余空间：只把 steamRoot 解析到所在卷，再用 DriveInfo.AvailableFreeSpace 读取。
    /// 不枚举或读取 Steam 目录内容，不创建测试文件，不写盘。
    /// </summary>
    public static class StorageSpaceProbe
    {
        public const string S2ItemId = "S2";
        public const string S2ItemName = "目标盘剩余空间";

        private const string Group = "落盘安全";

        public static StorageSpaceResult ProbeS2(string steamRoot)
        {
            StorageSpaceResult result = NewResult();

            string volumeRoot;
            string volumeReason;
            if (!TryResolveVolumeRoot(steamRoot, out volumeRoot, out volumeReason))
            {
                return Unknown(result, volumeReason);
            }

            long freeBytes;
            string readReason;
            if (!TryReadAvailableFreeSpace(volumeRoot, out freeBytes, out readReason))
            {
                return Unknown(result, readReason);
            }

            result.FreeBytes = freeBytes;
            result.Item.Result = CheckResult.Present;
            result.Item.Evi = Evidence.Verified;
            result.Item.Basis = "可用空间 "
                + freeBytes.ToString(CultureInfo.InvariantCulture) + " 字节";
            return result;
        }

        private static StorageSpaceResult NewResult()
        {
            var item = new CheckItem(S2ItemId, S2ItemName, Group, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;
            return new StorageSpaceResult { Item = item, FreeBytes = null };
        }

        private static StorageSpaceResult Unknown(StorageSpaceResult result, string reason)
        {
            result.FreeBytes = null;
            result.Item.Result = CheckResult.Unknown;
            result.Item.Evi = Evidence.Unknown;
            result.Item.Basis = "无法读取目标盘可用空间：" + reason;
            return result;
        }

        private static bool TryResolveVolumeRoot(
            string steamRoot, out string volumeRoot, out string reason)
        {
            volumeRoot = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                reason = "Steam 根路径为空";
                return false;
            }

            try
            {
                if (!Path.IsPathRooted(steamRoot))
                {
                    reason = "Steam 根路径不是绝对路径";
                    return false;
                }

                string inputRoot = Path.GetPathRoot(steamRoot);
                string fullPath = Path.GetFullPath(steamRoot);
                string root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrEmpty(root)
                    || !string.Equals(inputRoot, root, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Steam 根路径不是完整绝对路径";
                    return false;
                }
                if (root.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    reason = "目标卷不是本地驱动器";
                    return false;
                }
                volumeRoot = root;
                return true;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长";
                return false;
            }
            catch (IOException)
            {
                reason = "Steam 根路径读取失败";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限解析 Steam 根路径";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限解析 Steam 根路径";
                return false;
            }
        }

        private static bool TryReadAvailableFreeSpace(
            string volumeRoot, out long freeBytes, out string reason)
        {
            freeBytes = 0;
            reason = null;

            try
            {
                var drive = new DriveInfo(volumeRoot);
                if (!drive.IsReady)
                {
                    reason = "目标卷未就绪";
                    return false;
                }

                long value = drive.AvailableFreeSpace;
                if (value < 0)
                {
                    reason = "目标卷可用空间数值无效";
                    return false;
                }

                // 0 是有效的已核实数值；这里只拒绝负数。
                freeBytes = value;
                return true;
            }
            catch (DriveNotFoundException)
            {
                reason = "目标卷不可用";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限读取目标卷";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限读取目标卷";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "目标卷路径过长";
                return false;
            }
            catch (IOException)
            {
                reason = "读取目标卷失败";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "目标卷路径无效";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "目标卷路径格式不受支持";
                return false;
            }
            catch (InvalidOperationException)
            {
                reason = "目标卷不可用";
                return false;
            }
        }
    }
}
