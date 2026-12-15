using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Backup
{
    /// <summary>
    /// config 目录级快照：只读复制 steamRoot/config 到 backupRoot 下的独立目录。
    /// 该类型与单文件 BackupStore/BackupRef 完全分离；没有从报告或任意文件路径
    /// 构造快照来源的入口。Take 只有在 manifest 自身 checksum、全部相对路径、
    /// 每文件字节数/SHA-256 都重新校验通过后才签发 ConfigDirectorySnapshotRef。
    /// </summary>
    public static class ConfigDirectorySnapshotStore
    {
        public const string SnapshotObjectName = "config-directory";
        public const string FilesDirectoryName = "files";
        public const string ManifestFileName = "manifest.json";
        public const string ManifestChecksumFileName = "manifest.sha256";
        public const string Schema = "steamtoolbox-config-directory-snapshot/1";

        public const int MaxFileBytes = 64 * 1024 * 1024;
        public const long MaxTotalBytes = 512L * 1024 * 1024;
        public const int MaxFiles = 4096;
        public const int MaxDepth = 32;
        public const int MaxRelativePathLength = 1024;
        public const int MaxManifestBytes = 4 * 1024 * 1024;

        private const int BufferSize = 81920;
        private const string ManifestSchemaKey = "schema";
        private const string ManifestSnapshotKey = "snapshotId";
        private const string ManifestCreatedKey = "createdUtc";
        private const string ManifestFileCountKey = "fileCount";
        private const string ManifestTotalBytesKey = "totalBytes";
        private const string ManifestFilesKey = "files";
        private const string FilePathKey = "relativePath";
        private const string FileBytesKey = "bytes";
        private const string FileShaKey = "sha256";

        private static readonly char[] InvalidNameChars =
            Path.GetInvalidFileNameChars();

        /// <summary>
        /// 只读读取 steamRoot/config，写入 backupRoot/config-directory/&lt;id&gt;。
        /// 返回前会重新校验 manifest 与全部文件；任何失败都不返回引用。
        /// </summary>
        public static ConfigDirectorySnapshotRef Take(
            string steamRoot,
            string backupRoot)
        {
            string steamPath = NormalizeDirectory(steamRoot, "Steam 根");
            string backupPath = NormalizeDirectory(backupRoot, "备份根");

            if (IsSameOrInside(backupPath, steamPath)
                || IsSameOrInside(steamPath, backupPath))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.PathOverlap,
                    "备份根与 Steam 根重叠");
            }

            EnsureNoReparseInExistingChain(
                steamPath,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "Steam 根路径包含重解析点");
            EnsureNoReparseInExistingChain(
                backupPath,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "备份根路径包含重解析点");

            SourceTree source;
            try
            {
                source = ReadSourceTree(steamPath);
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                    "config 目录不可读");
            }

            SnapshotLocation location;
            try
            {
                location = CreateSnapshotDirectory(backupPath);
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                    "无法创建目录级快照");
            }

            try
            {
                string filesRoot = Path.Combine(
                    location.Directory, FilesDirectoryName);
                Directory.CreateDirectory(filesRoot);
                EnsureDirectory(
                    filesRoot,
                    ConfigDirectorySnapshotFailureKind.FileMissing,
                    "快照 files 目录不存在",
                    ConfigDirectorySnapshotFailureKind.FileDamaged,
                    "快照 files 路径不是目录");

                // 连空子目录也复制，快照仍以文件 manifest 作为校验依据；
                // 空目录不含字节，不会改变 fileCount/totalBytes。
                foreach (SourceDirectory directory in source.Directories)
                {
                    string target = ResolveRelative(
                        filesRoot, directory.Segments);
                    if (File.Exists(target))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "快照目录与文件同名");
                    }
                    try
                    {
                        Directory.CreateDirectory(target);
                    }
                    catch (Exception)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "快照目录无法创建");
                    }
                    EnsureNoReparseInExistingChain(
                        target,
                        ConfigDirectorySnapshotFailureKind.ReparsePoint,
                        "快照目录包含重解析点");
                }

                var entries = new List<ManifestEntry>();
                long totalBytes = 0;
                foreach (SourceFile file in source.Files)
                {
                    byte[] bytes = ReadSourceFile(file);
                    if (bytes.LongLength > MaxFileBytes)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.SourceTooLarge,
                            "源文件超过目录快照上限");
                    }
                    if (totalBytes > MaxTotalBytes - bytes.LongLength)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.TotalTooLarge,
                            "config 快照总字节数超过上限");
                    }
                    totalBytes += bytes.LongLength;

                    string destination = ResolveRelative(
                        filesRoot, file.Segments);
                    EnsureParentDirectory(destination, filesRoot);
                    if (File.Exists(destination)
                        || Directory.Exists(destination))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "快照目录存在同名文件或目录");
                    }

                    WriteNewFile(destination, bytes);
                    byte[] written = ReadRegularFile(
                        destination,
                        MaxFileBytes,
                        ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                        "快照文件写入后不可读",
                        FileShare.Read);
                    if (!BytesEqual(written, bytes))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                            "快照文件写入后与原字节不一致");
                    }

                    entries.Add(new ManifestEntry
                    {
                        RelativePath = file.RelativePath,
                        Segments = file.Segments,
                        Bytes = bytes.LongLength,
                        Sha256 = Sha256(bytes)
                    });
                }

                byte[] manifestBytes = BuildManifest(
                    location.Id,
                    entries,
                    totalBytes,
                    DateTime.UtcNow);
                string manifestSha = Sha256(manifestBytes);

                // checksum 先落盘，manifest 最后落盘；manifest 写入失败时
                // 校验方不会把半成品当成有效快照。
                string checksumPath = Path.Combine(
                    location.Directory, ManifestChecksumFileName);
                WriteNewFile(
                    checksumPath,
                    new UTF8Encoding(false).GetBytes(manifestSha));

                string manifestPath = Path.Combine(
                    location.Directory, ManifestFileName);
                WriteNewFile(manifestPath, manifestBytes);

                return VerifyDirectory(
                    backupPath, location.Id, location.Directory);
            }
            catch (ConfigDirectorySnapshotException)
            {
                // 保留失败现场；不删除源目录，也不签发引用。
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                    "目录级快照写入失败");
            }
        }

        /// <summary>
        /// 重新校验一个已签发引用：manifest checksum、manifest 字段、
        /// files 目录集合、每个文件的字节数/SHA-256 任一不符都拒绝。
        /// </summary>
        public static ConfigDirectorySnapshotRef Verify(
            ConfigDirectorySnapshotRef reference)
        {
            if (reference == null)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    "目录快照引用为空");
            }

            if (!IsSafeSnapshotId(reference.SnapshotId)
                || string.IsNullOrWhiteSpace(reference.BackupRoot)
                || string.IsNullOrWhiteSpace(reference.SnapshotDirectory))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    "目录快照引用无效");
            }

            string expectedDirectory = Path.Combine(
                Path.Combine(reference.BackupRoot, SnapshotObjectName),
                reference.SnapshotId);
            if (!string.Equals(
                    reference.SnapshotDirectory,
                    expectedDirectory,
                    StringComparison.OrdinalIgnoreCase)
                || !IsSameOrInside(reference.SnapshotDirectory, reference.BackupRoot)
                || !string.Equals(
                    Path.GetFileName(reference.SnapshotDirectory),
                    reference.SnapshotId,
                    StringComparison.Ordinal))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    "目录快照引用路径无效");
            }

            return VerifyDirectory(
                reference.BackupRoot,
                reference.SnapshotId,
                reference.SnapshotDirectory);
        }

        /// <summary>
        /// 只按 backupRoot 和安全的 snapshotId 定位目录级快照；不接受报告路径、
        /// 任意文件路径或单文件 BackupRef。
        /// </summary>
        public static ConfigDirectorySnapshotRef VerifyAt(
            string backupRoot,
            string snapshotId)
        {
            if (!IsSafeSnapshotId(snapshotId))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    "目录快照 ID 无效");
            }

            string backupPath = NormalizeDirectory(backupRoot, "备份根");
            string snapshotDirectory = Path.Combine(
                Path.Combine(backupPath, SnapshotObjectName),
                snapshotId);
            if (!IsSameOrInside(snapshotDirectory, backupPath))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidPath,
                    "目录快照路径无效");
            }

            return VerifyDirectory(
                backupPath, snapshotId, snapshotDirectory);
        }

        private static ConfigDirectorySnapshotRef VerifyDirectory(
            string backupRoot,
            string snapshotId,
            string snapshotDirectory)
        {
            ManifestInfo manifest = ReadManifest(
                backupRoot, snapshotId, snapshotDirectory);

            string filesRoot = Path.Combine(
                snapshotDirectory, FilesDirectoryName);
            EnsureDirectory(
                filesRoot,
                ConfigDirectorySnapshotFailureKind.FileMissing,
                "快照 files 目录不存在",
                ConfigDirectorySnapshotFailureKind.FileDamaged,
                "快照 files 路径不是目录");

            IList<string> actualFiles = EnumerateSnapshotFiles(filesRoot);
            var expectedFiles = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (ManifestEntry entry in manifest.Files)
            {
                expectedFiles.Add(entry.RelativePath);
            }

            if (actualFiles.Count != manifest.Files.Count)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.FileDamaged,
                    "快照文件数量与 manifest 不符");
            }
            foreach (string actual in actualFiles)
            {
                if (!expectedFiles.Contains(actual))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.FileUnexpected,
                        "快照存在 manifest 未声明的文件");
                }
            }

            foreach (ManifestEntry entry in manifest.Files)
            {
                string path = ResolveRelative(filesRoot, entry.Segments);
                EnsureNoReparseInExistingChain(
                    path,
                    ConfigDirectorySnapshotFailureKind.ReparsePoint,
                    "快照文件路径包含重解析点");
                byte[] bytes = ReadRegularFile(
                    path,
                    MaxFileBytes,
                    ConfigDirectorySnapshotFailureKind.FileMissing,
                    "快照文件不存在或不可读",
                    FileShare.Read);
                if (bytes.LongLength != entry.Bytes
                    || !string.Equals(
                        Sha256(bytes), entry.Sha256, StringComparison.Ordinal))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.FileDamaged,
                        "快照文件已损坏");
                }
            }

            return ConfigDirectorySnapshotRef.CreateVerified(
                backupRoot,
                snapshotId,
                snapshotDirectory,
                manifest.FileCount,
                manifest.TotalBytes,
                manifest.ManifestSha256);
        }

        private static ManifestInfo ReadManifest(
            string backupRoot,
            string snapshotId,
            string snapshotDirectory)
        {
            if (!IsSameOrInside(snapshotDirectory, backupRoot))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidPath,
                    "快照目录不在备份根内");
            }

            EnsureNoReparseInExistingChain(
                snapshotDirectory,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "快照目录包含重解析点");
            EnsureDirectory(
                snapshotDirectory,
                ConfigDirectorySnapshotFailureKind.ManifestMissing,
                "快照目录不存在",
                ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                "快照路径不是目录");

            string checksumPath = Path.Combine(
                snapshotDirectory, ManifestChecksumFileName);
            string manifestPath = Path.Combine(
                snapshotDirectory, ManifestFileName);

            byte[] checksumBytes = ReadRegularFile(
                checksumPath,
                256,
                ConfigDirectorySnapshotFailureKind.ManifestMissing,
                "manifest checksum 不存在或不可读",
                FileShare.Read);
            string expectedManifestSha = ParseChecksum(checksumBytes);

            byte[] manifestBytes = ReadRegularFile(
                manifestPath,
                MaxManifestBytes,
                ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                "manifest 不存在或不可读",
                FileShare.Read);
            string actualManifestSha = Sha256(manifestBytes);
            if (!string.Equals(
                expectedManifestSha, actualManifestSha, StringComparison.Ordinal))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestChecksumMismatch,
                    "manifest 自身 checksum 校验失败");
            }

            ManifestInfo manifest = ParseManifest(manifestBytes);
            if (!string.Equals(
                manifest.SnapshotId, snapshotId, StringComparison.Ordinal))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 快照 ID 不符");
            }
            manifest.ManifestSha256 = actualManifestSha;
            return manifest;
        }

        private static ManifestInfo ParseManifest(byte[] manifestBytes)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(manifestBytes);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 编码无效");
            }

            object parsed;
            try
            {
                parsed = NewSerializer().DeserializeObject(text);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest JSON 无效");
            }

            var map = parsed as Dictionary<string, object>;
            if (map == null)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 不是对象");
            }

            string schema = RequireString(map, ManifestSchemaKey);
            string snapshotId = RequireString(map, ManifestSnapshotKey);
            RequireString(map, ManifestCreatedKey);
            long fileCount;
            long totalBytes;
            if (!TryGetInt64(map, ManifestFileCountKey, out fileCount)
                || !TryGetInt64(map, ManifestTotalBytesKey, out totalBytes)
                || fileCount < 0
                || fileCount > MaxFiles
                || totalBytes < 0
                || totalBytes > MaxTotalBytes)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 计数无效");
            }
            if (!string.Equals(schema, Schema, StringComparison.Ordinal))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest schema 不支持");
            }

            object filesRaw;
            if (!map.TryGetValue(ManifestFilesKey, out filesRaw)
                || !(filesRaw is object[]))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 文件列表无效");
            }
            object[] files = (object[])filesRaw;
            if (files.Length > MaxFiles || files.Length != fileCount)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 文件数量不符");
            }

            var entries = new List<ManifestEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fileAncestors = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            long sumBytes = 0;

            foreach (object item in files)
            {
                var entryMap = item as Dictionary<string, object>;
                if (entryMap == null)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                        "manifest 文件条目不是对象");
                }

                string relativePath = RequireString(entryMap, FilePathKey);
                string canonical;
                string[] segments;
                if (!TryNormalizeRelativePath(
                    relativePath, out canonical, out segments))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                        "manifest 文件路径逃逸或无效");
                }
                if (!seen.Add(canonical))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.NameConflict,
                        "manifest 文件路径重复");
                }
                EnsureNoFileAncestor(canonical, filePaths);
                if (fileAncestors.Contains(canonical))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.NameConflict,
                        "manifest 文件路径与已有文件冲突");
                }

                long bytes;
                string sha256 = RequireString(entryMap, FileShaKey);
                if (!TryGetInt64(entryMap, FileBytesKey, out bytes)
                    || bytes < 0
                    || bytes > MaxFileBytes
                    || !IsHex(sha256, 64))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                        "manifest 文件字段无效");
                }
                if (sumBytes > MaxTotalBytes - bytes)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.TotalTooLarge,
                        "manifest 总字节数超过上限");
                }
                sumBytes += bytes;

                filePaths.Add(canonical);
                AddFileAncestors(canonical, fileAncestors);
                entries.Add(new ManifestEntry
                {
                    RelativePath = canonical,
                    Segments = segments,
                    Bytes = bytes,
                    Sha256 = sha256.ToLowerInvariant()
                });
            }

            if (sumBytes != totalBytes)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 字节总数不符");
            }

            return new ManifestInfo
            {
                SnapshotId = snapshotId,
                FileCount = (int)fileCount,
                TotalBytes = totalBytes,
                Files = entries
            };
        }

        private static byte[] BuildManifest(
            string snapshotId,
            IList<ManifestEntry> entries,
            long totalBytes,
            DateTime utc)
        {
            var ordered = new List<ManifestEntry>(entries);
            ordered.Sort(delegate(ManifestEntry left, ManifestEntry right)
            {
                return StringComparer.Ordinal.Compare(
                    left.RelativePath, right.RelativePath);
            });

            var files = new List<object>();
            foreach (ManifestEntry entry in ordered)
            {
                var map = new Dictionary<string, object>(
                    StringComparer.Ordinal);
                map[FilePathKey] = entry.RelativePath;
                map[FileBytesKey] = entry.Bytes;
                map[FileShaKey] = entry.Sha256;
                files.Add(map);
            }

            var manifest = new Dictionary<string, object>(
                StringComparer.Ordinal);
            manifest[ManifestSchemaKey] = Schema;
            manifest[ManifestSnapshotKey] = snapshotId;
            manifest[ManifestCreatedKey] = utc.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            manifest[ManifestFileCountKey] = ordered.Count;
            manifest[ManifestTotalBytesKey] = totalBytes;
            manifest[ManifestFilesKey] = files;

            try
            {
                string json = NewSerializer().Serialize(manifest);
                return new UTF8Encoding(false).GetBytes(json);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                    "manifest 生成失败");
            }
        }

        private static SourceTree ReadSourceTree(string steamRoot)
        {
            string configRoot = Path.Combine(steamRoot, "config");
            EnsureDirectory(
                steamRoot,
                ConfigDirectorySnapshotFailureKind.SourceMissing,
                "Steam 根目录不存在",
                ConfigDirectorySnapshotFailureKind.SourceInvalid,
                "Steam 根不是目录");
            EnsureDirectory(
                configRoot,
                ConfigDirectorySnapshotFailureKind.SourceMissing,
                "config 目录不存在",
                ConfigDirectorySnapshotFailureKind.SourceInvalid,
                "config 不是目录");
            EnsureNoReparseInExistingChain(
                configRoot,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "config 目录包含重解析点");

            var tree = new SourceTree();
            var pending = new Stack<DirectoryNode>();
            pending.Push(new DirectoryNode(configRoot, string.Empty, 0));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fileAncestors = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;

            while (pending.Count > 0)
            {
                DirectoryNode directory = pending.Pop();
                string[] entries;
                try
                {
                    entries = Directory.GetFileSystemEntries(directory.FullPath);
                }
                catch (Exception)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                        "config 子目录不可读");
                }
                Array.Sort(entries, StringComparer.Ordinal);

                foreach (string entry in entries)
                {
                    if (!IsSameOrInside(entry, configRoot))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                            "源文件路径逃逸 config 目录");
                    }

                    string name = Path.GetFileName(entry);
                    string relative = directory.RelativePath.Length == 0
                        ? name
                        : directory.RelativePath + "/" + name;
                    string canonical;
                    string[] segments;
                    if (!TryNormalizeRelativePath(
                        relative, out canonical, out segments))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                            "源文件相对路径无效");
                    }
                    if (!seen.Add(canonical))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "源目录存在同名文件或目录");
                    }

                    FileAttributes attributes;
                    if (!TryGetAttributes(
                        entry,
                        ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                        "源文件不可读",
                        out attributes))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                            "源文件不可读");
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.ReparsePoint,
                            "源路径包含重解析点");
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (directory.Depth + 1 > MaxDepth)
                        {
                            throw Fail(
                                ConfigDirectorySnapshotFailureKind.SourceInvalid,
                                "config 目录层级超过上限");
                        }
                        if (filePaths.Contains(canonical)
                            || fileAncestors.Contains(canonical))
                        {
                            throw Fail(
                                ConfigDirectorySnapshotFailureKind.NameConflict,
                                "源目录与已有文件同名");
                        }
                        tree.Directories.Add(new SourceDirectory
                        {
                            Segments = segments
                        });
                        pending.Push(new DirectoryNode(
                            entry, canonical, directory.Depth + 1));
                        continue;
                    }

                    if (tree.Files.Count >= MaxFiles)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.TooManyFiles,
                            "config 文件数量超过上限");
                    }
                    EnsureNoFileAncestor(canonical, filePaths);
                    if (fileAncestors.Contains(canonical))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "源文件与已有目录同名");
                    }

                    FileInfo info;
                    try
                    {
                        info = new FileInfo(entry);
                        if (info.Length > MaxFileBytes)
                        {
                            throw Fail(
                                ConfigDirectorySnapshotFailureKind.SourceTooLarge,
                                "源文件超过目录快照上限");
                        }
                    }
                    catch (ConfigDirectorySnapshotException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                            "源文件不可读");
                    }

                    if (totalBytes > MaxTotalBytes - info.Length)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.TotalTooLarge,
                            "config 快照总字节数超过上限");
                    }
                    totalBytes += info.Length;

                    filePaths.Add(canonical);
                    AddFileAncestors(canonical, fileAncestors);
                    tree.Files.Add(new SourceFile
                    {
                        FullPath = entry,
                        RelativePath = canonical,
                        Segments = segments,
                        Bytes = info.Length,
                        LastWriteTimeUtc = info.LastWriteTimeUtc
                    });
                }
            }

            return tree;
        }

        private static JavaScriptSerializer NewSerializer()
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = MaxManifestBytes;
            return serializer;
        }

        private static byte[] ReadSourceFile(SourceFile file)
        {
            FileInfo before;
            try
            {
                before = new FileInfo(file.FullPath);
                if (before.Length != file.Bytes
                    || before.LastWriteTimeUtc != file.LastWriteTimeUtc)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.SourceChanged,
                        "源文件在快照期间发生变化");
                }
                if (before.Length > MaxFileBytes)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.SourceTooLarge,
                        "源文件超过目录快照上限");
                }
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                    "源文件不可读");
            }

            byte[] bytes = ReadRegularFile(
                file.FullPath,
                MaxFileBytes,
                ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                "源文件不可读",
                FileShare.Read);

            try
            {
                var after = new FileInfo(file.FullPath);
                if (after.Length != before.Length
                    || after.LastWriteTimeUtc != before.LastWriteTimeUtc
                    || bytes.LongLength != before.Length)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.SourceChanged,
                        "源文件在读取期间发生变化");
                }
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                    "源文件不可读");
            }

            return bytes;
        }

        private static SnapshotLocation CreateSnapshotDirectory(
            string backupRoot)
        {
            EnsureNoReparseInExistingChain(
                backupRoot,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "备份根路径包含重解析点");

            FileAttributes rootAttributes;
            if (TryGetAttributes(
                backupRoot,
                ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                "备份根不可用",
                out rootAttributes))
            {
                if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.ReparsePoint,
                        "备份根是重解析点");
                }
                if ((rootAttributes & FileAttributes.Directory) == 0)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.InvalidPath,
                        "备份根不是目录");
                }
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(backupRoot);
                }
                catch (Exception)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                        "无法创建备份根");
                }
            }

            string objectPath = Path.Combine(
                backupRoot, SnapshotObjectName);
            EnsureNoReparseInExistingChain(
                objectPath,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "目录快照对象路径包含重解析点");
            FileAttributes objectAttributes;
            if (TryGetAttributes(
                objectPath,
                ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                "目录快照对象路径不可用",
                out objectAttributes))
            {
                if ((objectAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.ReparsePoint,
                        "目录快照对象路径是重解析点");
                }
                if ((objectAttributes & FileAttributes.Directory) == 0)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.InvalidPath,
                        "目录快照对象路径不是目录");
                }
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(objectPath);
                }
                catch (Exception)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                        "无法创建目录快照对象目录");
                }
            }

            for (int attempt = 0; attempt < 8; attempt++)
            {
                DateTime utc = DateTime.UtcNow;
                string id = utc.ToString(
                        "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                string directory = Path.Combine(objectPath, id);

                if (File.Exists(directory) || Directory.Exists(directory))
                    continue;

                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                        "无法创建目录快照");
                }
                EnsureNoReparseInExistingChain(
                    directory,
                    ConfigDirectorySnapshotFailureKind.ReparsePoint,
                    "目录快照包含重解析点");
                return new SnapshotLocation(id, directory);
            }

            throw Fail(
                ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                "无法生成唯一目录快照");
        }

        private static IList<string> EnumerateSnapshotFiles(string filesRoot)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<DirectoryNode>();
            pending.Push(new DirectoryNode(filesRoot, string.Empty, 0));

            while (pending.Count > 0)
            {
                DirectoryNode directory = pending.Pop();
                string[] entries;
                try
                {
                    entries = Directory.GetFileSystemEntries(directory.FullPath);
                }
                catch (Exception)
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.FileDamaged,
                        "快照 files 子目录不可读");
                }
                Array.Sort(entries, StringComparer.Ordinal);

                foreach (string entry in entries)
                {
                    FileAttributes attributes;
                    if (!TryGetAttributes(
                        entry,
                        ConfigDirectorySnapshotFailureKind.FileDamaged,
                        "快照文件不可读",
                        out attributes))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.FileDamaged,
                            "快照文件不可读");
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.ReparsePoint,
                            "快照文件路径包含重解析点");
                    }

                    string name = Path.GetFileName(entry);
                    string relative = directory.RelativePath.Length == 0
                        ? name
                        : directory.RelativePath + "/" + name;
                    string canonical;
                    string[] segments;
                    if (!TryNormalizeRelativePath(
                        relative, out canonical, out segments))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                            "快照文件相对路径无效");
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (directory.Depth + 1 > MaxDepth)
                        {
                            throw Fail(
                                ConfigDirectorySnapshotFailureKind.FileDamaged,
                                "快照目录层级超过上限");
                        }
                        pending.Push(new DirectoryNode(
                            entry, canonical, directory.Depth + 1));
                        continue;
                    }

                    if (result.Count >= MaxFiles)
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.TooManyFiles,
                            "快照文件数量超过上限");
                    }
                    if (!seen.Add(canonical))
                    {
                        throw Fail(
                            ConfigDirectorySnapshotFailureKind.NameConflict,
                            "快照文件路径重复");
                    }
                    result.Add(canonical);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        private static string ResolveRelative(string root, string[] segments)
        {
            string current = root;
            foreach (string segment in segments)
                current = Path.Combine(current, segment);
            if (!IsSameOrInside(current, root))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                    "快照文件路径逃逸 files 目录");
            }
            return current;
        }

        private static void EnsureParentDirectory(
            string path, string root)
        {
            string parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent)
                || !IsSameOrInside(parent, root))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidRelativePath,
                    "快照文件父路径无效");
            }
            if (File.Exists(parent))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.NameConflict,
                    "快照文件父路径与文件冲突");
            }
            try
            {
                Directory.CreateDirectory(parent);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.NameConflict,
                    "快照文件父目录无法创建");
            }
            EnsureNoReparseInExistingChain(
                parent,
                ConfigDirectorySnapshotFailureKind.ReparsePoint,
                "快照文件父目录包含重解析点");
        }

        private static void EnsureNoFileAncestor(
            string canonical, ISet<string> filePaths)
        {
            int slash = canonical.IndexOf('/');
            while (slash >= 0)
            {
                string prefix = canonical.Substring(0, slash);
                if (filePaths.Contains(prefix))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.NameConflict,
                        "文件路径与已有文件冲突");
                }
                slash = canonical.IndexOf('/', slash + 1);
            }
        }

        private static void AddFileAncestors(
            string canonical, ISet<string> ancestors)
        {
            int slash = canonical.IndexOf('/');
            while (slash >= 0)
            {
                ancestors.Add(canonical.Substring(0, slash));
                slash = canonical.IndexOf('/', slash + 1);
            }
        }

        private static bool TryNormalizeRelativePath(
            string raw,
            out string canonical,
            out string[] segments)
        {
            canonical = null;
            segments = null;
            if (string.IsNullOrWhiteSpace(raw)
                || raw.Length > MaxRelativePathLength
                || Path.IsPathRooted(raw)
                || raw.IndexOf(':') >= 0)
            {
                return false;
            }

            string normalized = raw.Replace('/', '\\');
            string[] parts = normalized.Split(
                new[] { '\\' }, StringSplitOptions.None);
            if (parts.Length == 0 || parts.Length > MaxDepth)
                return false;

            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (string.IsNullOrEmpty(part)
                    || part == "."
                    || part == ".."
                    || part.Length > 255
                    || part != part.Trim()
                    || part.EndsWith(".", StringComparison.Ordinal)
                    || part.IndexOfAny(InvalidNameChars) >= 0
                    || IsReservedName(part))
                {
                    return false;
                }
            }

            canonical = string.Join("/", parts);
            if (canonical.Length > MaxRelativePathLength)
                return false;
            segments = parts;
            return true;
        }

        private static bool IsReservedName(string name)
        {
            string stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            stem = stem.ToUpperInvariant();
            if (stem == "CON"
                || stem == "PRN"
                || stem == "AUX"
                || stem == "NUL")
            {
                return true;
            }
            if (stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal)
                    || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] >= '1'
                && stem[3] <= '9')
            {
                return true;
            }
            return false;
        }

        private static byte[] ReadRegularFile(
            string path,
            long maxBytes,
            ConfigDirectorySnapshotFailureKind failure,
            string message,
            FileShare share)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0
                    || (attributes & FileAttributes.Directory) != 0)
                {
                    throw Fail(failure, message);
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, share))
                using (var memory = new MemoryStream())
                {
                    if (stream.Length > maxBytes)
                        throw Fail(failure, message);

                    var buffer = new byte[BufferSize];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (memory.Length > maxBytes - read)
                            throw Fail(failure, message);
                        memory.Write(buffer, 0, read);
                    }
                    return memory.ToArray();
                }
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(failure, message);
            }
        }

        private static void WriteNewFile(string path, byte[] bytes)
        {
            try
            {
                using (var stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.BackupWriteFailed,
                    "无法写入目录快照文件");
            }
        }

        private static void EnsureDirectory(
            string path,
            ConfigDirectorySnapshotFailureKind missingKind,
            string missingMessage,
            ConfigDirectorySnapshotFailureKind invalidKind,
            string invalidMessage)
        {
            FileAttributes attributes;
            if (!TryGetAttributes(path, invalidKind, invalidMessage, out attributes))
                throw Fail(missingKind, missingMessage);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ReparsePoint,
                    "路径是重解析点");
            }
            if ((attributes & FileAttributes.Directory) == 0)
                throw Fail(invalidKind, invalidMessage);
        }

        private static bool TryGetAttributes(
            string path,
            ConfigDirectorySnapshotFailureKind failure,
            string message,
            out FileAttributes attributes)
        {
            attributes = 0;
            try
            {
                attributes = File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception)
            {
                throw Fail(failure, message);
            }
        }

        private static void EnsureNoReparseInExistingChain(
            string path,
            ConfigDirectorySnapshotFailureKind failure,
            string message)
        {
            string current = path;
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw Fail(failure, message);
                }
                catch (ConfigDirectorySnapshotException)
                {
                    throw;
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (Exception)
                {
                    throw Fail(failure, message);
                }

                DirectoryInfo parent;
                try
                {
                    parent = Directory.GetParent(current);
                }
                catch (Exception)
                {
                    throw Fail(failure, message);
                }
                if (parent == null
                    || string.Equals(
                        parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent.FullName;
            }
        }

        private static string NormalizeDirectory(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    label + "为空");
            }

            bool absolute;
            try
            {
                absolute = IsAbsolutePath(path);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidPath,
                    label + "无效");
            }
            if (!absolute)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidArgument,
                    label + "必须是完整绝对路径");
            }

            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root))
                {
                    throw Fail(
                        ConfigDirectorySnapshotFailureKind.InvalidPath,
                        label + "没有有效根");
                }
                if (full.Length > root.Length)
                    full = full.TrimEnd('\\', '/');
                return full;
            }
            catch (ConfigDirectorySnapshotException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.InvalidPath,
                    label + "无效");
            }
        }

        private static bool IsAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                return false;
            if (path.Length > 1 && path[1] == ':')
            {
                return path.Length > 2
                    && (path[2] == '\\' || path[2] == '/');
            }
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                return true;
            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeSnapshotId(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)
                || snapshotId.Length > 80
                || snapshotId == "."
                || snapshotId == "..")
            {
                return false;
            }
            foreach (char c in snapshotId)
            {
                if (!((c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || c == '-'))
                {
                    return false;
                }
            }
            return true;
        }

        private static string ParseChecksum(byte[] checksumBytes)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(checksumBytes);
            }
            catch (Exception)
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestChecksumMismatch,
                    "manifest checksum 无效");
            }

            if (text.EndsWith("\r\n", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 2);
            else if (text.EndsWith("\n", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);

            if (!IsHex(text, 64))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestChecksumMismatch,
                    "manifest checksum 无效");
            }
            return text.ToLowerInvariant();
        }

        private static string RequireString(
            IDictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value)
                || !(value is string)
                || string.IsNullOrEmpty((string)value))
            {
                throw Fail(
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    "manifest 缺少字段");
            }
            return (string)value;
        }

        private static bool TryGetInt64(
            IDictionary<string, object> map, string key, out long value)
        {
            value = 0;
            object raw;
            if (!map.TryGetValue(key, out raw)) return false;
            if (raw is int)
            {
                value = (int)raw;
                return true;
            }
            if (raw is long)
            {
                value = (long)raw;
                return true;
            }
            if (raw is short)
            {
                value = (short)raw;
                return true;
            }
            if (raw is byte)
            {
                value = (byte)raw;
                return true;
            }
            if (raw is decimal)
            {
                decimal d = (decimal)raw;
                if (d != decimal.Truncate(d)
                    || d < long.MinValue || d > long.MaxValue)
                {
                    return false;
                }
                value = (long)d;
                return true;
            }
            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d)
                    || double.IsInfinity(d)
                    || d != Math.Truncate(d)
                    || d < long.MinValue || d > long.MaxValue)
                {
                    return false;
                }
                value = (long)d;
                return true;
            }
            return false;
        }

        private static bool IsHex(string value, int length)
        {
            if (value == null || value.Length != length) return false;
            foreach (char c in value)
            {
                if (!((c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'f')
                    || (c >= 'A' && c <= 'F')))
                {
                    return false;
                }
            }
            return true;
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    text.Append(hash[i].ToString(
                        "x2", CultureInfo.InvariantCulture));
                }
                return text.ToString();
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i]) return false;
            }
            return true;
        }

        private static ConfigDirectorySnapshotException Fail(
            ConfigDirectorySnapshotFailureKind kind,
            string message)
        {
            return new ConfigDirectorySnapshotException(kind, message);
        }

        private sealed class SourceTree
        {
            public readonly List<SourceFile> Files = new List<SourceFile>();
            public readonly List<SourceDirectory> Directories =
                new List<SourceDirectory>();
        }

        private sealed class SourceDirectory
        {
            public string[] Segments;
        }

        private sealed class SourceFile
        {
            public string FullPath;
            public string RelativePath;
            public string[] Segments;
            public long Bytes;
            public DateTime LastWriteTimeUtc;
        }

        private sealed class DirectoryNode
        {
            public DirectoryNode(
                string fullPath, string relativePath, int depth)
            {
                FullPath = fullPath;
                RelativePath = relativePath;
                Depth = depth;
            }

            public string FullPath { get; private set; }
            public string RelativePath { get; private set; }
            public int Depth { get; private set; }
        }

        private sealed class ManifestEntry
        {
            public string RelativePath;
            public string[] Segments;
            public long Bytes;
            public string Sha256;
        }

        private sealed class ManifestInfo
        {
            public string SnapshotId;
            public int FileCount;
            public long TotalBytes;
            public string ManifestSha256;
            public List<ManifestEntry> Files;
        }

        private sealed class SnapshotLocation
        {
            public SnapshotLocation(string id, string directory)
            {
                Id = id;
                Directory = directory;
            }

            public string Id { get; private set; }
            public string Directory { get; private set; }
        }
    }
}
