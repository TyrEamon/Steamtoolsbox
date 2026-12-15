using System;

namespace SteamToolbox.Core.Backup
{
    public enum ConfigDirectorySnapshotFailureKind
    {
        InvalidArgument,
        InvalidPath,
        PathOverlap,
        ReparsePoint,
        SourceMissing,
        SourceUnreadable,
        SourceInvalid,
        SourceTooLarge,
        SourceChanged,
        TooManyFiles,
        TotalTooLarge,
        InvalidRelativePath,
        NameConflict,
        BackupWriteFailed,
        ManifestMissing,
        ManifestChecksumMismatch,
        ManifestInvalid,
        FileDamaged,
        FileMissing,
        FileUnexpected
    }

    /// <summary>目录级快照失败；消息不携带绝对路径或底层异常文本。</summary>
    public sealed class ConfigDirectorySnapshotException : Exception
    {
        public ConfigDirectorySnapshotException(
            ConfigDirectorySnapshotFailureKind kind,
            string message)
            : base(message)
        {
            Kind = kind;
        }

        public ConfigDirectorySnapshotFailureKind Kind { get; private set; }
    }
}
