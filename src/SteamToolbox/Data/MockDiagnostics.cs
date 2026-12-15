using System.Collections.Generic;
using SteamToolbox.Core;

namespace SteamToolbox.Data
{
    /// <summary>
    /// W1 的 UI 驱动数据：全部虚构，不读真实 Steam 目录。
    /// 项的 ID / 名称 / 是否关键 / 证据等级上限严格对齐 docs\STATES.md §3（22 项、9 ★）。
    /// 刻意保留 1 项偏离（K1）、2 项慢扫描、1 项未知（S3），用于验证四级结论与"未知不折算成通过"。
    /// 阶段二起由 Core/Diag 的真实探测器替换。
    /// </summary>
    public static class MockDiagnostics
    {
        public const string ProfileName = "大号·干净（虚构样本）";

        // 分组名与 STATES.md §3 的六个维度标题一致
        private const string GProcess = "进程与环境";
        private const string GKernel = "内核二进制";
        private const string GLoaded = "加载态";
        private const string GConfig = "配置与痕迹";
        private const string GAccount = "账号态";
        private const string GStorage = "落盘安全";

        public static List<CheckItem> Build()
        {
            var l = new List<CheckItem>();

            // D1 进程与环境
            l.Add(Item("P1", "Steam 主进程运行状态", GProcess, true,
                CheckResult.Absent, CheckResult.Absent, Evidence.Verified,
                "虚构样本：Get-Process 未发现 steam 进程"));
            l.Add(Item("P2", "启动命令行（调试口 / 注入参数）", GProcess, false,
                CheckResult.Absent, CheckResult.Absent, Evidence.Verified,
                "虚构样本：无运行实例，命令行不存在"));
            l.Add(Item("P3", "客户端类型（原生 / SteamTools 启动器）", GProcess, false,
                CheckResult.Absent, CheckResult.Absent, Evidence.Verified,
                "虚构样本：未发现 SteamTools 启动器进程"));

            // D2 内核二进制
            l.Add(Item("K1", "根目录注入器 XInput1_4.dll", GKernel, true,
                CheckResult.Present, CheckResult.Absent, Evidence.Verified,
                "虚构样本：根目录命中 1 个注入器，与期望不符"));
            l.Add(Item("K2", "OST 三件套（bin\\dwmapi.dll / winmm.dll / OpenSteamTool.dll）", GKernel, true,
                CheckResult.Absent, CheckResult.Absent, Evidence.Verified,
                "虚构样本：三处路径逐一检查均不存在"));
            l.Add(Item("K3", "opensteamtool.toml / .off 配对状态", GKernel, true,
                CheckResult.Absent, CheckResult.Absent, Evidence.Verified,
                "虚构样本：两路径均不存在，判定为未部署"));
            l.Add(Item("K4", "其它注入器（未登记 *.dll 偏离基线）", GKernel, false,
                CheckResult.Pending, CheckResult.Absent, Evidence.Unknown,
                "等待目录比对完成"));

            // D3 加载态：Steam 未运行，前提不成立 → NotApplicable（不是失败）
            l.Add(NotApplicable("E1", "Steam 已加载模块的来源路径", GLoaded, true,
                "Steam 未运行：模块来源无从观测，本项不适用"));
            l.Add(NotApplicable("E2", "期望状态 vs 实际加载是否一致", GLoaded, true,
                "依赖 E1；E1 不适用时本项同样不适用"));
            l.Add(NotApplicable("E3", "加载模块的签名 / 哈希一致性", GLoaded, false,
                "仅当 E1 可得时才能评估，本项不适用"));

            // D4 配置与痕迹
            l.Add(Item("C1", "config.vdf 可解析（VDF 语法）", GConfig, true,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：只读流式解析通过"));
            l.Add(Item("C2", "注入痕迹（2868840|2868841 等 ID 命中）", GConfig, true,
                CheckResult.Pending, CheckResult.Absent, Evidence.Unknown,
                "等待全量正则扫描"));
            l.Add(Item("C3", "config\\st-plug-in 条目数", GConfig, false,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：0 条（无插件目录条目）"));
            l.Add(Item("C4", "loginusers.vdf 账号记录数", GConfig, true,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：6 条账号记录（>0）"));
            l.Add(Item("C5", "设备令牌记录（RememberedMachineID）", GConfig, false,
                CheckResult.Present, CheckResult.Present, Evidence.Inferred,
                "虚构样本：3 条记录；是否有效需联网校验，故只记推断"));
            l.Add(Item("C6", "userdata 下 accountId 目录数", GConfig, false,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：30 个目录（>0）"));

            // D5 账号态：A1 只能是推断，A2 跟随 A1，A3 才是可直接观测的历史事实
            l.Add(Item("A1", "当前登录身份（SteamID / 账号名）", GAccount, false,
                CheckResult.Present, CheckResult.Present, Evidence.Inferred,
                "loginusers.vdf 的 MostRecent 是最近一次登录记录，不能证明当前会话身份"));
            l.Add(Item("A2", "当前身份 vs state.json 期望是否一致", GAccount, false,
                CheckResult.Present, CheckResult.Present, Evidence.Inferred,
                "跟随 A1，证据等级不得高于推断"));
            l.Add(Item("A3", "最近登录时间", GAccount, false,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：Timestamp 可读，但只说明历史，不回答现在登录的是谁"));

            // D6 落盘安全
            l.Add(Item("S1", "落点目录存在性与可写性", GStorage, false,
                CheckResult.Present, CheckResult.Present, Evidence.Inferred,
                "由 ACL 与只读属性推断；诊断不做写探测，真实可写性留到写前 Preflight"));
            l.Add(Item("S2", "目标盘剩余空间", GStorage, false,
                CheckResult.Present, CheckResult.Present, Evidence.Verified,
                "虚构样本：123.4 GB"));
            l.Add(Item("S3", "备份暂存区条目数与占用", GStorage, false,
                CheckResult.Unknown, CheckResult.Present, Evidence.Unknown,
                "虚构样本：暂存区枚举遇到访问拒绝，条目数与占用无法确定"));

            return l;
        }

        /// <summary>模拟慢扫描完成：把 Pending 项落为确定结果（C2/K4 期望为不存在）。</summary>
        public static void ResolveSlow(List<CheckItem> items)
        {
            foreach (var i in items)
            {
                if (i.Result != CheckResult.Pending) continue;
                i.Evi = Evidence.Verified;
                if (i.Id == "C2")
                {
                    i.Result = CheckResult.Absent;
                    i.Basis = "虚构样本：全量正则完成，未命中 2868840/2868841";
                }
                else if (i.Id == "K4")
                {
                    i.Result = CheckResult.Absent;
                    i.Basis = "虚构样本：目录比对完成，无未登记 DLL";
                }
                else
                {
                    i.Result = CheckResult.Present;
                    i.Basis = "虚构样本：慢扫描完成";
                }
            }
        }

        /// <summary>前提不成立：Result 不填"存在/不存在"，避免把不适用读成事实。</summary>
        private static CheckItem NotApplicable(string id, string name, string group, bool key, string basis)
        {
            var i = new CheckItem(id, name, group, key);
            i.App = Applicability.NotApplicable;
            i.Result = CheckResult.Unknown;
            i.Evi = Evidence.Unknown;
            i.Basis = basis;
            return i;
        }

        private static CheckItem Item(string id, string name, string group, bool key,
            CheckResult result, CheckResult? expected, Evidence evi, string basis)
        {
            var i = new CheckItem(id, name, group, key);
            i.Result = result;
            i.Expected = expected;
            i.Evi = evi;
            i.Basis = basis;
            return i;
        }
    }
}
