using System.Collections.Generic;

namespace SteamToolbox.Core.Write
{
    /// <summary>
    /// 恢复结果。Message 不携带绝对路径；路径只放在本地排障用的属性中。
    /// </summary>
    public sealed class RestoreResult
    {
        internal RestoreResult(
            RestoreStatus status,
            string message,
            string transactionId,
            string transactionDirectory,
            string preRestoreSnapshotId,
            string targetPath,
            string stagingPath,
            string originalPath,
            bool safeHalt)
        {
            Status = status;
            Message = message;
            TransactionId = transactionId;
            TransactionDirectory = transactionDirectory;
            PreRestoreSnapshotId = preRestoreSnapshotId;
            TargetPath = targetPath;
            StagingPath = stagingPath;
            OriginalPath = originalPath;
            SafeHalt = safeHalt;
        }

        public RestoreStatus Status { get; private set; }

        public string Message { get; private set; }

        public bool Succeeded
        {
            get { return Status == RestoreStatus.Restored; }
        }

        public bool SafeHalt { get; private set; }

        public string TransactionId { get; private set; }

        public string TransactionDirectory { get; private set; }

        public string PreRestoreSnapshotId { get; private set; }

        public string TargetPath { get; private set; }

        public string StagingPath { get; private set; }

        public string OriginalPath { get; private set; }

        /// <summary>
        /// SAFE_HALT 时需要展示的 target/staging/orig 非空路径。
        /// 这是排障信息，不进入普通 oplog。
        /// </summary>
        public IList<string> SafeHaltPaths
        {
            get
            {
                var paths = new List<string>();
                AddExisting(paths, TargetPath);
                AddExisting(paths, StagingPath);
                AddExisting(paths, OriginalPath);
                return paths.AsReadOnly();
            }
        }

        private static void AddExisting(IList<string> paths, string path)
        {
            if (!string.IsNullOrEmpty(path)) paths.Add(path);
        }
    }
}
