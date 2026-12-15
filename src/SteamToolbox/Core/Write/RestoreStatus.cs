namespace SteamToolbox.Core.Write
{
    /// <summary>
    /// 单文件恢复的明确出口。除 Restored 外，任何状态都表示目标没有被本次操作成功替换；
    /// SafeHalt 是唯一无法保证目标回到操作前内容的异常态，必须保留现场。
    /// </summary>
    public enum RestoreStatus
    {
        Restored,
        RejectedInvalidArgument,
        RejectedSource,
        RejectedPathOverlap,
        RejectedTargetMissing,
        RejectedTargetUnsafe,
        RejectedTargetInUse,
        RejectedTargetChanged,
        RejectedSpaceUnknown,
        RejectedInsufficientSpace,
        SnapshotFailed,
        TxnRecordFailed,
        StagingFailed,
        ReplaceFailed,
        VerificationFailedRolledBack,
        CommitRecordFailedRolledBack,
        RollbackFailedSafeHalt,
        SafeHalt,
        // 追加在末尾，避免改变既有状态的数值。
        RejectedRealMode,
        RejectedSimulationRoot
    }
}
