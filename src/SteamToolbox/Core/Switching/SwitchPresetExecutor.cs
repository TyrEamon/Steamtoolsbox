using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Steam;
using SteamToolbox.Core.Write;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 三预设的模拟执行器。与只移动 K1 的受限切片不同，本执行器按
    /// <see cref="SwitchOperationPlanner"/> 的逐文件动作执行，并在同一个事务里
    /// 完成 快照 → 逐步骤写入 → 逐步骤校验 → 失败回滚。
    ///
    /// 硬约束：
    /// 1. 真实模式在读取任何文件之前拒绝（simulation 必须是第一个判断）。
    /// 2. 解析（含 manifest 白名单）在写入之前完成，避免步骤之间互相影响判断。
    /// 3. 每个动作都必须是「源存在、目标不存在、路径无重解析点」。
    /// 4. 任何一步失败都按逆序回滚；回滚也失败则 SAFE_HALT。
    /// 5. config.vdf 的结构化清理/恢复尚未实现，计划里以「跳过」记录，不写该文件。
    /// </summary>
    public static class SwitchPresetExecutor
    {
        public const int MaxFileBytes = 64 * 1024 * 1024;
        private const int BufferSize = 81920;
        private const string ParkRootRelative = @"config\_st_parked";

        public static SwitchExecutionResult Execute(
            SwitchPreset preset,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            string ostSourceRoot,
            bool simulation)
        {
            return Execute(preset, steamRoot, dataRoot, backupRoot, ostSourceRoot, simulation, null);
        }

        /// <summary>
        /// <paramref name="real"/> 非空即真实模式：不再要求模拟标记，改为要求根目录
        /// 确实是 Steam 安装（存在 steam.exe），并按 <see cref="SwitchRealOptions"/>
        /// 停止进程、处理 config.vdf、规整 lua、切换后启动对应程序。
        /// </summary>
        public static SwitchExecutionResult Execute(
            SwitchPreset preset,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            string ostSourceRoot,
            bool simulation,
            SwitchRealOptions real)
        {
            // 真实模式必须显式传入选项：没有选项就仍然拒绝，避免误触。
            if (!simulation && real == null)
            {
                return Fail(
                    SwitchExecutionStatus.RejectedRealMode,
                    "真实模式需要显式确认参数；未提供时拒绝执行");
            }

            string steam;
            string data;
            string backup;
            string reason;
            if (!SwitchOperationPlanner.TryNormalizeDirectory(steamRoot, out steam, out reason))
                return Fail(SwitchExecutionStatus.RejectedInvalidArgument, "Steam 根目录无效：" + reason);
            if (!SwitchOperationPlanner.TryNormalizeDirectory(dataRoot, out data, out reason))
                return Fail(SwitchExecutionStatus.RejectedInvalidArgument, "数据根目录无效：" + reason);
            if (!SwitchOperationPlanner.TryNormalizeDirectory(backupRoot, out backup, out reason))
                return Fail(SwitchExecutionStatus.RejectedInvalidArgument, "备份根目录无效：" + reason);

            if (!Directory.Exists(steam))
                return Fail(SwitchExecutionStatus.RejectedSourceMissing, "Steam 根目录不存在");
            string config = Path.Combine(steam, SwitchOperationPlanner.ConfigRelative);
            if (!Directory.Exists(config))
                return Fail(SwitchExecutionStatus.RejectedSourceMissing, "config 目录不存在");

            if (SwitchOperationPlanner.HasReparsePointInChain(steam)
                || SwitchOperationPlanner.HasReparsePointInChain(config)
                || SwitchOperationPlanner.HasReparsePointInChain(data)
                || SwitchOperationPlanner.HasReparsePointInChain(backup)
                || SwitchOperationPlanner.HasReparsePointInChain(Path.Combine(data, "txn")))
            {
                return Fail(
                    SwitchExecutionStatus.RejectedTargetUnsafe,
                    "Steam、config、数据根、事务目录或备份根路径包含重解析点");
            }

            if (SwitchOperationPlanner.IsOverlapping(steam, data)
                || SwitchOperationPlanner.IsOverlapping(steam, backup)
                || SwitchOperationPlanner.IsSameOrInside(data, backup))
            {
                return Fail(
                    SwitchExecutionStatus.RejectedPathOverlap,
                    "Steam 根、数据根和备份根未安全分离");
            }

            if (simulation)
            {
                if (!SimulationRootGuard.IsMarked(steam))
                {
                    return Fail(
                        SwitchExecutionStatus.RejectedSimulationRoot,
                        "模拟根缺少有效标记，或发现 steam.exe；拒绝切换");
                }
            }
            else
            {
                if (SimulationRootGuard.IsMarked(steam))
                {
                    return Fail(
                        SwitchExecutionStatus.RejectedSimulationRoot,
                        "该目录带模拟根标记；真实切换请指向真正的 Steam 目录");
                }

                if (!File.Exists(Path.Combine(steam, "steam.exe")))
                {
                    return Fail(
                        SwitchExecutionStatus.RejectedSourceMissing,
                        "该目录不是 Steam 安装目录（没有 steam.exe）；拒绝真实切换");
                }

                if (real.StopSteamFirst)
                {
                    string stopMessage = real.StopProbe != null
                        ? real.StopProbe()
                        : (SteamProcessControl.TryStop(3000, 2000, out string reported)
                            ? null
                            : reported);
                    if (!string.IsNullOrEmpty(stopMessage))
                    {
                        return Fail(
                            SwitchExecutionStatus.RejectedSourceInUse,
                            "Steam/SteamTools 仍在运行，未写入任何文件：" + stopMessage);
                    }
                }
                else
                {
                    string reasonRunning = real.RunningProbe != null
                        ? real.RunningProbe()
                        : string.Join("、", SteamProcessControl.RunningSummaries());
                    if (!string.IsNullOrEmpty(reasonRunning))
                    {
                        return Fail(
                            SwitchExecutionStatus.RejectedSourceInUse,
                            "Steam/SteamTools 仍在运行（" + reasonRunning
                                + "）；未勾选自动关闭，未写入任何文件");
                    }
                }
            }

            // 解析先于任何写入：manifest 白名单必须读到搬走之前的 lua。
            SwitchOperationPlan plan = SwitchOperationPlanner.Build(preset, steam, ostSourceRoot);
            if (plan.HasConflicts)
            {
                return Fail(
                    SwitchExecutionStatus.RejectedPlanConflict,
                    "计划存在阻断项，未写入任何文件：" + plan.Conflicts[0]);
            }

            List<PreparedOperation> prepared;
            List<SwitchOperation> identical;
            if (!TryPrepare(plan, steam, out prepared, out identical, out reason))
            {
                return Fail(
                    SwitchExecutionStatus.RejectedPlanConflict,
                    "执行前检查未通过，未写入任何文件：" + reason);
            }

            if (prepared.Count == 0)
            {
                return Fail(
                    SwitchExecutionStatus.NothingToDo,
                    identical.Count == 0
                        ? "计划没有可执行动作"
                        : "目标已是期望状态，无需写入");
            }

            string txnId = Guid.NewGuid().ToString("N");
            var transaction = new SwitchRunTransaction(data, txnId, preset, simulation);
            try
            {
                transaction.Create(plan, identical);
            }
            catch (Exception)
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入事务计划失败，目标未修改");
            }

            ConfigDirectorySnapshotRef snapshot;
            string snapshotMessage;
            if (!TryAppend(transaction, "snapshotting", "开始创建并校验 config 目录级快照"))
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入快照状态失败，目标未修改");
            }

            if (!TryTakeSnapshot(steam, backup, out snapshot, out snapshotMessage))
            {
                TryAppend(transaction, "snapshot_failed", "config 目录级快照失败，未执行任何动作");
                return Fail(
                    SwitchExecutionStatus.SnapshotFailed,
                    "config 目录级快照失败，目标未修改",
                    txnId,
                    transaction.DirectoryPath,
                    null,
                    plan.Skipped.Count);
            }

            if (!TryAppend(transaction, "snapshot_taken", "config 目录级快照已校验",
                "snapshotId", snapshot.SnapshotId))
            {
                return Fail(
                    SwitchExecutionStatus.TxnRecordFailed,
                    "写入快照记录失败，目标未修改",
                    txnId,
                    transaction.DirectoryPath,
                    snapshot.SnapshotId,
                    plan.Skipped.Count);
            }

            var applied = new List<PreparedOperation>();
            SwitchExecutionStatus failureStatus = SwitchExecutionStatus.MoveFailedRolledBack;
            string failureMessage = null;

            // 真实模式：大号在移动任何文件之前，先把小号配置存一份并摘掉假入库钥匙。
            if (!simulation && preset == SwitchPreset.Main)
            {
                string configMessage;
                if (!TryPrepareSmallConfig(steam, real, transaction, out configMessage))
                {
                    return Fail(
                        SwitchExecutionStatus.ConfigVdfFailed,
                        configMessage,
                        txnId,
                        transaction.DirectoryPath,
                        snapshot.SnapshotId,
                        plan.Skipped.Count);
                }
            }

            for (int i = 0; i < prepared.Count; i++)
            {
                PreparedOperation current = prepared[i];
                TryAppend(transaction, "step_start", Steps(current, prepared.Count));

                // 快照可能耗时；逐步复核源文件字节数，缩小竞争窗口。
                string currentSha;
                long currentLength;
                if (!TryHashFile(current.SourceFull, out currentSha, out currentLength, out reason))
                {
                    failureStatus = SwitchExecutionStatus.RejectedSourceChanged;
                    failureMessage = "第 " + (i + 1) + " 步源文件在快照后不可读或被占用";
                    break;
                }
                if (currentLength != current.Length
                    || !string.Equals(currentSha, current.Sha256, StringComparison.Ordinal))
                {
                    failureStatus = SwitchExecutionStatus.RejectedSourceChanged;
                    failureMessage = "第 " + (i + 1) + " 步源文件在快照后发生变化";
                    break;
                }

                if (!TryEnsureParent(current.TargetFull, out reason))
                {
                    failureStatus = SwitchExecutionStatus.RejectedTargetUnsafe;
                    failureMessage = "第 " + (i + 1) + " 步目标父目录不可安全使用：" + reason;
                    break;
                }

                bool targetPresent = File.Exists(current.TargetFull)
                    || Directory.Exists(current.TargetFull);

                // 目标已持有同样字节的移动动作：只删源；目标在快照后消失时退回正常搬运。
                bool dropSourceOnly = current.SourceRedundant && targetPresent
                    && !Directory.Exists(current.TargetFull);
                if (current.SourceRedundant && !targetPresent)
                    current.SourceRedundant = false;

                if (targetPresent && !dropSourceOnly
                    && (!current.ReplaceExisting || Directory.Exists(current.TargetFull)))
                {
                    failureStatus = SwitchExecutionStatus.RejectedTargetChanged;
                    failureMessage = "第 " + (i + 1) + " 步目标在快照后出现，拒绝覆盖";
                    break;
                }

                try
                {
                    if (dropSourceOnly)
                    {
                        string targetSha;
                        long targetLength;
                        if (!TryHashFile(current.TargetFull, out targetSha, out targetLength, out reason)
                            || targetLength != current.Length
                            || !string.Equals(targetSha, current.Sha256, StringComparison.Ordinal))
                        {
                            throw new IOException("目标内容与源不一致");
                        }
                        File.Delete(current.SourceFull);
                    }
                    else if (current.ReplaceExisting)
                    {
                        // 旧目标保全进事务目录：失败回滚时原样还原，成功后留证。
                        current.PreservedPath = Path.Combine(
                            transaction.DirectoryPath,
                            "replaced-" + i + "-" + Path.GetFileName(current.TargetFull));
                        if (File.Exists(current.PreservedPath)) File.Delete(current.PreservedPath);

                        if (current.Operation.Kind == SwitchOpKind.Move)
                        {
                            try
                            {
                                File.Replace(
                                    current.SourceFull, current.TargetFull, current.PreservedPath);
                            }
                            catch (Exception)
                            {
                                // 跨卷或文件系统不支持 Replace 时退回「保全 → 删除 → 移动」。
                                File.Copy(current.TargetFull, current.PreservedPath, true);
                                File.Delete(current.TargetFull);
                                File.Move(current.SourceFull, current.TargetFull);
                            }
                        }
                        else
                        {
                            File.Copy(current.TargetFull, current.PreservedPath, true);
                            File.Copy(current.SourceFull, current.TargetFull, true);
                        }
                    }
                    else if (current.Operation.Kind == SwitchOpKind.Move)
                    {
                        File.Move(current.SourceFull, current.TargetFull);
                    }
                    else
                    {
                        File.Copy(current.SourceFull, current.TargetFull, false);
                    }
                }
                catch (Exception)
                {
                    failureStatus = SwitchExecutionStatus.MoveFailedTargetUnchanged;
                    failureMessage = "第 " + (i + 1) + " 步写入失败：" + current.Operation.Text;
                    break;
                }

                applied.Add(current);

                if (current.ReplaceExisting)
                    TryAppend(transaction, "step_replaced",
                        Steps(current, prepared.Count), "preserved", current.PreservedPath);

                string afterSha;
                long afterLength;
                if (!TryHashFile(current.TargetFull, out afterSha, out afterLength, out reason)
                    || afterLength != current.Length
                    || !string.Equals(afterSha, current.Sha256, StringComparison.Ordinal))
                {
                    failureStatus = SwitchExecutionStatus.VerificationFailedRolledBack;
                    failureMessage = "第 " + (i + 1) + " 步校验失败：目标哈希或字节数不符";
                    break;
                }

                if (current.Operation.Kind == SwitchOpKind.Move
                    && File.Exists(current.SourceFull))
                {
                    failureStatus = SwitchExecutionStatus.VerificationFailedRolledBack;
                    failureMessage = "第 " + (i + 1) + " 步校验失败：移动后源文件仍然存在";
                    break;
                }

                TryAppend(transaction, "step_done", Steps(current, prepared.Count),
                    "sha256", current.Sha256);
            }

            if (applied.Count != prepared.Count)
            {
                bool safeHalt;
                string rollbackMessage;
                Rollback(transaction, applied, out safeHalt, out rollbackMessage);
                if (safeHalt)
                {
                    return new SwitchExecutionResult(
                        SwitchExecutionStatus.RollbackFailedSafeHalt,
                        (failureMessage ?? "执行失败") + "；回滚未完成：" + rollbackMessage,
                        txnId,
                        transaction.DirectoryPath,
                        snapshot.SnapshotId,
                        null,
                        null,
                        true,
                        applied.Count,
                        plan.Skipped.Count);
                }

                TryAppend(transaction, "rolled_back", rollbackMessage);
                return new SwitchExecutionResult(
                    failureStatus,
                    (failureMessage ?? "执行失败") + "；已回滚 " + applied.Count + " 步",
                    txnId,
                    transaction.DirectoryPath,
                    snapshot.SnapshotId,
                    null,
                    null,
                    false,
                    applied.Count,
                    plan.Skipped.Count);
            }

            if (!TryAppend(transaction, "committed", "全部步骤已校验，事务提交"))
            {
                bool safeHalt;
                string rollbackMessage;
                Rollback(transaction, applied, out safeHalt, out rollbackMessage);
                if (safeHalt)
                {
                    return new SwitchExecutionResult(
                        SwitchExecutionStatus.RollbackFailedSafeHalt,
                        "提交记录失败；回滚未完成：" + rollbackMessage,
                        txnId,
                        transaction.DirectoryPath,
                        snapshot.SnapshotId,
                        null,
                        null,
                        true,
                        applied.Count,
                        plan.Skipped.Count);
                }
                return new SwitchExecutionResult(
                    SwitchExecutionStatus.CommitRecordFailedRolledBack,
                    "提交记录写入失败；已回滚 " + applied.Count + " 步",
                    txnId,
                    transaction.DirectoryPath,
                    snapshot.SnapshotId,
                    null,
                    null,
                    false,
                    applied.Count,
                    plan.Skipped.Count);
            }

            try
            {
                transaction.WriteChecksums();
            }
            catch (Exception)
            {
                // checksums 只影响审计完整性；文件已按计划写好，标记为非致命提示。
                TryAppend(transaction, "checksums_failed", "checksums.txt 写入失败");
            }

            string summary = "已执行 " + prepared.Count + " 个动作"
                + (plan.Skipped.Count == 0 ? string.Empty
                    : "；按计划跳过 " + plan.Skipped.Count + " 项");

            if (!simulation)
            {
                string postMessage;
                ApplyRealPostSteps(preset, steam, backup, real, transaction, out postMessage);
                if (!string.IsNullOrEmpty(postMessage))
                {
                    summary += "；" + postMessage;
                }
            }
            return new SwitchExecutionResult(
                SwitchExecutionStatus.Committed,
                summary,
                txnId,
                transaction.DirectoryPath,
                snapshot.SnapshotId,
                null,
                null,
                false,
                prepared.Count,
                plan.Skipped.Count);
        }

        /// <summary>
        /// 大号准备：保存小号配置快照 → 摘掉 config.vdf 里假入库的 depot 钥匙。
        /// 返回 false 时调用方按 ConfigVdfFailed 中止，此时还没有移动任何文件。
        /// </summary>
        private static bool TryPrepareSmallConfig(
            string steam,
            SwitchRealOptions real,
            SwitchRunTransaction transaction,
            out string message)
        {
            message = null;
            string configVdf = Path.Combine(steam, ConfigVdfScrubber.ConfigVdfRelative);
            string snapshot = Path.Combine(steam, ConfigVdfScrubber.SmallSnapshotRelative);
            if (!File.Exists(configVdf))
            {
                message = "config.vdf 不存在，未执行任何动作";
                return false;
            }

            string currentId = ConfigVdfScrubber.ReadAutoLoginSteamId(steam);
            bool isSmallOnline = !string.IsNullOrEmpty(real.SmallAccountId)
                && string.Equals(currentId, real.SmallAccountId, StringComparison.Ordinal);

            // 干净机器第一次切大号：还没有小号快照，而此刻在线的是大号。
            // 这时存下来的是大号配置，切回小号会带着大号的登录态——必须让用户先用小号登一次。
            if (!File.Exists(snapshot)
                && !isSmallOnline
                && !string.IsNullOrEmpty(currentId)
                && !string.IsNullOrEmpty(real.SmallAccountId))
            {
                message = "当前登录的不是小号（读到 " + currentId + "），且还没有小号配置快照；"
                    + "请先用小号登录一次 Steam，再执行“切换到大号”以保存快照。未写入任何文件";
                return false;
            }

            if (!File.Exists(snapshot) || isSmallOnline)
            {
                try
                {
                    string directory = Path.GetDirectoryName(snapshot);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                        Directory.CreateDirectory(directory);
                    File.Copy(configVdf, snapshot, true);
                    TryAppend(transaction, "small_snapshot_saved", "已保存小号配置快照",
                        "steamId", string.IsNullOrEmpty(currentId)
                            ? "autoLogin 未识别，按当前 config.vdf 存快照"
                            : currentId);
                }
                catch (Exception error)
                {
                    message = "保存小号配置快照失败，未执行任何动作：" + error.Message;
                    return false;
                }
            }
            else
            {
                TryAppend(transaction, "small_snapshot_kept",
                    "当前在线账号不是小号，保留原快照不覆盖");
            }

            string[] appIds = ConfigVdfScrubber.ReadFakeAppIds(steam);
            int blocks;
            int flats;
            string scrubReason;
            if (ConfigVdfScrubber.TryScrub(steam, appIds, out blocks, out flats, out scrubReason))
            {
                TryAppend(transaction, "config_scrubbed", "config.vdf 已摘除假入库钥匙",
                    "removed", blocks + " 区块 / " + flats + " 条");
            }
            else
            {
                TryAppend(transaction, "config_scrub_skipped",
                    scrubReason ?? "config.vdf 没有需要摘除的条目");
            }

            // 摘除后若文件被写空或丢失，用小号快照救回，避免留下不可用的配置。
            try
            {
                if ((!File.Exists(configVdf) || new FileInfo(configVdf).Length == 0)
                    && File.Exists(snapshot))
                {
                    File.Copy(snapshot, configVdf, true);
                    TryAppend(transaction, "config_restored_from_snapshot",
                        "config.vdf 被写空，已用小号快照复原");
                }
            }
            catch (Exception error)
            {
                TryAppend(transaction, "config_restore_failed", error.Message);
            }

            int traces = ConfigVdfScrubber.CountDepotTraces(steam, appIds);
            TryAppend(transaction, "config_trace_count", "当前 config.vdf 假入库痕迹 " + traces + " 处");
            return true;
        }

        /// <summary>
        /// 提交之后的收尾：小号恢复配置快照并规整 lua、大号复核痕迹、按选项启动程序。
        /// 这里失败不改回文件动作（文件已校验落位），只把结论写进消息与 journal。
        /// </summary>
        private static void ApplyRealPostSteps(
            SwitchPreset preset,
            string steam,
            string backup,
            SwitchRealOptions real,
            SwitchRunTransaction transaction,
            out string message)
        {
            var notes = new List<string>();

            if (preset == SwitchPreset.AltSt)
            {
                string snapshot = Path.Combine(steam, ConfigVdfScrubber.SmallSnapshotRelative);
                string configVdf = Path.Combine(steam, ConfigVdfScrubber.ConfigVdfRelative);
                if (File.Exists(snapshot))
                {
                    try
                    {
                        File.Copy(snapshot, configVdf, true);
                        notes.Add("已恢复小号配置快照");
                        TryAppend(transaction, "config_restored", "小号配置快照已恢复");
                    }
                    catch (Exception error)
                    {
                        notes.Add("恢复小号配置失败：" + error.Message);
                        TryAppend(transaction, "config_restore_failed", error.Message);
                    }
                }
                else
                {
                    notes.Add("没有小号配置快照，交给 SteamTools 启动时重建");
                }

                string luaDirectory = Path.Combine(
                    steam, SwitchOperationPlanner.ResolveStLuaRelative(steam));
                string luaMessage;
                int changed = LuaNormalizer.NormalizeForSteamTools(luaDirectory, out luaMessage);
                int bad = LuaNormalizer.CountNonCompliant(luaDirectory);
                notes.Add("lua 规整：" + (luaMessage ?? ("改 " + changed + " 份")));
                if (bad > 0) notes.Add("仍有 " + bad + " 份不合规");
                TryAppend(transaction, "lua_normalized", luaMessage ?? string.Empty);
            }
            else if (preset == SwitchPreset.Main)
            {
                string[] appIds = ConfigVdfScrubber.ReadFakeAppIds(steam);
                int traces = ConfigVdfScrubber.CountDepotTraces(steam, appIds);
                notes.Add("config.vdf 假入库痕迹 " + traces + " 处");
                TryAppend(transaction, "config_trace_count", "切换后痕迹 " + traces + " 处");
            }

            // 文件切干净了，Steam 仍会按 loginusers.vdf / AutoLoginUser 登进原来那个号，
            // 所以账号这一步必须跟在文件之后、启动之前。
            SelectLoginAccount(preset, steam, real, transaction, notes);

            if (real.LaunchAfterSwitch)
            {
                // 小号要的是 SteamTools.exe，和大号的 steam.exe 不是同一个程序；
                // 没配置时不要拿 steam.exe 顶替（会把小号直接登进官方 Steam）。
                string exe = preset == SwitchPreset.AltSt ? real.SteamToolsExe : real.SteamExe;
                if (string.IsNullOrWhiteSpace(exe) && preset != SwitchPreset.AltSt)
                    exe = Path.Combine(steam, "steam.exe");

                if (string.IsNullOrWhiteSpace(exe))
                {
                    notes.Add("未配置 SteamTools.exe 路径，文件已切好但没有启动程序");
                    TryAppend(transaction, "launch_skipped", "SteamTools.exe 路径为空");
                }
                else
                {
                    string launchMessage;
                    if (SteamProcessControl.TryLaunch(exe, out launchMessage))
                    {
                        notes.Add(launchMessage);
                        TryAppend(transaction, "launched", launchMessage);
                    }
                    else
                    {
                        notes.Add("启动未完成：" + launchMessage);
                        TryAppend(transaction, "launch_failed", launchMessage);
                    }
                }
            }

            message = notes.Count == 0 ? null : string.Join("；", notes);
        }

        /// <summary>
        /// 把 Steam 的自动登录指向本次模式该用的账号：大号 → BigAccountId，
        /// 小号（ST / OST）→ SmallAccountId。没配 id 时只提示，不改任何文件。
        /// </summary>
        private static void SelectLoginAccount(
            SwitchPreset preset,
            string steam,
            SwitchRealOptions real,
            SwitchRunTransaction transaction,
            List<string> notes)
        {
            bool toBig = preset == SwitchPreset.Main;
            string target = toBig ? real.BigAccountId : real.SmallAccountId;
            string which = toBig ? "大号" : "小号";

            if (string.IsNullOrWhiteSpace(target))
            {
                notes.Add("没有设置" + which + " SteamID64，Steam 可能仍自动登录原来的账号");
                TryAppend(transaction, "login_select_skipped", which + " SteamID64 为空");
                return;
            }

            string reason;
            if (real.LoginSelectProbe != null)
            {
                reason = real.LoginSelectProbe(steam, target);
            }
            else
            {
                SteamLoginAccount selected;
                string selectMessage;
                bool ok = LoginUsersFile.TrySelect(steam, target, DateTime.UtcNow, out selected, out selectMessage);
                reason = ok ? null : selectMessage;
            }

            if (string.IsNullOrEmpty(reason))
            {
                notes.Add("Steam 将自动登录" + which + " " + target.Trim());
                TryAppend(transaction, "login_selected", which + " " + target.Trim());
            }
            else
            {
                notes.Add("账号没有切成" + which + "：" + reason);
                TryAppend(transaction, "login_select_failed", reason);
            }
        }

        private static string Steps(PreparedOperation current, int total)        {
            return (current.Operation.Index + 1) + "/" + total + " "
                + current.Operation.Text;
        }

        private static bool TryPrepare(
            SwitchOperationPlan plan,
            string steamRoot,
            out List<PreparedOperation> prepared,
            out List<SwitchOperation> identical,
            out string reason)
        {
            prepared = new List<PreparedOperation>();
            identical = new List<SwitchOperation>();
            reason = null;

            for (int i = 0; i < plan.Operations.Count; i++)
            {
                SwitchOperation operation = plan.Operations[i];
                string sourceFull;
                if (!TryResolveSource(steamRoot, operation.SourceRelative, out sourceFull, out reason))
                {
                    return false;
                }

                string targetFull;
                if (!SwitchOperationPlanner.TryResolve(steamRoot, operation.TargetRelative, out targetFull))
                {
                    reason = "目标路径越界：" + operation.TargetRelative;
                    return false;
                }

                if (SwitchOperationPlanner.HasReparsePointInChain(sourceFull)
                    || SwitchOperationPlanner.HasReparsePointInChain(targetFull))
                {
                    reason = "路径包含重解析点：" + operation.Text;
                    return false;
                }

                if (!File.Exists(sourceFull))
                {
                    if (operation.Required)
                    {
                        reason = "必需源文件不存在：" + operation.SourceRelative;
                        return false;
                    }
                    // 非必需动作在解析阶段已按存在性过滤；走到这里按跳过处理。
                    continue;
                }

                FileAttributes attributes;
                if (!SwitchOperationPlanner.TryGetAttributes(sourceFull, out attributes))
                {
                    reason = "源文件不可读：" + operation.SourceRelative;
                    return false;
                }
                if ((attributes & FileAttributes.Directory) != 0
                    || (attributes & FileAttributes.ReparsePoint) != 0
                    || (attributes & FileAttributes.ReadOnly) != 0)
                {
                    reason = "源不是可移动的普通文件：" + operation.SourceRelative;
                    return false;
                }

                string sha;
                long length;
                if (!TryHashFile(sourceFull, out sha, out length, out reason))
                {
                    return false;
                }

                if (File.Exists(targetFull) || Directory.Exists(targetFull))
                {
                    string existingSha;
                    long existingLength;
                    if (File.Exists(targetFull)
                        && TryHashFile(targetFull, out existingSha, out existingLength, out reason)
                        && existingLength == length
                        && string.Equals(existingSha, sha, StringComparison.Ordinal))
                    {
                        if (operation.Kind == SwitchOpKind.Copy)
                        {
                            // 复制动作：目标已经是期望内容，既不报错也不重复写。
                            identical.Add(operation);
                            continue;
                        }

                        // 移动动作：目标里已有同样字节，但源还在原地——语义上没切过去。
                        // 只把源删掉，目标保持不动（不能靠“已到位”混过去）。
                        var redundant = new PreparedOperation(
                            operation, sourceFull, targetFull, sha, length);
                        redundant.SourceRedundant = true;
                        prepared.Add(redundant);
                        continue;
                    }

                    // 搬进暂存区时绝不覆盖已有内容（暂存区是唯一副本）；
                    // 从暂存区搬出来时允许覆盖，但旧目标先保全进事务目录。
                    if (Directory.Exists(targetFull) || IsParkedTarget(operation.TargetRelative))
                    {
                        reason = "目标已存在且内容不同：" + operation.TargetRelative;
                        return false;
                    }

                    var replace = new PreparedOperation(
                        operation, sourceFull, targetFull, sha, length);
                    replace.ReplaceExisting = true;
                    prepared.Add(replace);
                    continue;
                }

                prepared.Add(new PreparedOperation(operation, sourceFull, targetFull, sha, length));
            }

            return true;
        }

        private static bool IsParkedTarget(string targetRelative)
        {
            return targetRelative != null
                && (string.Equals(targetRelative, ParkRootRelative, StringComparison.OrdinalIgnoreCase)
                    || targetRelative.StartsWith(
                        ParkRootRelative + "\\", StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryResolveSource(
            string steamRoot,
            string sourceRelative,
            out string full,
            out string reason)
        {
            full = null;
            reason = null;
            if (sourceRelative != null
                && sourceRelative.StartsWith(
                    SwitchOperationPlanner.ExternalPrefix, StringComparison.Ordinal))
            {
                string external = sourceRelative.Substring(
                    SwitchOperationPlanner.ExternalPrefix.Length);
                if (!Path.IsPathRooted(external))
                {
                    reason = "外部源不是绝对路径";
                    return false;
                }
                full = Path.GetFullPath(external);
                return true;
            }

            if (!SwitchOperationPlanner.TryResolve(steamRoot, sourceRelative, out full))
            {
                reason = "源路径越界：" + sourceRelative;
                return false;
            }
            return true;
        }

        private static bool TryEnsureParent(string targetFull, out string reason)
        {
            reason = null;
            string parent = Path.GetDirectoryName(targetFull);
            if (string.IsNullOrEmpty(parent))
            {
                reason = "目标父目录无效";
                return false;
            }

            try
            {
                if (Directory.Exists(parent))
                {
                    FileAttributes attributes;
                    if (SwitchOperationPlanner.TryGetAttributes(parent, out attributes)
                        && (attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        reason = "目标父目录是重解析点";
                        return false;
                    }
                    return true;
                }
                if (File.Exists(parent))
                {
                    reason = "目标父路径不是目录";
                    return false;
                }
                Directory.CreateDirectory(parent);
                return true;
            }
            catch (Exception)
            {
                reason = "目标父目录创建失败";
                return false;
            }
        }

        private static void Rollback(
            SwitchRunTransaction transaction,
            List<PreparedOperation> applied,
            out bool safeHalt,
            out string message)
        {
            safeHalt = false;
            message = "已回滚 " + applied.Count + " 步";
            if (applied.Count == 0)
            {
                message = "没有需要回滚的动作";
                return;
            }

            TryAppend(transaction, "rolling_back", "开始按逆序回滚 " + applied.Count + " 步");
            for (int i = applied.Count - 1; i >= 0; i--)
            {
                PreparedOperation current = applied[i];
                try
                {
                    if (current.SourceRedundant)
                    {
                        // 这步只删了源、目标保持不动，回滚就把源按目标字节放回去。
                        if (File.Exists(current.SourceFull))
                            throw new IOException("回滚目标已存在");
                        File.Copy(current.TargetFull, current.SourceFull, false);
                        string restoredSha;
                        long restoredLength;
                        if (!TryHashFile(current.SourceFull, out restoredSha, out restoredLength, out string _)
                            || restoredLength != current.Length
                            || !string.Equals(restoredSha, current.Sha256, StringComparison.Ordinal))
                        {
                            throw new IOException("回滚后哈希不符");
                        }
                    }
                    else if (current.Operation.Kind == SwitchOpKind.Move)
                    {
                        if (File.Exists(current.SourceFull))
                            throw new IOException("回滚目标已存在");
                        File.Move(current.TargetFull, current.SourceFull);
                        string sha;
                        long length;
                        if (!TryHashFile(current.SourceFull, out sha, out length, out string _)
                            || length != current.Length
                            || !string.Equals(sha, current.Sha256, StringComparison.Ordinal))
                        {
                            throw new IOException("回滚后哈希不符");
                        }
                    }
                    else
                    {
                        // 复制类动作的回滚不删除用户文件，只把新建的副本挪进事务目录留证。
                        string stash = Path.Combine(
                            transaction.DirectoryPath,
                            "rollback-" + current.Operation.Index + "-"
                                + Path.GetFileName(current.TargetFull));
                        if (File.Exists(stash)) File.Delete(stash);
                        File.Move(current.TargetFull, stash);
                    }

                    // 覆盖过已有目标：从事务目录把旧内容原样放回。
                    if (current.ReplaceExisting
                        && !string.IsNullOrEmpty(current.PreservedPath)
                        && File.Exists(current.PreservedPath))
                    {
                        File.Copy(current.PreservedPath, current.TargetFull, true);
                    }
                    TryAppend(transaction, "rollback_step", "已回滚：" + current.Operation.Text);
                }
                catch (Exception)
                {
                    safeHalt = true;
                    message = "回滚在第 " + (current.Operation.Index + 1) + " 步失败："
                        + current.Operation.Text;
                    TryAppend(transaction, "rollback_failed", message);
                    return;
                }
            }
        }

        private static bool TryTakeSnapshot(
            string steamRoot,
            string backupRoot,
            out ConfigDirectorySnapshotRef snapshot,
            out string message)
        {
            snapshot = null;
            message = null;
            try
            {
                snapshot = ConfigDirectorySnapshotStore.Take(steamRoot, backupRoot);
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

        private static bool TryAppend(
            SwitchRunTransaction transaction,
            string state,
            string detail)
        {
            return TryAppend(transaction, state, detail, null, null);
        }

        private static bool TryAppend(
            SwitchRunTransaction transaction,
            string state,
            string detail,
            string key,
            string value)
        {
            try
            {
                transaction.Append(state, detail, key, value);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool TryHashFile(
            string path,
            out string sha256,
            out long length,
            out string reason)
        {
            sha256 = null;
            length = 0;
            reason = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    reason = "文件不存在";
                    return false;
                }
                if (info.Length > MaxFileBytes)
                {
                    reason = "文件超过上限";
                    return false;
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(stream);
                    length = stream.Length;
                    var text = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++)
                        text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                    sha256 = text.ToString();
                }
                return true;
            }
            catch (Exception)
            {
                reason = "文件不可读";
                return false;
            }
        }

        private static SwitchExecutionResult Fail(SwitchExecutionStatus status, string message)
        {
            return new SwitchExecutionResult(status, message, null, null, null, null, null, false, 0, 0);
        }

        private static SwitchExecutionResult Fail(
            SwitchExecutionStatus status,
            string message,
            string transactionId,
            string transactionDirectory,
            string snapshotId,
            int skipped)
        {
            return new SwitchExecutionResult(
                status, message, transactionId, transactionDirectory, snapshotId,
                null, null, false, 0, skipped);
        }

        private sealed class PreparedOperation
        {
            internal PreparedOperation(
                SwitchOperation operation,
                string sourceFull,
                string targetFull,
                string sha256,
                long length)
            {
                Operation = operation;
                SourceFull = sourceFull;
                TargetFull = targetFull;
                Sha256 = sha256;
                Length = length;
            }

            internal SwitchOperation Operation { get; private set; }

            internal string SourceFull { get; private set; }

            internal string TargetFull { get; private set; }

            internal string Sha256 { get; private set; }

            internal long Length { get; private set; }

            /// <summary>目标已存在且内容不同，需要先把它保全进事务目录再覆盖。</summary>
            internal bool ReplaceExisting { get; set; }

            /// <summary>
            /// 目标是移动动作，且目标里已经有一份同样字节的文件。
            /// 这种情况不能算“已完成”——源还在就等于没切（例如 OST 的 DLL 还挂在 bin 里）：
            /// 只删源，目标保持不动。
            /// </summary>
            internal bool SourceRedundant { get; set; }

            /// <summary>被覆盖目标在事务目录里的保全路径（执行时写入）。</summary>
            internal string PreservedPath { get; set; }
        }
    }

    /// <summary>
    /// 三预设执行的事务记录。与 K1 切片共用 data\txn 目录与 journal 约定，
    /// 但计划内容是多步骤动作表，因此使用独立 schema。
    /// </summary>
    internal sealed class SwitchRunTransaction
    {
        public const string Schema = "steamtoolbox-switch-run/1";
        public const string PlanFileName = "plan.json";
        public const string JournalFileName = "journal.jsonl";
        public const string ChecksumsFileName = "checksums.txt";

        private readonly string _directory;
        private readonly string _planPath;
        private readonly string _journalPath;
        private readonly string _checksumsPath;
        private readonly Dictionary<string, object> _plan;

        internal SwitchRunTransaction(string dataRoot, string txnId, SwitchPreset preset, bool simulation)
        {
            _directory = Path.Combine(Path.Combine(dataRoot, "txn"), txnId);
            _planPath = Path.Combine(_directory, PlanFileName);
            _journalPath = Path.Combine(_directory, JournalFileName);
            _checksumsPath = Path.Combine(_directory, ChecksumsFileName);

            _plan = new Dictionary<string, object>(StringComparer.Ordinal);
            _plan["schema"] = Schema;
            _plan["txnId"] = txnId;
            _plan["preset"] = preset.ToString();
            _plan["simulation"] = simulation;
            _plan["createdUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        internal string DirectoryPath { get { return _directory; } }

        internal string JournalPath { get { return _journalPath; } }

        internal void Create(
            SwitchOperationPlan plan,
            IList<SwitchOperation> identical)
        {
            var steps = new List<object>();
            for (int i = 0; i < plan.Operations.Count; i++)
            {
                SwitchOperation operation = plan.Operations[i];
                var step = new Dictionary<string, object>(StringComparer.Ordinal);
                step["index"] = operation.Index;
                step["area"] = operation.Area.ToString();
                step["kind"] = operation.Kind.ToString();
                step["source"] = operation.SourceRelative;
                step["target"] = operation.TargetRelative;
                step["required"] = operation.Required;
                steps.Add(step);
            }
            _plan["steps"] = steps;

            var skipped = new List<object>();
            for (int i = 0; i < plan.Skipped.Count; i++)
            {
                var entry = new Dictionary<string, object>(StringComparer.Ordinal);
                entry["area"] = plan.Skipped[i].Area;
                entry["reason"] = plan.Skipped[i].Reason;
                skipped.Add(entry);
            }
            _plan["skipped"] = skipped;

            var same = new List<object>();
            for (int i = 0; i < identical.Count; i++)
            {
                same.Add(identical[i].TargetRelative);
            }
            _plan["alreadyDesired"] = same;

            try
            {
                if (Directory.Exists(_directory))
                    throw new SwitchTransactionException("切换事务目录已存在");
                Directory.CreateDirectory(_directory);
                WriteNewFile(_planPath, Serialize(_plan));
            }
            catch (SwitchTransactionException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new SwitchTransactionException("切换事务计划写入失败");
            }

            Append("planned", "事务计划已落盘");
        }

        internal void Append(string state, string detail)
        {
            Append(state, detail, null, null);
        }

        internal void Append(string state, string detail, string extraKey, string extraValue)
        {
            var entry = new Dictionary<string, object>(StringComparer.Ordinal);
            entry["tsUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            entry["state"] = state;
            entry["detail"] = detail;
            if (!string.IsNullOrEmpty(extraKey)) entry[extraKey] = extraValue;

            byte[] json = Serialize(entry);
            byte[] newline = Encoding.UTF8.GetBytes(Environment.NewLine);
            try
            {
                using (var stream = new FileStream(
                    _journalPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    stream.Write(json, 0, json.Length);
                    stream.Write(newline, 0, newline.Length);
                    stream.Flush(true);
                }
            }
            catch (Exception)
            {
                throw new SwitchTransactionException("切换事务 journal 写入失败");
            }
        }

        internal void WriteChecksums()
        {
            string planSha = Sha256(File.ReadAllBytes(_planPath));
            string journalSha = Sha256(File.ReadAllBytes(_journalPath));
            string text = PlanFileName + " " + planSha + "\n"
                + JournalFileName + " " + journalSha + "\n";
            WriteNewFile(_checksumsPath, new UTF8Encoding(false).GetBytes(text));
        }

        private static byte[] Serialize(IDictionary<string, object> value)
        {
            try
            {
                return new UTF8Encoding(false).GetBytes(
                    new JavaScriptSerializer().Serialize(value));
            }
            catch (Exception)
            {
                throw new SwitchTransactionException("切换事务 JSON 生成失败");
            }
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
    }
}
