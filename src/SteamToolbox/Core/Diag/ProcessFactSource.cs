using System;
using System.Diagnostics;

namespace SteamToolbox.Core.Diag
{
    /// <summary>进程事实的分类；不携带 PID、路径、用户名或具体启动时间。</summary>
    public enum ProcessFactStatus
    {
        Present,
        Absent,
        QueryFailed,
        StartTimeFailed,
        Disabled,
        Simulation
    }

    /// <summary>一次只读进程查询的最小结果，仅保留状态与进程数量。</summary>
    public sealed class ProcessFactResult
    {
        public ProcessFactStatus Status { get; private set; }
        public int ProcessCount { get; private set; }

        private ProcessFactResult(ProcessFactStatus status, int count)
        {
            Status = status;
            ProcessCount = count;
        }

        public static ProcessFactResult Present(int count)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException("count");
            return new ProcessFactResult(ProcessFactStatus.Present, count);
        }

        public static ProcessFactResult Absent()
        {
            return new ProcessFactResult(ProcessFactStatus.Absent, 0);
        }

        public static ProcessFactResult QueryFailed()
        {
            return new ProcessFactResult(ProcessFactStatus.QueryFailed, 0);
        }

        public static ProcessFactResult StartTimeFailed(int count)
        {
            return new ProcessFactResult(ProcessFactStatus.StartTimeFailed, count < 0 ? 0 : count);
        }

        public static ProcessFactResult Disabled()
        {
            return new ProcessFactResult(ProcessFactStatus.Disabled, 0);
        }

        public static ProcessFactResult Simulation()
        {
            return new ProcessFactResult(ProcessFactStatus.Simulation, 0);
        }
    }

    /// <summary>
    /// 可注入的进程事实来源。默认 Runner 使用 Disabled，避免 fixture 自检读取本机进程；
    /// 正常 UI 使用 Live，模拟模式使用 Simulation。
    /// </summary>
    public interface IProcessFactSource
    {
        ProcessFactResult Read();
    }

    /// <summary>
    /// 唯一允许接触本机进程的实现：只调用 GetProcessesByName("steam") 并读取 StartTime。
    /// 不读取真实 Steam 目录、模块、命令行、用户名或 PID；所有进程对象在 finally 中 Dispose。
    /// </summary>
    public sealed class LiveProcessFactSource : IProcessFactSource
    {
        public ProcessFactResult Read()
        {
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName("steam");
                if (processes.Length == 0) return ProcessFactResult.Absent();

                for (int i = 0; i < processes.Length; i++)
                {
                    Process process = processes[i];
                    if (process == null) return ProcessFactResult.StartTimeFailed(processes.Length);

                    try
                    {
                        // 只验证 StartTime 可读，不保存或输出具体时间。
                        DateTime startTime = process.StartTime;
                        if (startTime == DateTime.MinValue)
                            return ProcessFactResult.StartTimeFailed(processes.Length);
                    }
                    catch (Exception)
                    {
                        return ProcessFactResult.StartTimeFailed(processes.Length);
                    }
                }

                return ProcessFactResult.Present(processes.Length);
            }
            catch (Exception)
            {
                return ProcessFactResult.QueryFailed();
            }
            finally
            {
                if (processes != null)
                {
                    for (int i = 0; i < processes.Length; i++)
                    {
                        if (processes[i] != null) processes[i].Dispose();
                    }
                }
            }
        }
    }

    /// <summary>UI 与测试使用的来源工厂；构造 Live 来源本身不会触发进程查询。</summary>
    public static class ProcessFactSources
    {
        private static readonly IProcessFactSource DefaultSource =
            new FixedProcessFactSource(ProcessFactResult.Disabled());

        private static readonly IProcessFactSource SimulationSource =
            new FixedProcessFactSource(ProcessFactResult.Simulation());

        public static IProcessFactSource Default
        {
            get { return DefaultSource; }
        }

        public static IProcessFactSource Simulation
        {
            get { return SimulationSource; }
        }

        public static IProcessFactSource Live
        {
            get { return new LiveProcessFactSource(); }
        }

        public static IProcessFactSource ForUi(bool simulation)
        {
            return simulation ? SimulationSource : Live;
        }

        private sealed class FixedProcessFactSource : IProcessFactSource
        {
            private readonly ProcessFactResult _result;

            public FixedProcessFactSource(ProcessFactResult result)
            {
                _result = result;
            }

            public ProcessFactResult Read()
            {
                return _result;
            }
        }
    }
}
