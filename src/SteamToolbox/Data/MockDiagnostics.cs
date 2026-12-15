using System.Collections.Generic;
using SteamToolbox.Core;

namespace SteamToolbox.Data
{
    /// <summary>
    /// W1 的 UI 驱动数据：全部虚构，不读真实 Steam 目录。
    /// 刻意混入 1 项偏离、2 项未确定、1 项不适用、2 项推断，用于验证四级结论与"不同颜色不同措辞"。
    /// 阶段二起由 Core/Diag 的真实探测器替换。
    /// </summary>
    public static class MockDiagnostics
    {
        public const string ProfileName = "大号·干净（虚构样本）";

        public static List<CheckItem> Build()
        {
            var l = new List<CheckItem>();

            l.Add(Item("P1", "Steam 进程", "进程与安装", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified, "虚构样本：无 steam.exe"));
            l.Add(Item("P2", "客户端安装目录", "进程与安装", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：目录存在"));
            l.Add(Item("P3", "启动器注册项", "进程与安装", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：注册项存在"));

            // 刻意偏离：注入 DLL 在盘，但期望 profile 要求不存在
            l.Add(Item("K1", "注入 DLL（根目录）", "内核痕迹", true, CheckResult.Present, CheckResult.Absent, Evidence.Verified, "虚构样本：命中 1 个文件"));
            l.Add(Item("K2", "ST lua 目录条目", "内核痕迹", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified, "虚构样本：0 个 lua"));
            l.Add(Item("K3", "OST 组件文件", "内核痕迹", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified, "虚构样本：0 个文件"));
            var k4 = Item("K4", "OST 配置开关", "内核痕迹", false, CheckResult.Pending, CheckResult.Absent, Evidence.Unknown, "等待慢扫描");
            l.Add(k4);

            var e1 = Item("E1", "进程位数", "运行环境", true, CheckResult.Present, CheckResult.Present, Evidence.Unknown, "Steam 未运行，无从判断");
            e1.App = Applicability.NotApplicable;
            l.Add(e1);
            var e2 = Item("E2", "CM 连通性", "运行环境", true, CheckResult.Present, CheckResult.Present, Evidence.Unknown, "Steam 未运行，无从判断");
            e2.App = Applicability.NotApplicable;
            l.Add(e2);
            var e3 = Item("E3", "已加载模块", "运行环境", false, CheckResult.Present, CheckResult.Present, Evidence.Unknown, "Steam 未运行，无从判断");
            e3.App = Applicability.NotApplicable;
            l.Add(e3);

            l.Add(Item("C1", "config.vdf 可解析", "配置完整性", true, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：KV 结构完整"));
            l.Add(Item("C2", "config.vdf 规模与嵌套", "配置完整性", true, CheckResult.Pending, CheckResult.Present, Evidence.Unknown, "等待慢扫描"));
            l.Add(Item("C3", "manifest 条目可读", "配置完整性", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：431 份"));
            l.Add(Item("C4", "loginusers.vdf 可解析", "配置完整性", true, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：6 条记录"));
            l.Add(Item("C5", "设备绑定条目", "配置完整性", false, CheckResult.Present, CheckResult.Present, Evidence.Inferred, "按父节点结构推断，未逐字段核对"));
            l.Add(Item("C6", "userdata 目录可枚举", "配置完整性", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：30 个目录"));

            l.Add(Item("A1", "当前登录账号", "账号上下文", false, CheckResult.Present, CheckResult.Present, Evidence.Inferred, "由缓存推断，非服务端确认"));
            l.Add(Item("A2", "最近登录记录", "账号上下文", false, CheckResult.Present, CheckResult.Present, Evidence.Inferred, "历史记录不代表当前身份"));
            l.Add(Item("A3", "令牌字段存在性", "账号上下文", false, CheckResult.Present, CheckResult.Present, Evidence.Inferred, "仅存在性，不涉及内容"));

            l.Add(Item("S1", "数据根目录可用", "存储与保护", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：E:\\SteamToolbox"));
            l.Add(Item("S2", "目标盘剩余空间", "存储与保护", false, CheckResult.Present, CheckResult.Present, Evidence.Verified, "虚构样本：123.4 GB"));
            var s3 = Item("S3", "备份目录可写", "存储与保护", false, CheckResult.Unknown, CheckResult.Present, Evidence.Unknown, "只读阶段不执行写探测，故为未知");
            l.Add(s3);

            return l;
        }

        /// <summary>模拟慢扫描完成：把 Pending 项落为确定结果。</summary>
        public static void ResolveSlow(List<CheckItem> items)
        {
            foreach (var i in items)
            {
                if (i.Result != CheckResult.Pending) continue;
                i.Result = i.Id == "K4" ? CheckResult.Absent : CheckResult.Present;
                i.Evi = Evidence.Verified;
                i.Basis = "虚构样本：慢扫描完成";
            }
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
