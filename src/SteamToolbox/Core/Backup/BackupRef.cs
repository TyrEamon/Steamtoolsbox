using System;

namespace SteamToolbox.Core.Backup
{
    /// <summary>
    /// 已验证备份的不可伪造引用。公共 API 没有构造函数；只能由 BackupStore
    /// 在校验完 manifest、checksum 和 payload 后签发。
    /// </summary>
    public sealed class BackupRef
    {
        private readonly string _backupRoot;
        private readonly string _snapshotDirectory;

        internal BackupRef(
            string backupRoot,
            string objectName,
            string snapshotId,
            long payloadBytes,
            string payloadSha256,
            string snapshotDirectory)
        {
            _backupRoot = backupRoot;
            _snapshotDirectory = snapshotDirectory;
            ObjectName = objectName;
            SnapshotId = snapshotId;
            PayloadBytes = payloadBytes;
            PayloadSha256 = payloadSha256;
        }

        /// <summary>只允许在受控对象名集合内；不包含目录分隔符。</summary>
        public string ObjectName { get; private set; }

        /// <summary>快照目录名，由 UTC 时间和随机 ID 组成；不是绝对路径。</summary>
        public string SnapshotId { get; private set; }

        public long PayloadBytes { get; private set; }

        /// <summary>小写十六进制 SHA-256。</summary>
        public string PayloadSha256 { get; private set; }

        internal string BackupRoot
        {
            get { return _backupRoot; }
        }

        internal string SnapshotDirectory
        {
            get { return _snapshotDirectory; }
        }

        internal static BackupRef CreateVerified(
            string backupRoot,
            string objectName,
            string snapshotId,
            long payloadBytes,
            string payloadSha256,
            string snapshotDirectory)
        {
            return new BackupRef(
                backupRoot,
                objectName,
                snapshotId,
                payloadBytes,
                payloadSha256,
                snapshotDirectory);
        }

        /// <summary>日志友好文本，只包含对象名和快照 ID，不包含绝对路径。</summary>
        public override string ToString()
        {
            return ObjectName + "/" + SnapshotId;
        }
    }
}
