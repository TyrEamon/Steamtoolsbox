using System;

namespace SteamToolbox.Core.Backup
{
    /// <summary>
    /// 已验证的 config 目录级快照引用。与单文件 BackupRef 是两种独立类型：
    /// 公共 API 没有构造函数，只能由 ConfigDirectorySnapshotStore 在 manifest
    /// 自身 checksum 和全部文件校验通过后签发。
    /// </summary>
    public sealed class ConfigDirectorySnapshotRef
    {
        private readonly string _backupRoot;
        private readonly string _snapshotDirectory;

        internal ConfigDirectorySnapshotRef(
            string backupRoot,
            string snapshotId,
            string snapshotDirectory,
            int fileCount,
            long totalBytes,
            string manifestSha256)
        {
            _backupRoot = backupRoot;
            _snapshotDirectory = snapshotDirectory;
            SnapshotId = snapshotId;
            FileCount = fileCount;
            TotalBytes = totalBytes;
            ManifestSha256 = manifestSha256;
        }

        /// <summary>快照目录名，由 UTC 时间和随机 ID 组成；不是绝对路径。</summary>
        public string SnapshotId { get; private set; }

        public int FileCount { get; private set; }

        public long TotalBytes { get; private set; }

        /// <summary>manifest.json 的小写十六进制 SHA-256。</summary>
        public string ManifestSha256 { get; private set; }

        internal string BackupRoot
        {
            get { return _backupRoot; }
        }

        internal string SnapshotDirectory
        {
            get { return _snapshotDirectory; }
        }

        internal static ConfigDirectorySnapshotRef CreateVerified(
            string backupRoot,
            string snapshotId,
            string snapshotDirectory,
            int fileCount,
            long totalBytes,
            string manifestSha256)
        {
            return new ConfigDirectorySnapshotRef(
                backupRoot,
                snapshotId,
                snapshotDirectory,
                fileCount,
                totalBytes,
                manifestSha256);
        }

        /// <summary>日志友好文本，只包含类型名和快照 ID，不包含绝对路径。</summary>
        public override string ToString()
        {
            return "config-directory/" + SnapshotId;
        }
    }
}
