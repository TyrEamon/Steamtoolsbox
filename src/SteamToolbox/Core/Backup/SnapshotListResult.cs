using System.Collections.Generic;

namespace SteamToolbox.Core.Backup
{
    /// <summary>备份根的可解释状态；不携带路径或底层异常文本。</summary>
    public enum BackupRootState
    {
        Present,
        Missing,
        Unreadable
    }

    /// <summary>
    /// 列举结果：只含可选的 manifest 有效快照 ID；SkippedCandidates 表示
    /// 具本产品快照文件痕迹但无法安全读取 manifest 的候选数。
    /// </summary>
    public sealed class SnapshotListResult
    {
        public SnapshotListResult(
            IList<string> snapshotIds,
            int skippedCandidates,
            BackupRootState rootState)
        {
            SnapshotIds = snapshotIds == null
                ? new List<string>()
                : new List<string>(snapshotIds);
            SkippedCandidates = skippedCandidates < 0 ? 0 : skippedCandidates;
            RootState = rootState;
        }

        public IList<string> SnapshotIds { get; private set; }
        public int SkippedCandidates { get; private set; }
        public BackupRootState RootState { get; private set; }
    }
}
