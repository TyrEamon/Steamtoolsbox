namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 真实切换的显式选项。传入该对象即表示调用方已确认按真实目录执行；
    /// 不传则执行器保持旧行为（真实模式一律拒绝）。
    /// </summary>
    public sealed class SwitchRealOptions
    {
        /// <summary>切换前自动结束 Steam / steamwebhelper / SteamTools（给它们 3 秒自己退出）。</summary>
        public bool StopSteamFirst { get; set; }

        /// <summary>切换完成后启动对应程序：小号-ST 启 SteamTools，大号 / OST 启 Steam。</summary>
        public bool LaunchAfterSwitch { get; set; }

        /// <summary>SteamTools.exe 路径；为空时小号模式只能启动 Steam 本身。</summary>
        public string SteamToolsExe { get; set; }

        /// <summary>steam.exe 路径；为空时用 &lt;Steam 根&gt;\steam.exe。</summary>
        public string SteamExe { get; set; }

        /// <summary>
        /// 小号 SteamID64。大号切换前如果当前在线正是这个号，或快照还不存在，
        /// 才把 config.vdf 覆盖成小号快照（与旧脚本一致）。
        /// </summary>
        public string SmallAccountId { get; set; }

        /// <summary>
        /// 大号 SteamID64。切到大号时把 Steam 的自动登录指向它；切小号时再指回
        /// <see cref="SmallAccountId"/>。为空则该模式不动账号，只在结果里提示。
        /// </summary>
        public string BigAccountId { get; set; }

        /// <summary>
        /// 账号切换接缝：成功返回空串 / null，失败返回原因。
        /// 留空时真实改写 loginusers.vdf 与注册表 AutoLoginUser。
        /// </summary>
        public System.Func<string, string, string> LoginSelectProbe { get; set; }

        /// <summary>
        /// 进程探测接缝：返回仍在运行的进程摘要（空串表示没有在跑）。
        /// 留空时读本机真实进程表；自检用它把"Steam 正在运行"从断言里排除掉。
        /// </summary>
        public System.Func<string> RunningProbe { get; set; }

        /// <summary>
        /// 结束进程接缝：成功返回空串 / null，失败返回原因。
        /// 留空时真实调用 SteamProcessControl.TryStop。
        /// </summary>
        public System.Func<string> StopProbe { get; set; }

        public static SwitchRealOptions Default(string smallAccountId, string bigAccountId = null)
        {
            return new SwitchRealOptions
            {
                StopSteamFirst = true,
                LaunchAfterSwitch = true,
                SmallAccountId = smallAccountId,
                BigAccountId = bigAccountId
            };
        }
    }
}
