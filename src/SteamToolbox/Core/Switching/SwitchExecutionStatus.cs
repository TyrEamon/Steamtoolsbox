namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 受限切换执行器的明确出口。只有 Committed 表示 K1 文件已完成移动；
    /// 其他状态都必须让调用方知道没有提交，或者需要人工保留现场。
    /// </summary>
    public enum SwitchExecutionStatus
    {
        Committed,
        RejectedRealMode,
        UnsupportedPreset,
        RejectedInvalidArgument,
        RejectedPathOverlap,
        RejectedSourceMissing,
        RejectedSourceUnsafe,
        RejectedSourceInUse,
        RejectedSourceChanged,
        RejectedSourceTooLarge,
        RejectedTargetExists,
        RejectedTargetUnsafe,
        RejectedTargetChanged,
        SnapshotFailed,
        TxnRecordFailed,
        PreserveFailed,
        MoveFailedTargetUnchanged,
        MoveFailedRolledBack,
        VerificationFailedRolledBack,
        CommitRecordFailedRolledBack,
        RollbackFailedSafeHalt,
        RejectedSimulationRoot,
        RejectedPlanConflict,
        NothingToDo,
        ConfigVdfFailed
    }
}
