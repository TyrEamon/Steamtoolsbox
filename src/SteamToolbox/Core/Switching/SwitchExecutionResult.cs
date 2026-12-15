namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 切换执行结果。Message 不携带绝对路径；具体路径只存在于事务目录的
    /// plan.json/journal 中。SafeHalt 表示回滚失败，调用方必须保留事务现场。
    /// </summary>
    public sealed class SwitchExecutionResult
    {
        internal SwitchExecutionResult(
            SwitchExecutionStatus status,
            string message,
            string transactionId,
            string transactionDirectory,
            string snapshotId,
            string sourceBeforeSha256,
            string targetAfterSha256,
            bool safeHalt)
            : this(
                status, message, transactionId, transactionDirectory, snapshotId,
                sourceBeforeSha256, targetAfterSha256, safeHalt, 0, 0)
        {
        }

        internal SwitchExecutionResult(
            SwitchExecutionStatus status,
            string message,
            string transactionId,
            string transactionDirectory,
            string snapshotId,
            string sourceBeforeSha256,
            string targetAfterSha256,
            bool safeHalt,
            int stepsExecuted,
            int stepsSkipped)
        {
            Status = status;
            Message = message;
            TransactionId = transactionId;
            TransactionDirectory = transactionDirectory;
            SnapshotId = snapshotId;
            SourceBeforeSha256 = sourceBeforeSha256;
            TargetAfterSha256 = targetAfterSha256;
            SafeHalt = safeHalt;
            StepsExecuted = stepsExecuted;
            StepsSkipped = stepsSkipped;
        }

        /// <summary>本次实际写入的动作数（移动 + 复制）。</summary>
        public int StepsExecuted { get; private set; }

        /// <summary>按计划明确跳过的项数（例如 config.vdf 结构化清理）。</summary>
        public int StepsSkipped { get; private set; }

        public SwitchExecutionStatus Status { get; private set; }

        public string Message { get; private set; }

        public bool Succeeded
        {
            get { return Status == SwitchExecutionStatus.Committed; }
        }

        public bool SafeHalt { get; private set; }

        public string TransactionId { get; private set; }

        /// <summary>事务私有数据目录；可能包含绝对路径，不应直接展示在普通日志中。</summary>
        public string TransactionDirectory { get; private set; }

        public string SnapshotId { get; private set; }

        public string SourceBeforeSha256 { get; private set; }

        public string TargetAfterSha256 { get; private set; }
    }
}
