using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SteamToolbox.Core.Diag
{
    /// <summary>诊断项的真实探测实现类型；None 表示尚未实现。</summary>
    public enum DiagnosticProbeKind
    {
        None,
        P1,
        K1,
        K2,
        K3,
        C1,
        C2,
        C3,
        C4,
        C5,
        C6,
        E1,
        E2,
        S1,
        S2,
        S3,
        A3,
        A1
    }

    /// <summary>单个诊断项的静态元数据，不携带任何运行时状态。</summary>
    public sealed class DiagnosticDefinition
    {
        public string Id { get; private set; }
        public string Name { get; private set; }
        public string Group { get; private set; }
        public bool Key { get; private set; }
        public bool FullOnly { get; private set; }
        public DiagnosticProbeKind Probe { get; private set; }

        public DiagnosticDefinition(
            string id, string name, string group, bool key, bool fullOnly, DiagnosticProbeKind probe)
        {
            Id = id;
            Name = name;
            Group = group;
            Key = key;
            FullOnly = fullOnly;
            Probe = probe;
        }

        public bool IsRealProbe
        {
            get { return Probe != DiagnosticProbeKind.None; }
        }
    }

    /// <summary>
    /// 22 项 / 9 ★ 的唯一元数据目录，顺序严格对齐 docs/STATES.md §3。
    /// 只描述静态身份，不包含 Result / Evidence / Expected，也不读取 MockDiagnostics 的状态。
    /// </summary>
    public static class DiagnosticCatalog
    {
        private const string GProcess = "进程与环境";
        private const string GKernel = "内核二进制";
        private const string GLoaded = "加载态";
        private const string GConfig = "配置与痕迹";
        private const string GAccount = "账号态";
        private const string GStorage = "落盘安全";

        private static readonly ReadOnlyCollection<DiagnosticDefinition> AllItems =
            new ReadOnlyCollection<DiagnosticDefinition>(new[]
            {
                // D1 进程与环境
                new DiagnosticDefinition("P1", "Steam 主进程运行状态", GProcess, true, false, DiagnosticProbeKind.P1),
                new DiagnosticDefinition("P2", "启动命令行（调试口 / 注入参数）", GProcess, false, false, DiagnosticProbeKind.None),
                new DiagnosticDefinition("P3", "客户端类型（原生 / SteamTools 启动器）", GProcess, false, false, DiagnosticProbeKind.None),

                // D2 内核二进制
                new DiagnosticDefinition("K1", "根目录注入器 XInput1_4.dll", GKernel, true, false, DiagnosticProbeKind.K1),
                new DiagnosticDefinition("K2", @"OST 三件套（bin\dwmapi.dll / winmm.dll / OpenSteamTool.dll）", GKernel, true, false, DiagnosticProbeKind.K2),
                new DiagnosticDefinition("K3", "opensteamtool.toml / .off 配对状态", GKernel, true, false, DiagnosticProbeKind.K3),
                new DiagnosticDefinition("K4", "其它注入器（目录内未登记的 *.dll 偏离基线）", GKernel, false, true, DiagnosticProbeKind.None),

                // D3 加载态
                new DiagnosticDefinition("E1", "Steam 已加载模块的来源路径", GLoaded, true, false, DiagnosticProbeKind.E1),
                new DiagnosticDefinition("E2", "期望状态 vs 实际加载是否一致", GLoaded, true, false, DiagnosticProbeKind.E2),
                new DiagnosticDefinition("E3", "加载模块的签名/哈希一致性", GLoaded, false, true, DiagnosticProbeKind.None),

                // D4 配置与痕迹
                new DiagnosticDefinition("C1", "config.vdf 可解析（VDF 语法）", GConfig, true, false, DiagnosticProbeKind.C1),
                new DiagnosticDefinition("C2", "注入痕迹（2868840|2868841 等 ID 命中）", GConfig, true, false, DiagnosticProbeKind.C2),
                new DiagnosticDefinition("C3", @"config\st-plug-in 条目数", GConfig, false, false, DiagnosticProbeKind.C3),
                new DiagnosticDefinition("C4", "loginusers.vdf 账号记录数", GConfig, true, false, DiagnosticProbeKind.C4),
                new DiagnosticDefinition("C5", "设备令牌记录（RememberedMachineID）", GConfig, false, true, DiagnosticProbeKind.C5),
                new DiagnosticDefinition("C6", "userdata 下 accountId 目录数", GConfig, false, true, DiagnosticProbeKind.C6),

                // D5 账号态
                new DiagnosticDefinition("A1", "当前登录身份（SteamID / 账号名）", GAccount, false, false, DiagnosticProbeKind.A1),
                new DiagnosticDefinition("A2", "当前身份 vs state.json 期望是否一致", GAccount, false, false, DiagnosticProbeKind.None),
                new DiagnosticDefinition("A3", "最近登录时间", GAccount, false, false, DiagnosticProbeKind.A3),

                // D6 落盘安全
                new DiagnosticDefinition("S1", "落点目录存在性与可写性", GStorage, false, false, DiagnosticProbeKind.S1),
                new DiagnosticDefinition("S2", "目标盘剩余空间", GStorage, false, false, DiagnosticProbeKind.S2),
                new DiagnosticDefinition("S3", "备份暂存区条目数与占用", GStorage, false, false, DiagnosticProbeKind.S3)
            });

        public static IReadOnlyList<DiagnosticDefinition> Items
        {
            get { return AllItems; }
        }
    }
}
