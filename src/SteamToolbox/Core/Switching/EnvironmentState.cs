using System;
using System.Collections.Generic;
using System.IO;

namespace SteamToolbox.Core.Switching
{
    /// <summary>用户视角的环境结论：这台机器现在能不能安全登大号。</summary>
    public enum EnvironmentMode
    {
        Unknown = 0,
        BigClean = 1,
        BigWithTraces = 2,
        SteamToolsSmall = 3,
        OstSmall = 4,
        Mixed = 5
    }

    /// <summary>
    /// 只读判定当前环境：不写文件、不碰进程，只看 Steam 目录里各模式该有的文件在不在。
    /// 给首页用一句人话说清"现在是什么环境、能不能登大号"。
    /// </summary>
    public sealed class EnvironmentState
    {
        public const string InjectorName = "XInput1_4.dll";

        public EnvironmentMode Mode { get; private set; }
        public string Title { get; private set; }
        public string Detail { get; private set; }
        public string LoginAdvice { get; private set; }

        public int InjectorDllCount { get; private set; }
        public int StLuaCount { get; private set; }
        public int OstLuaCount { get; private set; }
        public int OstDllCount { get; private set; }
        public int DepotTraceCount { get; private set; }
        public bool TomlActive { get; private set; }
        public bool SteamRootUsable { get; private set; }

        /// <summary>判定依据的一行摘要，给界面直接显示。</summary>
        public string EvidenceLine { get; private set; }

        public static EnvironmentState Probe(string steamRoot)
        {
            var state = new EnvironmentState();
            if (string.IsNullOrEmpty(steamRoot) || !Directory.Exists(steamRoot))
            {
                return Unknown(state, "还没指定 Steam 目录",
                    "去「设置」里选到真正的 Steam 安装目录（一般是 D:\\steam 或 C:\\Program Files (x86)\\Steam），"
                    + "否则工具不知道要动哪里。");
            }

            state.SteamRootUsable = true;
            state.InjectorDllCount = File.Exists(Path.Combine(steamRoot, InjectorName)) ? 1 : 0;
            state.StLuaCount = CountLua(steamRoot, "stplug-in", "st-plug-in");
            state.OstLuaCount = CountLua(steamRoot, @"config\lua", null);
            state.OstDllCount = CountOstDlls(steamRoot);
            state.TomlActive = File.Exists(Path.Combine(steamRoot, "opensteamtool.toml"));

            try
            {
                string[] appIds = ConfigVdfScrubber.ReadFakeAppIds(steamRoot);
                state.DepotTraceCount = ConfigVdfScrubber.CountDepotTraces(steamRoot, appIds);
            }
            catch (Exception)
            {
                state.DepotTraceCount = 0;
            }

            return Classify(state);
        }

        private static EnvironmentState Classify(EnvironmentState state)
        {
            bool st = state.InjectorDllCount > 0 || state.StLuaCount > 0;
            bool ost = state.OstDllCount > 0 || state.OstLuaCount > 0 || state.TomlActive;
            state.EvidenceLine = BuildEvidence(state);

            if (st && ost)
            {
                state.Mode = EnvironmentMode.Mixed;
                state.Title = "状态不完整：大小号文件混在一起";
                state.Detail = "Steam 目录里同时有 SteamTools 的文件和 OST 的文件，多半是上次切换没做完。";
                state.LoginAdvice = "现在先别登录任何账号。点「切换到大号」修一遍，"
                    + "再把要用的模式重新切一次；出错会自动按原样回滚。";
                return state;
            }

            if (st)
            {
                state.Mode = EnvironmentMode.SteamToolsSmall;
                state.Title = "现在是 SteamTools 小号环境";
                state.Detail = "Steam 目录里有 SteamTools 的注入文件和 " + state.StLuaCount + " 个入库脚本。";
                state.LoginAdvice = "现在不要登录大号（会被 SteamTools 接管，有封号风险）。"
                    + "想回大号就点「切换到大号」，工具会把这些文件收进暂存区并清掉配置里的入库条目。";
                return state;
            }

            if (ost)
            {
                state.Mode = EnvironmentMode.OstSmall;
                state.Title = "现在是 OST 小号环境";
                state.Detail = "Steam 目录里有 OST 的 " + state.OstDllCount + " 个注入 dll"
                    + (state.OstLuaCount > 0 ? "和 " + state.OstLuaCount + " 个 lua" : string.Empty) + "。";
                state.LoginAdvice = "现在不要登录大号。想回大号就点「切换到大号」，"
                    + "工具会把 DLL 和 lua 收回暂存区、停用 OST 配置。";
                return state;
            }

            if (state.DepotTraceCount > 0)
            {
                state.Mode = EnvironmentMode.BigWithTraces;
                state.Title = "大号环境，但配置里还有 " + state.DepotTraceCount + " 条入库残留";
                state.Detail = "假入库的文件都已经收起来了，可是 config.vdf 里还留着 "
                    + state.DepotTraceCount + " 条入库条目。";
                state.LoginAdvice = "能登大号，但这些残留最好清掉：点一次「切换到大号」，"
                    + "工具会把它们摘干净（原文件会先备份）。";
                return state;
            }

            state.Mode = EnvironmentMode.BigClean;
            state.Title = "干净的大号环境";
            state.Detail = "Steam 目录里没有任何假入库文件：没有注入 dll、没有入库脚本，"
                + "config.vdf 里也没有入库条目。";
            state.LoginAdvice = "可以安全登录大号。要玩小号再点「切换到小号 ST」或「切换到小号 OST」。";
            return state;
        }

        private static string BuildEvidence(EnvironmentState state)
        {
            var parts = new List<string>();
            parts.Add("注入 dll " + (state.InjectorDllCount > 0 ? "在" : "不在"));
            parts.Add("ST 脚本 " + state.StLuaCount + " 个");
            parts.Add("OST dll " + state.OstDllCount + " 个");
            parts.Add("OST lua " + state.OstLuaCount + " 个");
            parts.Add("OST 配置" + (state.TomlActive ? "已启用" : "未启用"));
            parts.Add("config.vdf 入库条目 " + state.DepotTraceCount + " 条");
            return string.Join(" · ", parts);
        }

        private static EnvironmentState Unknown(EnvironmentState state, string title, string detail)
        {
            state.Mode = EnvironmentMode.Unknown;
            state.Title = title;
            state.Detail = detail;
            state.EvidenceLine = "还没有可检查的 Steam 目录";
            state.LoginAdvice = "选定目录后这里会直接告诉你：现在能不能安全登大号。";
            return state;
        }

        private static int CountLua(string steamRoot, string relative, string alternative)
        {
            int count = CountFiles(Path.Combine(steamRoot, relative), "*.lua");
            if (count == 0 && !string.IsNullOrEmpty(alternative))
                count = CountFiles(Path.Combine(steamRoot, alternative), "*.lua");
            return count;
        }

        private static int CountOstDlls(string steamRoot)
        {
            int count = 0;
            if (File.Exists(Path.Combine(steamRoot, "winmm.dll"))) count++;
            if (File.Exists(Path.Combine(steamRoot, "OpenSteamTool.dll"))) count++;
            if (File.Exists(Path.Combine(steamRoot, @"bin\dwmapi.dll"))) count++;
            return count;
        }

        private static int CountFiles(string directory, string pattern)
        {
            try
            {
                return Directory.Exists(directory)
                    ? Directory.GetFiles(directory, pattern).Length
                    : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }
}
