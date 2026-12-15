using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// Steam 与 SteamTools 的进程启停。只操作本机进程，不触碰文件；
    /// 切换必须在两个进程都退出后进行，否则 DLL 与 lua 会被占用。
    /// </summary>
    public static class SteamProcessControl
    {
        public static readonly string[] ProcessNames = { "steam", "steamwebhelper", "steamtools" };

        /// <summary>返回正在运行的进程摘要，例如 "steam x1"；全部未运行时返回空数组。</summary>
        public static string[] RunningSummaries()
        {
            var list = new List<string>();
            foreach (string name in ProcessNames)
            {
                Process[] found;
                try
                {
                    found = Process.GetProcessesByName(name);
                }
                catch (Exception)
                {
                    continue;
                }

                try
                {
                    if (found.Length > 0) list.Add(name + " x" + found.Length.ToString());
                }
                finally
                {
                    for (int i = 0; i < found.Length; i++)
                    {
                        try { found[i].Dispose(); } catch (Exception) { }
                    }
                }
            }

            return list.ToArray();
        }

        /// <summary>
        /// 先请求关闭主窗口（给 Steam 自己落盘的机会），超时后再强制结束；
        /// 返回 false 时 <paramref name="message"/> 写明仍存活的进程。
        /// </summary>
        public static bool TryStop(int gracefulWaitMs, int killWaitMs, out string message)
        {
            message = null;
            bool any = false;
            foreach (string name in ProcessNames)
            {
                Process[] found;
                try
                {
                    found = Process.GetProcessesByName(name);
                }
                catch (Exception)
                {
                    continue;
                }

                if (found.Length == 0) continue;
                any = true;
                for (int i = 0; i < found.Length; i++)
                {
                    try { found[i].CloseMainWindow(); }
                    catch (Exception) { }
                }
            }

            if (!any)
            {
                message = "进程本来就没有运行";
                return true;
            }

            WaitForExit(gracefulWaitMs);
            if (RunningSummaries().Length == 0)
            {
                message = "进程已正常退出";
                return true;
            }

            foreach (string name in ProcessNames)
            {
                Process[] found;
                try
                {
                    found = Process.GetProcessesByName(name);
                }
                catch (Exception)
                {
                    continue;
                }

                try
                {
                    for (int i = 0; i < found.Length; i++)
                    {
                        try { found[i].Kill(); } catch (Exception) { }
                    }
                }
                finally
                {
                    for (int i = 0; i < found.Length; i++)
                    {
                        try { found[i].Dispose(); } catch (Exception) { }
                    }
                }
            }

            WaitForExit(killWaitMs);
            string[] left = RunningSummaries();
            if (left.Length > 0)
            {
                message = "仍有进程未退出：" + string.Join("、", left);
                return false;
            }

            message = "进程已结束（含强制结束）";
            return true;
        }

        /// <summary>启动可执行文件；失败时返回原因而不是抛出。</summary>
        public static bool TryLaunch(string exePath, out string message)
        {
            message = null;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                message = "启动路径为空";
                return false;
            }

            if (!System.IO.File.Exists(exePath))
            {
                message = "启动目标不存在：" + exePath;
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exePath),
                    UseShellExecute = true
                });
                message = "已启动：" + exePath;
                return true;
            }
            catch (Exception error)
            {
                message = "启动失败：" + error.Message;
                return false;
            }
        }

        private static void WaitForExit(int milliseconds)
        {
            if (milliseconds <= 0) return;
            int slept = 0;
            while (slept < milliseconds)
            {
                if (RunningSummaries().Length == 0) return;
                Thread.Sleep(250);
                slept += 250;
            }
        }
    }
}
