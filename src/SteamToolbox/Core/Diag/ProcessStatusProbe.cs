using System;
using SteamToolbox.Core;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// P1：Steam 主进程运行状态。只消费注入的进程事实，不自行读取本机进程。
    /// 无进程为 Absent/Verified；进程存在且 StartTime 可读为 Present/Verified；
    /// 查询失败、StartTime 失败、未注入或模拟模式一律 Unknown/Unknown。
    /// </summary>
    public static class ProcessStatusProbe
    {
        public const string P1ItemId = "P1";
        public const string P1ItemName = "Steam 主进程运行状态";
        public const string Group = "进程与环境";

        public static CheckItem ProbeP1(IProcessFactSource source)
        {
            var item = new CheckItem(P1ItemId, P1ItemName, Group, true);
            item.Expected = null;

            if (source == null) return Unknown(item, "进程事实来源不可用");

            ProcessFactResult facts;
            try
            {
                facts = source.Read();
            }
            catch (Exception)
            {
                return Unknown(item, "进程查询失败");
            }

            if (facts == null) return Unknown(item, "进程事实不可用");

            switch (facts.Status)
            {
                case ProcessFactStatus.Present:
                    if (facts.ProcessCount <= 0) return Unknown(item, "进程事实状态未知");
                    item.Result = CheckResult.Present;
                    item.Evi = Evidence.Verified;
                    item.Basis = "steam 进程 " + facts.ProcessCount + " 个；StartTime 可读";
                    return item;

                case ProcessFactStatus.Absent:
                    item.Result = CheckResult.Absent;
                    item.Evi = Evidence.Verified;
                    item.Basis = "steam 进程 0 个";
                    return item;

                case ProcessFactStatus.QueryFailed:
                    return Unknown(item, "进程查询失败");

                case ProcessFactStatus.StartTimeFailed:
                    return Unknown(item, "进程 StartTime 不可读");

                case ProcessFactStatus.Disabled:
                    return Unknown(item, "未注入进程事实来源");

                case ProcessFactStatus.Simulation:
                    return Unknown(item, "模拟模式不检测本机进程");

                default:
                    return Unknown(item, "进程事实状态未知");
            }
        }

        private static CheckItem Unknown(CheckItem item, string basis)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = basis;
            return item;
        }
    }
}
