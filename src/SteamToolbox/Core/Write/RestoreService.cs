using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Diag;

namespace SteamToolbox.Core.Write
{
    /// <summary>
    /// 单文件恢复事务核心。入口只接受 BackupStore 签发的 BackupRef；没有
    /// “从报告/任意路径恢复”的重载。调用方必须显式调用 Restore，本类不自动运行。
    /// 入口还要求显式 simulation=true；simulation=false 在任何读取或写入前拒绝。
    ///
    /// 顺序：再次 Verify → 路径分离/目标/空间/占用预检 → pre-restore Snapshot.Take
    /// → txn 计划 → 同卷 staging + 哈希 → File.Replace(staging,target,orig)
    /// → 目标哈希/VDF 校验 → txn committed。任何在 Replace 后的失败都从 orig 回滚；
    /// 回滚失败只进入 SAFE_HALT，不猜测修复。
    /// </summary>
    public static class RestoreService
    {
        public const string PlanFileName = "plan.json";
        public const string JournalFileName = "journal.jsonl";
        public const string ChecksumsFileName = "checksums.txt";

        private const int BufferSize = 81920;

        public static RestoreResult Restore(
            BackupRef reference,
            string steamRoot,
            string dataRoot,
            bool simulation)
        {
            // 必须最先判断：不读取 reference，不访问路径，不创建日志/事务/快照。
            if (!simulation)
            {
                return new RestoreResult(
                    RestoreStatus.RejectedRealMode,
                    "真实恢复模式未启用，拒绝读取或写入",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    false);
            }

            if (!SimulationRootGuard.IsMarked(steamRoot))
                return Fail(
                    RestoreStatus.RejectedSimulationRoot,
                    "模拟根缺少有效标记，或发现 steam.exe；拒绝恢复");

            if (reference == null)
                return Fail(RestoreStatus.RejectedInvalidArgument, "备份引用为空");

            BackupRef verified;
            try
            {
                // 强制再次校验：不信任调用方持有的旧引用状态。
                verified = BackupStore.Verify(reference);
            }
            catch (BackupException)
            {
                return Fail(RestoreStatus.RejectedSource, "备份校验失败，拒绝作为恢复来源");
            }
            catch (Exception)
            {
                return Fail(RestoreStatus.RejectedSource, "备份校验失败，拒绝作为恢复来源");
            }
            if (verified == null)
            {
                return Fail(
                    RestoreStatus.RejectedSource,
                    "备份校验未返回有效引用，拒绝作为恢复来源");
            }

            RestorePaths paths;
            string pathMessage;
            RestoreStatus pathStatus = PreparePaths(
                verified, steamRoot, dataRoot, out paths, out pathMessage);
            if (pathStatus != RestoreStatus.Restored)
                return Fail(pathStatus, pathMessage);

            byte[] beforeBytes;
            string beforeSha;
            string targetMessage;
            RestoreStatus targetStatus;
            if (!TryReadTarget(
                paths.TargetPath,
                out beforeBytes,
                out beforeSha,
                out targetStatus,
                out targetMessage))
            {
                return Fail(targetStatus, targetMessage);
            }

            long largestBytes = Math.Max(
                beforeBytes.LongLength, verified.PayloadBytes);
            long requiredBytes;
            if (verified.PayloadBytes <= 0
                || largestBytes <= 0
                || largestBytes > long.MaxValue / 2)
            {
                return Fail(
                    RestoreStatus.RejectedSource,
                    "备份或目标字节数无效，拒绝作为恢复来源");
            }
            requiredBytes = largestBytes * 2;

            RestoreStatus spaceStatus;
            string spaceMessage;
            if (!CheckSpace(paths.SteamRoot, requiredBytes, out spaceStatus, out spaceMessage))
                return Fail(spaceStatus, spaceMessage);
            if (!CheckSpace(paths.BackupRoot, requiredBytes, out spaceStatus, out spaceMessage))
                return Fail(spaceStatus, spaceMessage);
            if (!CheckSpace(paths.DataRoot, requiredBytes, out spaceStatus, out spaceMessage))
                return Fail(spaceStatus, spaceMessage);

            RestoreStatus lockStatus;
            string lockMessage;
            if (!ProbeExclusive(paths.TargetPath, out lockStatus, out lockMessage))
                return Fail(lockStatus, lockMessage);

            byte[] payload;
            string payloadMessage;
            if (!TryReadPayload(verified, out payload, out payloadMessage))
                return Fail(RestoreStatus.RejectedSource, payloadMessage);

            BackupRef preRestore;
            try
            {
                preRestore = BackupStore.Take(
                    paths.SteamRoot,
                    paths.BackupRoot,
                    verified.ObjectName);
                if (preRestore == null)
                    throw new BackupException(
                        BackupFailureKind.BackupWriteFailed,
                        "pre-restore 快照未签发");
                // Take 已做落盘校验；再 Verify 一次，防止返回后文件被替换。
                preRestore = BackupStore.Verify(preRestore);
                if (preRestore == null)
                    throw new BackupException(
                        BackupFailureKind.BackupWriteFailed,
                        "pre-restore 快照校验未返回有效引用");
            }
            catch (Exception)
            {
                return Fail(
                    RestoreStatus.SnapshotFailed,
                    "创建 pre-restore 快照失败，目标未修改");
            }

            string txnId = Guid.NewGuid().ToString("N");
            string stagingPath = paths.TargetPath + ".staging-" + txnId;
            string originalPath = paths.TargetPath + ".orig-" + txnId;
            if (File.Exists(stagingPath) || File.Exists(originalPath))
            {
                return Fail(
                    RestoreStatus.RejectedTargetUnsafe,
                    "临时恢复路径已存在，拒绝覆盖");
            }

            var context = new RestoreContext
            {
                Paths = paths,
                BeforeBytes = beforeBytes,
                BeforeSha256 = beforeSha,
                TransactionId = txnId,
                StagingPath = stagingPath,
                OriginalPath = originalPath,
                PreRestoreSnapshotId = preRestore.SnapshotId
            };

            try
            {
                context.Transaction = new RestoreTransaction(
                    paths.DataRoot,
                    txnId,
                    verified.ObjectName,
                    paths.TargetPath,
                    stagingPath,
                    originalPath,
                    verified.SnapshotId,
                    verified.PayloadSha256,
                    verified.PayloadBytes,
                    beforeSha,
                    beforeBytes.LongLength,
                    preRestore.SnapshotId);
                context.Transaction.Create();
                context.Transaction.Append(
                    "snapshot_taken",
                    "pre-restore 快照已校验：" + preRestore.SnapshotId);
            }
            catch (Exception)
            {
                return Fail(
                    RestoreStatus.TxnRecordFailed,
                    "写入事务计划失败，目标未修改",
                    context);
            }

            string stagingSha;
            try
            {
                WriteStaging(
                    stagingPath,
                    payload,
                    verified.PayloadSha256,
                    out stagingSha);
                context.Transaction.Append(
                    "staging_written",
                    "staging 哈希已校验",
                    "stagingSha256",
                    stagingSha);
            }
            catch (Exception)
            {
                TryDeleteFile(stagingPath);
                TryAppend(context.Transaction, "staging_failed", "staging 写入或哈希校验失败");
                return Fail(
                    RestoreStatus.StagingFailed,
                    "staging 写入或哈希校验失败，目标未修改",
                    context);
            }

            // 防止预检后 target 被外部改写。目标未由本服务修改。
            if (!TargetEquals(
                paths.TargetPath, beforeBytes, beforeSha))
            {
                TryDeleteFile(stagingPath);
                TryAppend(
                    context.Transaction,
                    "target_changed",
                    "预检后目标发生变化，未执行 Replace");
                return Fail(
                    RestoreStatus.RejectedTargetChanged,
                    "预检后目标发生变化，目标未由本次操作修改",
                    context);
            }

            try
            {
                File.Replace(stagingPath, paths.TargetPath, originalPath, true);
            }
            catch (Exception)
            {
                return HandleReplaceFailure(
                    context,
                    "File.Replace 失败，目标未修改");
            }

            try
            {
                context.Transaction.Append("replaced", "File.Replace 已完成");
            }
            catch (Exception)
            {
                return RollbackAfterReplace(
                    context,
                    RestoreStatus.CommitRecordFailedRolledBack,
                    "替换后事务记录失败");
            }

            string actualSha;
            string verifyMessage;
            if (!TryVerifyTarget(
                paths.TargetPath,
                payload,
                out actualSha,
                out verifyMessage))
            {
                return RollbackAfterReplace(
                    context,
                    RestoreStatus.VerificationFailedRolledBack,
                    verifyMessage);
            }

            if (!ValidateVdf(payload))
            {
                return RollbackAfterReplace(
                    context,
                    RestoreStatus.VerificationFailedRolledBack,
                    "恢复结果不是有效 VDF，已拒绝提交");
            }

            try
            {
                context.Transaction.Append(
                    "verified",
                    "目标哈希与 VDF 校验通过",
                    "targetAfterSha256",
                    actualSha);
            }
            catch (Exception)
            {
                return RollbackAfterReplace(
                    context,
                    RestoreStatus.CommitRecordFailedRolledBack,
                    "验证后事务记录失败");
            }

            try
            {
                context.Transaction.Append("committed", "事务已提交");
                context.Transaction.WriteChecksums();
            }
            catch (Exception)
            {
                return RollbackAfterReplace(
                    context,
                    RestoreStatus.CommitRecordFailedRolledBack,
                    "事务提交记录失败，已拒绝保留新目标");
            }

            WriteSummary(
                paths.DataRoot,
                verified.ObjectName,
                txnId,
                preRestore.SnapshotId,
                RestoreStatus.Restored);
            return new RestoreResult(
                RestoreStatus.Restored,
                "恢复成功",
                txnId,
                context.Transaction.DirectoryPath,
                preRestore.SnapshotId,
                paths.TargetPath,
                stagingPath,
                originalPath,
                false);
        }

        private static RestoreStatus PreparePaths(
            BackupRef reference,
            string steamRoot,
            string dataRoot,
            out RestorePaths paths,
            out string message)
        {
            paths = null;
            message = null;

            string steam;
            string data;
            string backup;
            string reason;
            if (!TryNormalizeDirectory(steamRoot, out steam, out reason))
            {
                message = "Steam 根目录无效：" + reason;
                return RestoreStatus.RejectedInvalidArgument;
            }
            if (!TryNormalizeDirectory(dataRoot, out data, out reason))
            {
                message = "数据根目录无效：" + reason;
                return RestoreStatus.RejectedInvalidArgument;
            }
            if (!TryNormalizeDirectory(reference.BackupRoot, out backup, out reason))
            {
                message = "备份根目录无效：" + reason;
                return RestoreStatus.RejectedInvalidArgument;
            }

            if (HasReparsePointInChain(steam))
            {
                message = "Steam 根路径包含重解析点";
                return RestoreStatus.RejectedTargetUnsafe;
            }
            if (HasReparsePointInChain(backup))
            {
                message = "备份根路径包含重解析点";
                return RestoreStatus.RejectedTargetUnsafe;
            }
            if (HasReparsePointInChain(data))
            {
                message = "数据根路径包含重解析点";
                return RestoreStatus.RejectedTargetUnsafe;
            }

            if (!Directory.Exists(steam))
            {
                message = "Steam 根目录不存在";
                return RestoreStatus.RejectedTargetMissing;
            }

            string configDirectory = Path.Combine(steam, "config");
            if (!Directory.Exists(configDirectory))
            {
                message = "config 目录不存在";
                return RestoreStatus.RejectedTargetMissing;
            }

            string target = Path.Combine(configDirectory, reference.ObjectName);
            if (!IsSameOrInside(target, steam)
                || string.Equals(target, configDirectory, StringComparison.OrdinalIgnoreCase))
            {
                message = "目标路径不在 Steam config 目录内";
                return RestoreStatus.RejectedPathOverlap;
            }

            if (IsOverlapping(steam, data)
                || IsOverlapping(steam, backup)
                // 默认备份根位于 dataRoot/backups，允许备份根包含于数据根；
                // 反过来 dataRoot 位于备份根内会把 txn 混入备份区，必须拒绝。
                || IsSameOrInside(data, backup)
                || IsOverlapping(target, backup)
                || IsOverlapping(target, data))
            {
                message = "目标与备份根或数据根未分离";
                return RestoreStatus.RejectedPathOverlap;
            }

            if (HasReparsePointInChain(target))
            {
                message = "目标路径包含重解析点";
                return RestoreStatus.RejectedTargetUnsafe;
            }

            paths = new RestorePaths
            {
                SteamRoot = steam,
                DataRoot = data,
                BackupRoot = backup,
                TargetPath = target
            };
            return RestoreStatus.Restored;
        }

        private static bool TryReadTarget(
            string target,
            out byte[] bytes,
            out string sha256,
            out RestoreStatus status,
            out string message)
        {
            bytes = null;
            sha256 = null;
            status = RestoreStatus.RejectedTargetUnsafe;
            message = "目标配置文件不可读";

            FileAttributes attributes;
            if (!TryGetAttributes(target, out attributes))
            {
                status = RestoreStatus.RejectedTargetMissing;
                message = "目标配置文件不存在";
                return false;
            }
            if ((attributes & FileAttributes.Directory) != 0
                || (attributes & FileAttributes.ReparsePoint) != 0)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "目标配置文件不是普通文件";
                return false;
            }
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "目标配置文件为只读";
                return false;
            }

            try
            {
                using (var stream = new FileStream(
                    target, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bytes = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
            }
            catch (FileNotFoundException)
            {
                status = RestoreStatus.RejectedTargetMissing;
                message = "目标配置文件不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                status = RestoreStatus.RejectedTargetMissing;
                message = "目标配置文件不存在";
                return false;
            }
            catch (IOException)
            {
                status = RestoreStatus.RejectedTargetInUse;
                message = "目标配置文件被占用或不可读";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "无权限读取目标配置文件";
                return false;
            }
            catch (Exception)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "目标配置文件读取失败";
                return false;
            }

            if (bytes.Length == 0)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "目标配置文件为空";
                return false;
            }

            sha256 = Sha256(bytes);
            status = RestoreStatus.Restored;
            return true;
        }

        private static bool ProbeExclusive(
            string target,
            out RestoreStatus status,
            out string message)
        {
            status = RestoreStatus.Restored;
            message = null;
            try
            {
                using (new FileStream(
                    target, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                }
                return true;
            }
            catch (FileNotFoundException)
            {
                status = RestoreStatus.RejectedTargetMissing;
                message = "目标配置文件不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                status = RestoreStatus.RejectedTargetMissing;
                message = "目标配置文件不存在";
                return false;
            }
            catch (IOException)
            {
                status = RestoreStatus.RejectedTargetInUse;
                message = "目标配置文件被占用，拒绝恢复";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "无权限占用检查目标配置文件";
                return false;
            }
            catch (Exception)
            {
                status = RestoreStatus.RejectedTargetUnsafe;
                message = "目标配置文件占用检查失败";
                return false;
            }
        }

        private static bool CheckSpace(
            string path,
            long requiredBytes,
            out RestoreStatus status,
            out string message)
        {
            status = RestoreStatus.Restored;
            message = null;

            StorageSpaceResult result;
            try
            {
                result = StorageSpaceProbe.ProbeS2(path);
            }
            catch (Exception)
            {
                status = RestoreStatus.RejectedSpaceUnknown;
                message = "无法读取磁盘可用空间，拒绝恢复";
                return false;
            }

            if (!result.FreeBytes.HasValue)
            {
                status = RestoreStatus.RejectedSpaceUnknown;
                message = "无法确认磁盘可用空间，拒绝恢复";
                return false;
            }
            if (result.FreeBytes.Value < requiredBytes)
            {
                status = RestoreStatus.RejectedInsufficientSpace;
                message = "磁盘空间不足：需要 "
                    + requiredBytes.ToString(CultureInfo.InvariantCulture)
                    + " 字节，可用 "
                    + result.FreeBytes.Value.ToString(CultureInfo.InvariantCulture)
                    + " 字节";
                return false;
            }
            return true;
        }

        private static bool TryReadPayload(
            BackupRef reference,
            out byte[] payload,
            out string message)
        {
            payload = null;
            message = "备份 payload 校验失败";
            try
            {
                if (HasReparsePointInChain(reference.SnapshotDirectory))
                {
                    message = "备份快照路径包含重解析点";
                    return false;
                }

                FileAttributes attributes;
                if (!TryGetAttributes(
                    Path.Combine(reference.SnapshotDirectory, BackupStore.PayloadFileName),
                    out attributes)
                    || (attributes & FileAttributes.Directory) != 0
                    || (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                using (var stream = new FileStream(
                    Path.Combine(reference.SnapshotDirectory, BackupStore.PayloadFileName),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read))
                {
                    payload = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
            }
            catch (Exception)
            {
                return false;
            }

            if (payload.LongLength != reference.PayloadBytes
                || !string.Equals(
                    Sha256(payload),
                    reference.PayloadSha256,
                    StringComparison.Ordinal))
            {
                message = "备份 payload 与已验证哈希不一致";
                payload = null;
                return false;
            }
            return true;
        }

        private static void WriteStaging(
            string stagingPath,
            byte[] payload,
            string expectedSha256,
            out string actualSha256)
        {
            actualSha256 = null;

            using (var stream = new FileStream(
                stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(true);
            }

            byte[] staged;
            using (var stream = new FileStream(
                stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                staged = ReadBounded(stream, BackupStore.MaxSourceBytes);
            }

            actualSha256 = Sha256(staged);
            if (staged.LongLength != payload.LongLength
                || !string.Equals(actualSha256, expectedSha256, StringComparison.Ordinal)
                || !BytesEqual(staged, payload))
            {
                throw new IOException("staging 哈希不一致");
            }
        }

        private static bool TryVerifyTarget(
            string target,
            byte[] expected,
            out string actualSha256,
            out string message)
        {
            actualSha256 = null;
            message = "恢复结果哈希或字节数不符";
            byte[] actual;
            try
            {
                using (var stream = new FileStream(
                    target, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    actual = ReadBounded(stream, BackupStore.MaxSourceBytes);
                }
            }
            catch (Exception)
            {
                message = "恢复结果不可读";
                return false;
            }

            actualSha256 = Sha256(actual);
            if (actual.LongLength != expected.LongLength
                || !string.Equals(
                    actualSha256,
                    Sha256(expected),
                    StringComparison.Ordinal)
                || !BytesEqual(actual, expected))
            {
                return false;
            }
            return true;
        }

        private static bool ValidateVdf(byte[] bytes)
        {
            try
            {
                string text = new UTF8Encoding(false, true).GetString(bytes);
                if (text.Length == 0) return false;
                VdfReadResult result = VdfParser.Parse(
                    new StringReader(text), text.Length);
                return result.Status == VdfReadStatus.Ok;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static RestoreResult HandleReplaceFailure(
            RestoreContext context,
            string message)
        {
            TryDeleteFile(context.StagingPath);

            if (TargetEquals(
                context.Paths.TargetPath,
                context.BeforeBytes,
                context.BeforeSha256))
            {
                TryAppend(context.Transaction, "replace_failed", "目标保持原内容");
                return Fail(
                    RestoreStatus.ReplaceFailed,
                    message,
                    context);
            }

            if (TryRollback(
                context.OriginalPath,
                context.Paths.TargetPath,
                context.BeforeBytes,
                context.BeforeSha256))
            {
                TryAppend(
                    context.Transaction,
                    "replace_failed_rolled_back",
                    "目标已从 orig 恢复");
                return Fail(
                    RestoreStatus.ReplaceFailed,
                    message + "；已从 orig 回滚",
                    context);
            }

            TryAppend(
                context.Transaction,
                "safe_halt",
                "Replace 失败且无法确认目标原内容");
            return Fail(
                RestoreStatus.RollbackFailedSafeHalt,
                message + "；无法确认目标原内容，SAFE_HALT",
                context,
                true);
        }

        private static RestoreResult RollbackAfterReplace(
            RestoreContext context,
            RestoreStatus failureStatus,
            string message)
        {
            TryAppend(context.Transaction, "rollback_started", message);
            if (TryRollback(
                context.OriginalPath,
                context.Paths.TargetPath,
                context.BeforeBytes,
                context.BeforeSha256))
            {
                TryAppend(context.Transaction, "rolled_back", "目标已恢复到操作前内容");
                return Fail(
                    failureStatus,
                    message + "；已从 orig 回滚",
                    context);
            }

            TryAppend(
                context.Transaction,
                "safe_halt",
                "回滚失败，必须保留 staging/orig/target 现场");
            return Fail(
                RestoreStatus.RollbackFailedSafeHalt,
                message + "；回滚失败，SAFE_HALT",
                context,
                true);
        }

        private static bool TryRollback(
            string originalPath,
            string targetPath,
            byte[] beforeBytes,
            string beforeSha256)
        {
            if (!File.Exists(originalPath)) return false;
            // 先确认 orig 确实是操作前内容，避免用错误文件覆盖 target。
            if (!TargetEquals(originalPath, beforeBytes, beforeSha256)) return false;

            try
            {
                if (File.Exists(targetPath))
                    File.Replace(originalPath, targetPath, null, true);
                else
                    File.Move(originalPath, targetPath);
                return TargetEquals(targetPath, beforeBytes, beforeSha256);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TargetEquals(
            string path,
            byte[] expectedBytes,
            string expectedSha256)
        {
            try
            {
                if (!TryGetAttributes(path, out FileAttributes attributes)) return false;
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
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception)
            {
            }
        }

        private static void TryAppend(
            RestoreTransaction transaction,
            string state,
            string detail)
        {
            TryAppend(transaction, state, detail, null, null);
        }

        private static void TryAppend(
            RestoreTransaction transaction,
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
            string dataRoot,
            string objectName,
            string txnId,
            string preRestoreSnapshotId,
            RestoreStatus status)
        {
            try
            {
                // 只写对象名/ID/状态，不写路径、账号名或 payload 内容。
                new OpLog(dataRoot).Write(
                    "restore",
                    "object", objectName,
                    "txn", txnId ?? string.Empty,
                    "snapshot", preRestoreSnapshotId ?? string.Empty,
                    "status", status.ToString());
            }
            catch (Exception)
            {
                // 普通日志失败不得改变恢复结果。
            }
        }

        private static RestoreResult Fail(
            RestoreStatus status,
            string message,
            RestoreContext context = null,
            bool safeHalt = false)
        {
            if (context != null)
            {
                WriteSummary(
                    context.Paths.DataRoot,
                    context.Paths.ObjectName,
                    context.TransactionId,
                    context.PreRestoreSnapshotId,
                    status);
            }
            return new RestoreResult(
                status,
                message,
                context == null ? null : context.TransactionId,
                context == null || context.Transaction == null
                    ? null
                    : context.Transaction.DirectoryPath,
                context == null ? null : context.PreRestoreSnapshotId,
                context == null ? null : context.Paths.TargetPath,
                context == null ? null : context.StagingPath,
                context == null ? null : context.OriginalPath,
                safeHalt);
        }

        private sealed class RestorePaths
        {
            public string SteamRoot;
            public string DataRoot;
            public string BackupRoot;
            public string TargetPath;
            public string ObjectName
            {
                get { return Path.GetFileName(TargetPath); }
            }
        }

        private sealed class RestoreContext
        {
            public RestorePaths Paths;
            public byte[] BeforeBytes;
            public string BeforeSha256;
            public string TransactionId;
            public string StagingPath;
            public string OriginalPath;
            public string PreRestoreSnapshotId;
            public RestoreTransaction Transaction;
        }
    }
}
