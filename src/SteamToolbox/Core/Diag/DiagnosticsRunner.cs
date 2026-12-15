using System;
using System.Collections.Generic;
using SteamToolbox.Core.State;

namespace SteamToolbox.Core.Diag
{
    /// <summary>一次诊断运行的 22 项结果，并保留 K3 配对态、C3/C6 计数、S2 空间与 S3 暂存数值。</summary>
    public sealed class DiagnosticsRun : List<CheckItem>
    {
        public readonly bool Full;
        public K3PairState K3PairState { get; internal set; }

        /// <summary>C3 的直接条目数；null 表示无法确定，0 是有效的已核实结果。</summary>
        public int? C3Count { get; internal set; }

        /// <summary>C6 的纯数字直接子目录数；null 表示无法确定或默认诊断未执行。</summary>
        public int? C6Count { get; internal set; }

        /// <summary>S2 的目标卷可用字节数；null 表示无法确定，0 是有效数值。</summary>
        public long? S2FreeBytes { get; internal set; }

        /// <summary>S3 的备份暂存区条目数；null 表示无法确定，0 是有效数值。</summary>
        public int? S3EntryCount { get; internal set; }

        /// <summary>S3 的备份暂存区占用字节数；null 表示无法确定，0 是有效数值。</summary>
        public long? S3TotalBytes { get; internal set; }

        /// <summary>A3 的最近历史登录时间（UTC）；null 表示无法确定。</summary>
        public DateTimeOffset? A3LatestUtc { get; internal set; }

        public DiagnosticsRun(bool full) : base(22)
        {
            Full = full;
            K3PairState = SteamToolbox.Core.Diag.K3PairState.Unknown;
            C3Count = null;
            C6Count = null;
            S2FreeBytes = null;
            S3EntryCount = null;
            S3TotalBytes = null;
            A3LatestUtc = null;
        }

        /// <summary>兼容显式访问列表的调用方；返回本次运行自己的列表。</summary>
        public List<CheckItem> Items
        {
            get { return this; }
        }
    }

    /// <summary>
    /// 诊断汇总层：按 DiagnosticCatalog 的 STATES 顺序生成 22 项。
    /// P1/E1/E2/K1/K2/K3/C1/C2/C3/C4/A1/S1/S2/S3/A3 默认执行；C5/C6 仅全面诊断执行。其余项只返回明确的占位。
    /// 未注入事实来源时使用 Disabled 来源，绝不读取本机进程；只探测调用方传入的根目录，不写日志。
    /// 可选的 ExpectedProfile 只映射资料明确的 K1/K2 与 E2“一致”期望，不把期望当成实际，也不读写 state.json。
    /// </summary>
    public static class DiagnosticsRunner
    {
        public static DiagnosticsRun Run(string steamRoot, bool full)
        {
            return RunCore(steamRoot, full, null, ProcessFactSources.Default, ModuleFactSources.Default,
                ExpectedProfile.Unset);
        }

        public static DiagnosticsRun Run(string steamRoot, bool full, string backupRoot)
        {
            return RunCore(steamRoot, full, backupRoot, ProcessFactSources.Default, ModuleFactSources.Default,
                ExpectedProfile.Unset);
        }

        public static DiagnosticsRun Run(
            string steamRoot, bool full, IProcessFactSource processFacts)
        {
            return RunCore(steamRoot, full, null, processFacts, ModuleFactSources.Default,
                ExpectedProfile.Unset);
        }

        public static DiagnosticsRun Run(
            string steamRoot,
            bool full,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts)
        {
            return RunCore(steamRoot, full, null, processFacts, moduleFacts,
                ExpectedProfile.Unset);
        }

        public static DiagnosticsRun Run(
            string steamRoot,
            bool full,
            string backupRoot,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts)
        {
            return RunCore(steamRoot, full, backupRoot, processFacts, moduleFacts,
                ExpectedProfile.Unset);
        }

        public static DiagnosticsRun Run(
            string steamRoot, bool full, ExpectedProfile expectedProfile)
        {
            return RunCore(steamRoot, full, null, ProcessFactSources.Default, ModuleFactSources.Default,
                expectedProfile);
        }

        public static DiagnosticsRun Run(
            string steamRoot, bool full, string backupRoot, ExpectedProfile expectedProfile)
        {
            return RunCore(steamRoot, full, backupRoot, ProcessFactSources.Default, ModuleFactSources.Default,
                expectedProfile);
        }

        public static DiagnosticsRun Run(
            string steamRoot,
            bool full,
            IProcessFactSource processFacts,
            ExpectedProfile expectedProfile)
        {
            return RunCore(steamRoot, full, null, processFacts, ModuleFactSources.Default,
                expectedProfile);
        }

        public static DiagnosticsRun Run(
            string steamRoot,
            bool full,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts,
            ExpectedProfile expectedProfile)
        {
            return RunCore(steamRoot, full, null, processFacts, moduleFacts,
                expectedProfile);
        }

        public static DiagnosticsRun Run(
            string steamRoot,
            bool full,
            string backupRoot,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts,
            ExpectedProfile expectedProfile)
        {
            return RunCore(steamRoot, full, backupRoot, processFacts, moduleFacts,
                expectedProfile);
        }

        private static DiagnosticsRun RunCore(
            string steamRoot,
            bool full,
            string backupRoot,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts,
            ExpectedProfile expectedProfile)
        {
            var run = new DiagnosticsRun(full);
            // E1/E2 必须消费同一份模块事实快照；不能在两个 catalog 项里各 Read 一次。
            LoadedModuleEvaluation loadedModules = LoadedModuleProbe.ProbeE1AndE2(
                steamRoot, moduleFacts, expectedProfile);

            foreach (DiagnosticDefinition definition in DiagnosticCatalog.Items)
            {
                if (!full && definition.FullOnly)
                {
                    CheckItem skipped = Placeholder(definition, false);
                    ApplyExpected(skipped, expectedProfile);
                    run.Add(skipped);
                    continue;
                }
                CheckItem probe = null;
                switch (definition.Probe)
                {
                    case DiagnosticProbeKind.P1:
                        probe = ProcessStatusProbe.ProbeP1(processFacts);
                        break;
                    case DiagnosticProbeKind.K1:
                        probe = KernelFileProbe.ProbeK1(steamRoot);
                        break;
                    case DiagnosticProbeKind.K2:
                        probe = KernelFileProbe.ProbeK2(steamRoot);
                        break;
                    case DiagnosticProbeKind.K3:
                    {
                        K3ProbeResult k3 = KernelFileProbe.ProbeK3(steamRoot);
                        probe = k3.Item;
                        run.K3PairState = k3.PairState;
                        break;
                    }
                    case DiagnosticProbeKind.C1:
                        probe = ConfigFileProbe.ProbeC1(steamRoot);
                        break;
                    case DiagnosticProbeKind.C2:
                        probe = InjectionTraceProbe.ProbeC2(steamRoot);
                        break;
                    case DiagnosticProbeKind.C3:
                    {
                        DirectoryCountResult c3 = DirectoryCountProbe.ProbeC3(steamRoot);
                        probe = c3.Item;
                        run.C3Count = c3.Count;
                        break;
                    }
                    case DiagnosticProbeKind.C4:
                        probe = ConfigFileProbe.ProbeC4(steamRoot);
                        break;
                    case DiagnosticProbeKind.C5:
                        if (full)
                        {
                            probe = MachineTokenProbe.ProbeC5(steamRoot);
                        }
                        break;
                    case DiagnosticProbeKind.A1:
                        probe = ConfigFileProbe.ProbeA1(steamRoot);
                        break;
                    case DiagnosticProbeKind.A3:
                    {
                        LastLoginProbeResult a3 = ConfigFileProbe.ProbeA3(steamRoot);
                        probe = a3.Item;
                        run.A3LatestUtc = a3.LatestUtc;
                        break;
                    }
                    case DiagnosticProbeKind.S1:
                        probe = LandingDirectoryProbe.ProbeS1(steamRoot);
                        break;
                    case DiagnosticProbeKind.S2:
                    {
                        StorageSpaceResult s2 = StorageSpaceProbe.ProbeS2(steamRoot);
                        probe = s2.Item;
                        run.S2FreeBytes = s2.FreeBytes;
                        break;
                    }
                    case DiagnosticProbeKind.S3:
                    {
                        BackupStagingResult s3 = BackupStagingProbe.ProbeS3(steamRoot, backupRoot);
                        probe = s3.Item;
                        run.S3EntryCount = s3.EntryCount;
                        run.S3TotalBytes = s3.TotalBytes;
                        break;
                    }
                    case DiagnosticProbeKind.C6:
                        if (full)
                        {
                            DirectoryCountResult c6 = DirectoryCountProbe.ProbeC6(steamRoot);
                            probe = c6.Item;
                            run.C6Count = c6.Count;
                        }
                        break;
                    case DiagnosticProbeKind.E1:
                        probe = loadedModules.E1;
                        break;
                    case DiagnosticProbeKind.E2:
                        probe = loadedModules.E2;
                        break;
                }

                CheckItem item = probe == null
                    ? Placeholder(definition, full)
                    : FromProbe(definition, probe);
                ApplyExpected(item, expectedProfile);
                run.Add(item);
            }

            return run;
        }

        /// <summary>
        /// 只给资料明确、不会随运行状态误判的 K1/K2 填期望；E2 的期望固定为“一致”，
        /// 但仅大号 profile 且 Applicable 时非空。K3/P1/C4/E1/E3 等保持 null。
        /// 该字段只表达目标 profile，不把期望当成实际结果。
        /// </summary>
        private static void ApplyExpected(CheckItem item, ExpectedProfile profile)
        {
            if (item == null) return;
            item.Expected = null;

            if (item.Id == "E2"
                && item.App == Applicability.Applicable
                && profile == ExpectedProfile.Main)
            {
                item.Expected = CheckResult.Present;
            }

            if (profile == ExpectedProfile.Unset) return;

            if (profile == ExpectedProfile.Main)
            {
                if (item.Id == "K1") item.Expected = CheckResult.Absent;
                else if (item.Id == "K2") item.Expected = CheckResult.Absent;
            }
            else if (profile == ExpectedProfile.AltSt)
            {
                if (item.Id == "K1") item.Expected = CheckResult.Present;
                else if (item.Id == "K2") item.Expected = CheckResult.Absent;
            }
            else if (profile == ExpectedProfile.AltOst)
            {
                if (item.Id == "K1") item.Expected = CheckResult.Absent;
                else if (item.Id == "K2") item.Expected = CheckResult.Present;
            }
        }

        private static CheckItem FromProbe(DiagnosticDefinition definition, CheckItem probe)
        {
            var item = new CheckItem(
                definition.Id, definition.Name, definition.Group, definition.Key);
            item.App = probe.App;
            item.Result = probe.Result;
            item.Evi = probe.Evi;
            item.Expected = null;
            item.Basis = probe.Basis;
            return item;
        }

        private static CheckItem Placeholder(DiagnosticDefinition definition, bool full)
        {
            var item = new CheckItem(
                definition.Id, definition.Name, definition.Group, definition.Key);
            item.App = Applicability.Applicable;
            item.Evi = Evidence.Unknown;
            item.Expected = null;

            if (!full && definition.FullOnly)
            {
                item.Result = CheckResult.Pending;
                item.Basis = definition.IsRealProbe
                    ? "未执行：需全面诊断（当前默认诊断未执行该项）"
                    : "未实现：需全面诊断（当前默认诊断未执行该项）";
            }
            else if (full)
            {
                item.Result = CheckResult.Unknown;
                item.Basis = "未实现：全面诊断尚未接入该项真实探测";
            }
            else
            {
                item.Result = CheckResult.Unknown;
                item.Basis = "未实现：尚未接入该项真实探测";
            }

            return item;
        }
    }
}
