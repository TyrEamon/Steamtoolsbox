using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Write;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 受限切换执行器的第一切片。只处理 K1 的 XInput1_4.dll 在
    /// Steam 根目录与 config\_st_parked 之间的一次移动。
    ///
    /// 该入口只接受显式 simulation=true；真实模式永远拒绝。它没有 UI 按钮
    /// 绑定，也不执行 OST、manifest、lua、toml、config.vdf 或进程操作。
    /// 移动前必须取得并重新验证 config 目录级快照；因为该快照不覆盖根目录
    /// DLL，服务还会在事务私有目录独立保存 K1 原字节和哈希。
    /// </summary>
    public static class SwitchExecutionService
    {
        public const string InjectorFileName = "XInput1_4.dll";
        public const string ConfigDirectoryName = "config";
        public const string ParkDirectoryName = "_st_parked";
        public const string PlanFileName = SwitchTransaction.PlanFileName;
        public const string JournalFileName = SwitchTransaction.JournalFileName;
        public const string ChecksumsFileName = SwitchTransaction.ChecksumsFileName;
        public const string PreservedFileName = SwitchTransaction.PreservedFileName;

        private const int BufferSize = 81920;

        /// <summary>
        /// 执行一次 K1 移动。大号把根目录 DLL 移入暂存区；小号-ST 把它移回根目录。
        /// 重复调用不会猜测“已经切换成功”，而会因源缺失/目标已存在明确阻断。
        /// </summary>
        public static SwitchExecutionResult Execute(
            SwitchPreset preset,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            bool simulation)
        {
            // 必须是第一个判断：真实模式在读取、快照或写入之前就拒绝。
            if (!simulation)
            {
                return Fail(
                    SwitchExecutionStatus.RejectedRealMode,
                    "执行器只接受 simulation=true；真实模式始终拒绝");
            }

            if (preset != SwitchPreset.Main && preset != SwitchPreset.AltSt)
            {
                return Fail(
                    SwitchExecutionStatus.UnsupportedPreset,
                    "本切片只支持大号与小号-ST 的 K1 注入器移动；小号-OST 及其他步骤未实现");
            }

            SwitchPaths paths;
            SwitchExecutionStatus status;
            string message;
            if (!TryPreparePaths(
                preset, steamRoot, dataRoot, backupRoot,
                out paths, out status, out message))
            {
                return Fail(status, message);
            }

            if (!SimulationRootGuard.IsMarked(paths.SteamRoot))
                return Fail(
                    SwitchExecutionStatus.RejectedSimulationRoot,
                    "模拟根缺少有效标记，或发现 steam.exe；拒绝切换");

            byte[] sourceBytes;
            string sourceSha256;
            if (!TryReadSource(
                paths.SourcePath,
                out sourceBytes,
                out sourceSha256,
                out status,
                out message))
            {
                return Fail(status, message);
            }

            string txnId = Guid.NewGuid().ToString("N");
            var context = new SwitchContext
            {
                Preset = preset,
                Paths = paths,
                SourceBytes = sourceBytes,
                SourceSha256 = sourceSha256,
                TransactionId = txnId
            };

            try
            {
                context.Transaction = new SwitchTransaction(
                    paths.DataRoot,
                    txnId,
                    preset,
                    paths.SourcePath,
                    paths.TargetPath,
                    sourceSha256,
                    sourceBytes.LongLength);
                context.Transaction.Create();
            }
            catch (Exception)
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入事务计划失败，目标未修改",
                    context);
            }

            try
            {
                context.Transaction.Append(
                    "snapshotting",
                    "开始创建并校验 config 目录级快照");
            }
            catch (Exception)
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入快照状态失败，目标未修改",
                    context);
            }

            ConfigDirectorySnapshotRef snapshot;
            if (!TryTakeSnapshot(paths, out snapshot, out message))
            {
                TryAppend(
                    context.Transaction,
                    "snapshot_failed",
                    "config 目录级快照失败，未执行移动");
                return Fail(
                    SwitchExecutionStatus.SnapshotFailed,
                    "config 目录级快照失败，目标未修改",
                    context);
            }

            context.SnapshotId = snapshot.SnapshotId;
            try
            {
                context.Transaction.Append(
                    "snapshot_taken",
                    "config 目录级快照已校验",
                    "snapshotId",
                    snapshot.SnapshotId);
            }
            catch (Exception)
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入快照记录失败，目标未修改",
                    context);
            }

            // 快照可能耗时；移动前重新读取源文件，防止期间被外部替换。
            byte[] afterSnapshotBytes;
            string afterSnapshotSha256;
            if (!TryReadSource(
                paths.SourcePath,
                out afterSnapshotBytes,
                out afterSnapshotSha256,
                out status,
                out message))
            {
                TryAppend(
                    context.Transaction,
                    "source_recheck_failed",
                    "快照后源文件不可读或被占用");
                return Fail(status, message, context);
            }

            if (!BytesEqual(afterSnapshotBytes, sourceBytes)
                || !string.Equals(
                    afterSnapshotSha256, sourceSha256, StringComparison.Ordinal))
            {
                TryAppend(
                    context.Transaction,
                    "source_changed",
                    "快照后源文件发生变化，未执行移动");
                return Fail(
                    SwitchExecutionStatus.RejectedSourceChanged,
                    "快照后源文件发生变化，目标未修改",
                    context);
            }

            // config 快照不覆盖根目录 DLL，因此独立保全 K1 原字节。
            try
            {
                context.Transaction.WritePreserved(afterSnapshotBytes);
                byte[] preserved;
                string preservedMessage;
                if (!TryReadRegularFile(
                    context.Transaction.PreservedPath,
                    out preserved,
                    out preservedMessage)
                    || !BytesEqual(preserved, afterSnapshotBytes)
                    || !string.Equals(
                        Sha256(preserved),
                        sourceSha256,
                        StringComparison.Ordinal))
                {
                    throw new IOException("preserved mismatch");
                }

                TryAppend(
                    context.Transaction,
                    "k1_preserved",
                    "K1 原字节已独立保全",
                    "sourceBeforeSha256",
                    sourceSha256);
            }
            catch (Exception)
            {
                TryAppend(
                    context.Transaction,
                    "preserve_failed",
                    "K1 原字节保全失败，未执行移动");
                return Fail(
                    SwitchExecutionStatus.PreserveFailed,
                    "K1 原字节保全失败，目标未修改",
                    context);
            }

            // 最后一次读取源文件，尽量缩小“校验后到 Move 前”的竞争窗口。
            byte[] beforeMoveBytes;
            string beforeMoveSha256;
            if (!TryReadSource(
                paths.SourcePath,
                out beforeMoveBytes,
                out beforeMoveSha256,
                out status,
                out message))
            {
                TryAppend(
                    context.Transaction,
                    "source_before_move_failed",
                    "移动前源文件不可读或被占用");
                return Fail(status, message, context);
            }

            if (!BytesEqual(beforeMoveBytes, afterSnapshotBytes)
                || !string.Equals(
                    beforeMoveSha256, sourceSha256, StringComparison.Ordinal))
            {
                TryAppend(
                    context.Transaction,
                    "source_changed_before_move",
                    "移动前源文件发生变化，未执行移动");
                return Fail(
                    SwitchExecutionStatus.RejectedSourceChanged,
                    "移动前源文件发生变化，目标未修改",
                    context);
            }

            if (PathExists(paths.TargetPath))
            {
                TryAppend(
                    context.Transaction,
                    "target_appeared",
                    "快照后目标出现，拒绝覆盖");
                return Fail(
                    SwitchExecutionStatus.RejectedTargetChanged,
                    "快照后目标出现，拒绝覆盖；目标未由本次操作修改",
                    context);
            }

            // 目标父目录在快照和源校验之后按需创建；已有同名文件/重解析点一律拒绝。
            if (!EnsureTargetParent(
                paths.TargetPath, out status, out message))
            {
                TryAppend(
                    context.Transaction,
                    "target_parent_failed",
                    "目标父目录不可安全使用，未执行移动");
                return Fail(status, message, context);
            }

            if (PathExists(paths.TargetPath))
            {
                TryAppend(
                    context.Transaction,
                    "target_appeared_after_parent",
                    "创建目标父目录后目标出现，拒绝覆盖");
                return Fail(
                    SwitchExecutionStatus.RejectedTargetChanged,
                    "目标出现，拒绝覆盖；目标未由本次操作修改",
                    context);
            }

            try
            {
                context.Transaction.Append(
                    "applying",
                    "开始移动 K1 注入器");
            }
            catch (Exception)
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入 applying 状态失败，目标未修改",
                    context);
            }

            try
            {
                // File.Move 不覆盖已有目标；目标存在时会在调用前被拒绝。
                File.Move(paths.SourcePath, paths.TargetPath);
            }
            catch (Exception)
            {
                return HandleMoveFailure(context);
            }

            try
            {
                context.Transaction.Append(
                    "move_completed",
                    "K1 注入器移动完成，开始校验");
            }
            catch (Exception)
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.TxnRecordFailed,
                    "移动后事务记录失败");
            }

            try
            {
                context.Transaction.Append(
                    "verifying",
                    "校验移动后的源、目标和哈希");
            }
            catch (Exception)
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入 verifying 状态失败");
            }

            if (PathExists(paths.SourcePath))
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.VerificationFailedRolledBack,
                    "移动后源文件仍然存在，拒绝提交");
            }

            byte[] targetBytes;
            string targetMessage;
            if (!TryReadRegularFile(
                paths.TargetPath, out targetBytes, out targetMessage)
                || !BytesEqual(targetBytes, afterSnapshotBytes)
                || !string.Equals(
                    Sha256(targetBytes), sourceSha256, StringComparison.Ordinal))
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.VerificationFailedRolledBack,
                    "移动后目标哈希或字节数不符，已拒绝提交");
            }

            string targetSha256 = Sha256(targetBytes);
            try
            {
                context.Transaction.Append(
                    "verified",
                    "源已消失，目标哈希与字节数校验通过",
                    "targetAfterSha256",
                    targetSha256);
            }
            catch (Exception)
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入 verified 状态失败");
            }

            try
            {
                context.Transaction.Append("committed", "事务已提交");
                context.Transaction.WriteChecksums();
            }
            catch (Exception)
            {
                return RollbackAfterMove(
                    context,
                    SwitchExecutionStatus.CommitRecordFailedRolledBack,
                    "事务提交记录或 checksums 写入失败");
            }

            WriteSummary(context, SwitchExecutionStatus.Committed);
            return new SwitchExecutionResult(
                SwitchExecutionStatus.Committed,
                "K1 注入器移动成功",
                context.TransactionId,
                context.Transaction.DirectoryPath,
                context.SnapshotId,
                context.SourceSha256,
                targetSha256,
                false);
        }

        private static bool TryPreparePaths(
            SwitchPreset preset,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            out SwitchPaths paths,
            out SwitchExecutionStatus status,
            out string message)
        {
            paths = null;
            status = SwitchExecutionStatus.RejectedInvalidArgument;
            message = null;

            string steam;
            string data;
            string backup;
            string reason;
            if (!TryNormalizeDirectory(steamRoot, out steam, out reason))
            {
                message = "Steam 根目录无效：" + reason;
                return false;
            }
            if (!TryNormalizeDirectory(dataRoot, out data, out reason))
            {
                message = "数据根目录无效：" + reason;
                return false;
            }
            if (!TryNormalizeDirectory(backupRoot, out backup, out reason))
            {
                message = "备份根目录无效：" + reason;
                return false;
            }

            if (!Directory.Exists(steam))
            {
                status = SwitchExecutionStatus.RejectedSourceMissing;
                message = "Steam 根目录不存在";
                return false;
            }

            string config = Path.Combine(steam, ConfigDirectoryName);
            if (!Directory.Exists(config))
            {
                status = SwitchExecutionStatus.RejectedSourceMissing;
                message = "config 目录不存在";
                return false;
            }

            if (HasReparsePointInChain(steam)
                || HasReparsePointInChain(config)
                || HasReparsePointInChain(data)
                || HasReparsePointInChain(backup)
                || HasReparsePointInChain(Path.Combine(data, "txn")))
            {
                status = SwitchExecutionStatus.RejectedTargetUnsafe;
                message = "Steam、config、数据根、事务目录或备份根路径包含重解析点";
                return false;
            }

            if (IsOverlapping(steam, data)
                || IsOverlapping(steam, backup)
                // 默认备份根位于 dataRoot/backups，允许备份根包含于数据根；
                // 反过来会把事务记录混入备份区，必须拒绝。
                || IsSameOrInside(data, backup))
            {
                status = SwitchExecutionStatus.RejectedPathOverlap;
                message = "Steam 根、数据根和备份根未安全分离";
                return false;
            }

            string source;
            string target;
            if (preset == SwitchPreset.Main)
            {
                source = Path.Combine(steam, InjectorFileName);
                target = Path.Combine(
                    Path.Combine(
                        Path.Combine(steam, ConfigDirectoryName),
                        ParkDirectoryName),
                    InjectorFileName);
            }
            else
            {
                source = Path.Combine(
                    Path.Combine(
                        Path.Combine(steam, ConfigDirectoryName),
                        ParkDirectoryName),
                    InjectorFileName);
                target = Path.Combine(steam, InjectorFileName);
            }

            if (!IsSameOrInside(source, steam)
                || !IsSameOrInside(target, steam)
                || string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                status = SwitchExecutionStatus.RejectedPathOverlap;
                message = "K1 源路径与目标路径未安全分离";
                return false;
            }

            if (HasReparsePointInChain(source))
            {
                status = SwitchExecutionStatus.RejectedSourceUnsafe;
                message = "K1 源路径包含重解析点";
                return false;
            }
            if (HasReparsePointInChain(target))
            {
                status = SwitchExecutionStatus.RejectedTargetUnsafe;
                message = "K1 目标路径包含重解析点";
                return false;
            }

            // 先确认源状态；这样重复调用会明确报“源缺失”，而不是把已有
            // 暂存文件误认为一次新的覆盖目标。
            if (!File.Exists(source))
            {
                status = Directory.Exists(source)
                    ? SwitchExecutionStatus.RejectedSourceUnsafe
                    : SwitchExecutionStatus.RejectedSourceMissing;
                message = status == SwitchExecutionStatus.RejectedSourceUnsafe
                    ? "源路径不是普通文件"
                    : "源文件不存在";
                return false;
            }

            FileAttributes sourceAttributes;
            if (!TryGetAttributes(source, out sourceAttributes))
            {
                status = SwitchExecutionStatus.RejectedSourceUnsafe;
                message = "源文件不可读";
                return false;
            }
            if ((sourceAttributes & FileAttributes.Directory) != 0
                || (sourceAttributes & FileAttributes.ReparsePoint) != 0)
            {
                status = SwitchExecutionStatus.RejectedSourceUnsafe;
                message = "源文件不是普通文件";
                return false;
            }
            if ((sourceAttributes & FileAttributes.ReadOnly) != 0)
            {
                status = SwitchExecutionStatus.RejectedSourceUnsafe;
                message = "源文件为只读，拒绝移动";
                return false;
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                status = SwitchExecutionStatus.RejectedTargetExists;
                message = "目标已存在，拒绝覆盖";
                return false;
            }

            string targetParent = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(targetParent))
            {
                status = SwitchExecutionStatus.RejectedTargetUnsafe;
                message = "目标父目录无效";
                return false;
            }

            FileAttributes parentAttributes;
            if (TryGetAttributes(targetParent, out parentAttributes))
            {
                if ((parentAttributes & FileAttributes.Directory) == 0
                    || (parentAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    status = SwitchExecutionStatus.RejectedTargetUnsafe;
                    message = "目标父目录不是安全的普通目录";
                    return false;
                }
            }
            else if (File.Exists(targetParent))
            {
                status = SwitchExecutionStatus.RejectedTargetUnsafe;
                message = "目标父路径不是目录";
                return false;
            }

            paths = new SwitchPaths
            {
                SteamRoot = steam,
                DataRoot = data,
                BackupRoot = backup,
                SourcePath = source,
                TargetPath = target
            };
            status = SwitchExecutionStatus.Committed;
            return true;
        }

        private static bool TryTakeSnapshot(
            SwitchPaths paths,
            out ConfigDirectorySnapshotRef snapshot,
            out string message)
        {
            snapshot = null;
            message = null;
            try
            {
                snapshot = ConfigDirectorySnapshotStore.Take(
                    paths.SteamRoot, paths.BackupRoot);
                if (snapshot == null)
                    throw new InvalidOperationException("snapshot not issued");
                snapshot = ConfigDirectorySnapshotStore.Verify(snapshot);
                if (snapshot == null)
                    throw new InvalidOperationException("snapshot not verified");
                return true;
            }
            catch (Exception)
            {
                snapshot = null;
                message = "config 目录级快照创建或校验失败";
                return false;
            }
        }

        private static bool TryReadSource(
            string path,
            out byte[] bytes,
            out string sha256,
            out SwitchExecutionStatus status,
            out string message)
        {
            bytes = null;
            sha256 = null;
            status = SwitchExecutionStatus.RejectedSourceUnsafe;
            message = "源文件不可读";

            FileAttributes attributes;
            if (!File.Exists(path))
            {
                status = Directory.Exists(path)
                    ? SwitchExecutionStatus.RejectedSourceUnsafe
                    : SwitchExecutionStatus.RejectedSourceMissing;
                message = status == SwitchExecutionStatus.RejectedSourceUnsafe
                    ? "源路径不是普通文件"
                    : "源文件不存在";
                return false;
            }
            if (!TryGetAttributes(path, out attributes))
            {
                status = SwitchExecutionStatus.RejectedSourceUnsafe;
                message = "源文件不可读";
                return false;
            }
            if ((attributes & FileAttributes.Directory) != 0
                || (attributes & FileAttributes.ReparsePoint) != 0)
            {
                message = "源文件不是普通文件";
                return false;
            }
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                message = "源文件为只读";
                return false;
            }

            try
            {
                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (stream.Length > BackupStore.MaxSourceBytes)
                    {
                        status = SwitchExecutionStatus.RejectedSourceTooLarge;
                        message = "源文件超过切换事务上限";
                        return false;
                    }
                    bytes = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
            }
            catch (FileNotFoundException)
            {
                status = SwitchExecutionStatus.RejectedSourceMissing;
                message = "源文件不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                status = SwitchExecutionStatus.RejectedSourceMissing;
                message = "源文件不存在";
                return false;
            }
            catch (IOException)
            {
                status = SwitchExecutionStatus.RejectedSourceInUse;
                message = "源文件被占用、不可读或超过上限";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                message = "无权限读取源文件";
                return false;
            }
            catch (Exception)
            {
                message = "源文件读取失败";
                return false;
            }

            if (bytes.Length == 0)
            {
                message = "源文件为空，拒绝作为 K1 来源";
                return false;
            }

            sha256 = Sha256(bytes);
            status = SwitchExecutionStatus.Committed;
            return true;
        }

        private static bool EnsureTargetParent(
            string targetPath,
            out SwitchExecutionStatus status,
            out string message)
        {
            status = SwitchExecutionStatus.Committed;
            message = null;
            string parent = null;
            try
            {
                parent = Path.GetDirectoryName(targetPath);
                if (string.IsNullOrEmpty(parent))
                {
                    status = SwitchExecutionStatus.RejectedTargetUnsafe;
                    message = "目标父目录无效";
                    return false;
                }

                FileAttributes attributes;
                if (TryGetAttributes(parent, out attributes))
                {
                    if ((attributes & FileAttributes.Directory) == 0
                        || (attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        status = SwitchExecutionStatus.RejectedTargetUnsafe;
                        message = "目标父目录不是安全的普通目录";
                        return false;
                    }
                }
                else
                {
                    if (File.Exists(parent))
                    {
                        status = SwitchExecutionStatus.RejectedTargetUnsafe;
                        message = "目标父路径不是目录";
                        return false;
                    }
                    // 快照之后才创建暂存目录；不会触碰已有文件。
                    Directory.CreateDirectory(parent);
                }

                if (HasReparsePointInChain(parent))
                {
                    status = SwitchExecutionStatus.RejectedTargetUnsafe;
                    message = "目标父目录包含重解析点";
                    return false;
                }
                return true;
            }
            catch (Exception)
            {
                status = SwitchExecutionStatus.RejectedTargetUnsafe;
                message = "目标父目录不可安全创建或使用";
                return false;
            }
        }

        private static SwitchExecutionResult HandleMoveFailure(
            SwitchContext context)
        {
            string source = context.Paths.SourcePath;
            string target = context.Paths.TargetPath;

            if (SourceEquals(source, context.SourceBytes, context.SourceSha256)
                && !PathExists(target))
            {
                TryAppend(
                    context.Transaction,
                    "move_failed_target_unchanged",
                    "移动失败，源和目标均未改变");
                return Fail(
                    SwitchExecutionStatus.MoveFailedTargetUnchanged,
                    "移动失败，目标未修改",
                    context);
            }

            // 目标在预检后出现：源仍在原位，拒绝覆盖而不是猜测移动结果。
            if (SourceEquals(source, context.SourceBytes, context.SourceSha256)
                && PathExists(target))
            {
                TryAppend(
                    context.Transaction,
                    "move_failed_target_appeared",
                    "移动失败且目标已存在，源保持原位");
                return Fail(
                    SwitchExecutionStatus.RejectedTargetChanged,
                    "移动失败：目标已存在，源未修改",
                    context);
            }

            if (TryRollback(context))
            {
                TryAppend(
                    context.Transaction,
                    "rolled_back",
                    "移动失败后已恢复到操作前内容");
                return Fail(
                    SwitchExecutionStatus.MoveFailedRolledBack,
                    "移动失败；已回滚，目标未保留新内容",
                    context);
            }

            TryAppend(
                context.Transaction,
                "safe_halt",
                "移动失败且无法确认源/目标原内容，必须保留现场");
            return Fail(
                SwitchExecutionStatus.RollbackFailedSafeHalt,
                "移动失败且回滚失败，SAFE_HALT",
                context,
                true);
        }

        private static SwitchExecutionResult RollbackAfterMove(
            SwitchContext context,
            SwitchExecutionStatus failureStatus,
            string message)
        {
            TryAppend(context.Transaction, "rollback_started", message);
            if (TryRollback(context))
            {
                TryAppend(
                    context.Transaction,
                    "rolled_back",
                    "目标已恢复到操作前内容");
                return Fail(
                    failureStatus,
                    message + "；已回滚",
                    context);
            }

            TryAppend(
                context.Transaction,
                "safe_halt",
                "回滚失败，必须保留源、目标、事务记录和保全文件现场");
            return Fail(
                SwitchExecutionStatus.RollbackFailedSafeHalt,
                message + "；回滚失败，SAFE_HALT",
                context,
                true);
        }

        /// <summary>
        /// 只在能证明操作前内容时回滚；绝不删除或覆盖已存在的文件。
        /// 优先把目标移回原位；目标丢失时可用独立保全的字节重建源文件。
        /// </summary>
        private static bool TryRollback(SwitchContext context)
        {
            string source = context.Paths.SourcePath;
            string target = context.Paths.TargetPath;

            // 外部可能在移动期间替换父目录；无法证明路径安全时不做回滚写入。
            if (HasReparsePointInChain(source)
                || HasReparsePointInChain(target))
            {
                return false;
            }

            bool sourceExists = PathExists(source);
            bool targetExists = PathExists(target);

            if (sourceExists
                && SourceEquals(source, context.SourceBytes, context.SourceSha256))
            {
                // 源仍在原位且目标不存在：移动未发生，已经处于操作前状态。
                if (!targetExists) return true;
                // 源和目标同时存在，无法判断哪一个是本次移动的结果。
                return false;
            }

            if (!sourceExists
                && targetExists
                && SourceEquals(target, context.SourceBytes, context.SourceSha256))
            {
                try
                {
                    File.Move(target, source);
                    return !PathExists(target)
                        && SourceEquals(
                            source,
                            context.SourceBytes,
                            context.SourceSha256);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            if (!sourceExists && !targetExists)
            {
                string parent;
                try
                {
                    parent = Path.GetDirectoryName(source);
                }
                catch (Exception)
                {
                    return false;
                }
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                    return false;

                try
                {
                    WriteNewFile(source, context.SourceBytes);
                    return SourceEquals(
                        source,
                        context.SourceBytes,
                        context.SourceSha256);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            // 目标内容不符、源和目标同时存在，或源内容已变：不猜测修复。
            return false;
        }

        private static bool SourceEquals(
            string path,
            byte[] expectedBytes,
            string expectedSha256)
        {
            try
            {
                if (!File.Exists(path)) return false;
                FileAttributes attributes;
                if (!TryGetAttributes(path, out attributes))
                    return false;
                if ((attributes & FileAttributes.Directory) != 0
                    || (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                byte[] actual;
                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    actual = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
                return actual.LongLength == expectedBytes.LongLength
                    && string.Equals(
                        Sha256(actual), expectedSha256, StringComparison.Ordinal)
                    && BytesEqual(actual, expectedBytes);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryReadRegularFile(
            string path,
            out byte[] bytes,
            out string message)
        {
            bytes = null;
            message = "文件不可读";
            try
            {
                if (!File.Exists(path)) return false;
                FileAttributes attributes;
                if (!TryGetAttributes(path, out attributes))
                    return false;
                if ((attributes & FileAttributes.Directory) != 0
                    || (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > BackupStore.MaxSourceBytes)
                    {
                        message = "文件超过上限";
                        return false;
                    }
                    bytes = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
                if (bytes.Length == 0)
                {
                    message = "文件为空";
                    return false;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryAppend(
            SwitchTransaction transaction,
            string state,
            string detail)
        {
            TryAppend(transaction, state, detail, null, null);
        }

        private static void TryAppend(
            SwitchTransaction transaction,
            string state,
            string detail,
            string extraKey,
            string extraValue)
        {
            if (transaction == null) return;
            try
            {
                transaction.Append(state, detail, extraKey, extraValue);
            }
            catch (Exception)
            {
            }
        }

        private static void WriteSummary(
            SwitchContext context,
            SwitchExecutionStatus status)
        {
            if (context == null || context.Paths == null) return;
            try
            {
                // 只写预设、对象名、事务 ID、快照 ID 和状态；不写绝对路径。
                new OpLog(context.Paths.DataRoot).Write(
                    "switch",
                    "preset", context.Preset.ToString(),
                    "object", InjectorFileName,
                    "txn", context.TransactionId ?? string.Empty,
                    "snapshot", context.SnapshotId ?? string.Empty,
                    "status", status.ToString(),
                    "reason", status == SwitchExecutionStatus.SnapshotFailed
                        ? "blocked_by_snapshot"
                        : string.Empty);
            }
            catch (Exception)
            {
                // 普通日志失败不得改变执行结果。
            }
        }

        private static SwitchExecutionResult Fail(
            SwitchExecutionStatus status,
            string message,
            SwitchContext context = null,
            bool safeHalt = false)
        {
            if (context != null)
                WriteSummary(context, status);

            return new SwitchExecutionResult(
                status,
                message,
                context == null ? null : context.TransactionId,
                context == null || context.Transaction == null
                    ? null
                    : context.Transaction.DirectoryPath,
                context == null ? null : context.SnapshotId,
                context == null ? null : context.SourceSha256,
                null,
                safeHalt);
        }

        private static bool TryNormalizeDirectory(
            string value,
            out string fullPath,
            out string reason)
        {
            fullPath = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                reason = "路径为空";
                return false;
            }

            try
            {
                if (!Path.IsPathRooted(value))
                {
                    reason = "不是绝对路径";
                    return false;
                }
                string inputRoot = Path.GetPathRoot(value);
                string full = Path.GetFullPath(value);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root)
                    || !string.Equals(
                        inputRoot, root, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "不是完整绝对路径";
                    return false;
                }
                if (full.Length > root.Length)
                    full = full.TrimEnd(
                        Path.DirectorySeparatorChar,
                        Path.AltDirectorySeparatorChar);
                fullPath = full;
                return true;
            }
            catch (Exception)
            {
                reason = "路径格式无效";
                return false;
            }
        }

        private static bool TryGetAttributes(
            string path,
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
                return false;
            }
        }

        private static bool HasReparsePointInChain(string path)
        {
            string current = path;
            try
            {
                while (!string.IsNullOrEmpty(current))
                {
                    FileAttributes attributes;
                    if (TryGetAttributes(current, out attributes)
                        && (attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }

                    DirectoryInfo parent = Directory.GetParent(current);
                    if (parent == null
                        || string.Equals(
                            parent.FullName,
                            current,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    current = parent.FullName;
                }
                return false;
            }
            catch (Exception)
            {
                // 无法证明路径安全时按不安全处理。
                return true;
            }
        }

        private static bool IsOverlapping(string left, string right)
        {
            return IsSameOrInside(left, right) || IsSameOrInside(right, left);
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
                return false;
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

        private static bool PathExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return File.Exists(path) || Directory.Exists(path);
        }

        private static byte[] ReadBounded(Stream stream, int maxBytes)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length > maxBytes - read)
                        throw new IOException("读取超过上限");
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) return false;
            return true;
        }

        private static void WriteNewFile(string path, byte[] bytes)
        {
            using (var stream = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private sealed class SwitchPaths
        {
            public string SteamRoot;
            public string DataRoot;
            public string BackupRoot;
            public string SourcePath;
            public string TargetPath;
        }

        private sealed class SwitchContext
        {
            public SwitchPreset Preset;
            public SwitchPaths Paths;
            public byte[] SourceBytes;
            public string SourceSha256;
            public string TransactionId;
            public string SnapshotId;
            public SwitchTransaction Transaction;
        }
    }
}
