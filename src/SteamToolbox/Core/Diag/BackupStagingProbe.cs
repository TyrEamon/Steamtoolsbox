using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// S3 的只读结果。EntryCount/TotalBytes 为空表示无法确定；
    /// 0 是有效的已核实数值，不能用来冒充枚举失败。
    /// </summary>
    public sealed class BackupStagingResult
    {
        public CheckItem Item;
        public int? EntryCount;
        public long? TotalBytes;
    }

    /// <summary>
    /// S3 备份暂存区条目数与占用：只在调用方给出的备份根下做有界、只读的目录枚举，
    /// 不读取文件内容、不跟随重解析点、不创建或删除任何目录/文件。
    /// </summary>
    public static class BackupStagingProbe
    {
        public const string S3ItemId = "S3";
        public const string S3ItemName = "备份暂存区条目数与占用";

        private const string Group = "落盘安全";

        // 备份根下允许枚举的最大条目数与目录嵌套深度；超过即 Unknown，不返回部分结果。
        internal const int MaxEntries = 100000;
        internal const int MaxDepth = 64;

        public static BackupStagingResult ProbeS3(string steamRoot, string backupRoot)
        {
            return ProbeS3(steamRoot, backupRoot, MaxEntries, MaxDepth);
        }

        internal static BackupStagingResult ProbeS3(
            string steamRoot, string backupRoot, int maxEntries, int maxDepth)
        {
            BackupStagingResult result = NewResult();

            if (string.IsNullOrWhiteSpace(backupRoot))
            {
                return Unknown(result, "未提供备份根");
            }
            if (maxEntries < 0 || maxDepth < 0)
            {
                return Unknown(result, "扫描上限无效");
            }

            string backupPath;
            string backupReason;
            if (!TryNormalizeDirectory(backupRoot, out backupPath, out backupReason))
            {
                return Unknown(result, backupReason);
            }

            string steamPath;
            string steamReason;
            if (!TryNormalizeDirectory(steamRoot, out steamPath, out steamReason))
            {
                return Unknown(result, steamReason);
            }

            if (IsSameOrInside(backupPath, steamPath) || IsSameOrInside(steamPath, backupPath))
            {
                return Unknown(result, "备份根可能指向 Steam 根，拒绝扫描");
            }
            if (HasReparseInExistingChain(backupPath))
            {
                return Unknown(result, "备份根路径包含重解析点，拒绝进入");
            }

            DirectoryState rootState;
            string rootReason;
            if (!TryInspectRoot(backupPath, out rootState, out rootReason))
            {
                return Unknown(result, rootReason);
            }
            if (rootState == DirectoryState.Missing)
            {
                result.EntryCount = 0;
                result.TotalBytes = 0;
                result.Item.Result = CheckResult.Absent;
                result.Item.Evi = Evidence.Verified;
                result.Item.Basis = "备份目录不存在，条目 0 条，合计 0 字节";
                return result;
            }
            if (rootState == DirectoryState.File)
            {
                return Unknown(result, "备份根不是目录");
            }
            if (rootState == DirectoryState.ReparsePoint)
            {
                return Unknown(result, "备份根是重解析点，拒绝进入");
            }

            int entryCount = 0;
            long totalBytes = 0;
            var pending = new Stack<DirectoryFrame>();
            pending.Push(new DirectoryFrame(backupPath, 0));

            while (pending.Count > 0)
            {
                DirectoryFrame frame = pending.Pop();
                IEnumerator<string> entries = null;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(frame.Path).GetEnumerator();
                    while (entries.MoveNext())
                    {
                        string entry = entries.Current;
                        FileAttributes attributes = File.GetAttributes(entry);

                        entryCount++;
                        if (entryCount > maxEntries)
                        {
                            return Unknown(result, "备份暂存区条目数超过上限");
                        }

                        // 链接目标可能占用任意空间；不进入目标，也不报告不完整的精确总量。
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            return Unknown(result, "备份暂存区包含重解析点，无法准确统计占用");
                        }

                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (frame.Depth >= maxDepth)
                            {
                                return Unknown(result, "备份暂存区嵌套深度超过上限");
                            }
                            pending.Push(new DirectoryFrame(entry, frame.Depth + 1));
                            continue;
                        }

                        long length = new FileInfo(entry).Length;
                        if (length < 0 || !TryAddSize(totalBytes, length, out totalBytes))
                        {
                            return Unknown(result, "备份暂存区占用大小累加溢出");
                        }
                    }
                }
                catch (FileNotFoundException)
                {
                    return Unknown(result, "备份暂存区在枚举时发生变化");
                }
                catch (DirectoryNotFoundException)
                {
                    return Unknown(result, "备份暂存区在枚举时发生变化");
                }
                catch (UnauthorizedAccessException)
                {
                    return Unknown(result, "无权限枚举备份暂存区");
                }
                catch (SecurityException)
                {
                    return Unknown(result, "无权限枚举备份暂存区");
                }
                catch (PathTooLongException)
                {
                    return Unknown(result, "备份暂存区路径过长");
                }
                catch (IOException)
                {
                    return Unknown(result, "枚举备份暂存区失败");
                }
                catch (NotSupportedException)
                {
                    return Unknown(result, "备份暂存区路径格式不受支持");
                }
                catch (ArgumentException)
                {
                    return Unknown(result, "备份暂存区路径无效");
                }
                finally
                {
                    if (entries != null) entries.Dispose();
                }
            }

            result.EntryCount = entryCount;
            result.TotalBytes = totalBytes;
            result.Item.Result = CheckResult.Present;
            result.Item.Evi = Evidence.Verified;
            result.Item.Basis = "备份暂存区条目 "
                + entryCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " 条，合计 "
                + totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " 字节";
            return result;
        }

        private static BackupStagingResult NewResult()
        {
            var item = new CheckItem(S3ItemId, S3ItemName, Group, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;
            return new BackupStagingResult { Item = item, EntryCount = null, TotalBytes = null };
        }

        private static BackupStagingResult Unknown(BackupStagingResult result, string reason)
        {
            result.EntryCount = null;
            result.TotalBytes = null;
            result.Item.Result = CheckResult.Unknown;
            result.Item.Evi = Evidence.Unknown;
            result.Item.Basis = "无法统计备份暂存区：" + reason;
            return result;
        }

        private static bool TryInspectRoot(
            string path, out DirectoryState state, out string reason)
        {
            state = DirectoryState.Unavailable;
            reason = null;

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    state = DirectoryState.ReparsePoint;
                    return true;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    state = DirectoryState.File;
                    return true;
                }
                state = DirectoryState.Directory;
                return true;
            }
            catch (FileNotFoundException)
            {
                state = DirectoryState.Missing;
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                state = DirectoryState.Missing;
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限读取备份根";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限读取备份根";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "备份根路径过长";
                return false;
            }
            catch (IOException)
            {
                reason = "读取备份根失败";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "备份根路径格式不受支持";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "备份根路径无效";
                return false;
            }
        }

        private static bool TryNormalizeDirectory(
            string path, out string normalized, out string reason)
        {
            normalized = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                reason = "路径为空";
                return false;
            }

            try
            {
                if (!IsAbsolute(path))
                {
                    reason = "路径不是完整绝对路径";
                    return false;
                }

                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root))
                {
                    reason = "路径没有有效根";
                    return false;
                }
                if (full.Length > root.Length)
                {
                    full = full.TrimEnd('\\', '/');
                }
                normalized = full;
                return true;
            }
            catch (ArgumentException)
            {
                reason = "路径无效";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "路径格式不受支持";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "路径过长";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限解析路径";
                return false;
            }
            catch (IOException)
            {
                reason = "路径解析失败";
                return false;
            }
        }

        private static bool IsAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
            if (path.Length > 1 && path[1] == ':')
                return path.Length > 2 && (path[2] == '\\' || path[2] == '/');
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static bool HasReparseInExistingChain(string path)
        {
            string current = path;
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                    // 不能确认时按未知处理，由后续根目录检查给出失败原因。
                    return false;
                }
                catch (IOException)
                {
                    return false;
                }
                catch (SecurityException)
                {
                    return false;
                }
                catch (NotSupportedException)
                {
                    return false;
                }
                catch (ArgumentException)
                {
                    return false;
                }

                DirectoryInfo parent = Directory.GetParent(current);
                if (parent == null
                    || string.Equals(parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent.FullName;
            }
            return false;
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool TryAddSize(long current, long length, out long total)
        {
            total = current;
            if (length < 0 || current < 0) return false;
            if (current > long.MaxValue - length) return false;
            total = current + length;
            return true;
        }

        private enum DirectoryState
        {
            Missing,
            Directory,
            File,
            ReparsePoint,
            Unavailable
        }

        private sealed class DirectoryFrame
        {
            public readonly string Path;
            public readonly int Depth;

            public DirectoryFrame(string path, int depth)
            {
                Path = path;
                Depth = depth;
            }
        }
    }
}
