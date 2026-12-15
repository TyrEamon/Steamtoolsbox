using System.Collections.Generic;

namespace SteamToolbox.Core.Diag
{
    /// <summary>一次诊断运行的 22 项结果，并保留 K3 的强类型配对态。</summary>
    public sealed class DiagnosticsRun : List<CheckItem>
    {
        public readonly bool Full;
        public K3PairState K3PairState { get; internal set; }

        public DiagnosticsRun(bool full) : base(22)
        {
            Full = full;
            K3PairState = SteamToolbox.Core.Diag.K3PairState.Unknown;
        }

        /// <summary>兼容显式访问列表的调用方；返回本次运行自己的列表。</summary>
        public List<CheckItem> Items
        {
            get { return this; }
        }
    }

    /// <summary>
    /// 诊断汇总层：按 DiagnosticCatalog 的 STATES 顺序生成 22 项。
    /// K1/K2/K3/C1/C4 使用真实只读探测；其余项只返回明确的未实现占位，不假定通过或不适用。
    /// 只探测调用方传入的根目录，不读取进程、不写日志。
    /// </summary>
    public static class DiagnosticsRunner
    {
        public static DiagnosticsRun Run(string steamRoot, bool full)
        {
            var run = new DiagnosticsRun(full);

            foreach (DiagnosticDefinition definition in DiagnosticCatalog.Items)
            {
                CheckItem probe = null;
                switch (definition.Probe)
                {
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
                    case DiagnosticProbeKind.C4:
                        probe = ConfigFileProbe.ProbeC4(steamRoot);
                        break;
                }

                CheckItem item = probe == null
                    ? Placeholder(definition, full)
                    : FromProbe(definition, probe);
                run.Add(item);
            }

            return run;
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
                item.Basis = "未实现：需全面诊断（当前默认诊断未执行该项）";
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
