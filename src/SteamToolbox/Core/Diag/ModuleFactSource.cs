using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;

namespace SteamToolbox.Core.Diag
{
    /// <summary>模块事实的分类；不携带 PID、用户名或异常内容。</summary>
    public enum ModuleFactStatus
    {
        Available,
        NotRunning,
        QueryFailed,
        Disabled,
        Simulation
    }

    /// <summary>一个已加载模块的文件名与来源路径；路径只用于根目录比较，不进入 Basis。</summary>
    public sealed class ModuleFact
    {
        public string Name { get; private set; }
        public string SourcePath { get; private set; }

        public ModuleFact(string name, string sourcePath)
        {
            Name = name;
            SourcePath = sourcePath;
        }
    }

    /// <summary>一次只读模块查询的最小结果。</summary>
    public sealed class ModuleFactResult
    {
        private static readonly IReadOnlyList<ModuleFact> NoModules =
            new ReadOnlyCollection<ModuleFact>(new List<ModuleFact>());

        public ModuleFactStatus Status { get; private set; }
        public IReadOnlyList<ModuleFact> Modules { get; private set; }

        private ModuleFactResult(ModuleFactStatus status, IReadOnlyList<ModuleFact> modules)
        {
            Status = status;
            Modules = modules;
        }

        public static ModuleFactResult Available(IEnumerable<ModuleFact> modules)
        {
            if (modules == null) throw new ArgumentNullException("modules");
            return new ModuleFactResult(
                ModuleFactStatus.Available,
                new ReadOnlyCollection<ModuleFact>(new List<ModuleFact>(modules)));
        }

        public static ModuleFactResult NotRunning()
        {
            return new ModuleFactResult(ModuleFactStatus.NotRunning, NoModules);
        }

        public static ModuleFactResult QueryFailed()
        {
            return new ModuleFactResult(ModuleFactStatus.QueryFailed, NoModules);
        }

        public static ModuleFactResult Disabled()
        {
            return new ModuleFactResult(ModuleFactStatus.Disabled, NoModules);
        }

        public static ModuleFactResult Simulation()
        {
            return new ModuleFactResult(ModuleFactStatus.Simulation, NoModules);
        }
    }

    /// <summary>
    /// 可注入的模块事实来源。默认 Runner 使用 Disabled，避免 fixture 自检读取本机进程；
    /// 正常 UI 使用 Live，模拟模式使用 Simulation。
    /// </summary>
    public interface IModuleFactSource
    {
        ModuleFactResult Read();
    }

    /// <summary>
    /// 唯一允许接触本机进程模块的实现：Process.Modules 只读枚举；
    /// 只保留 K1/K2 已知目标模块名及其来源路径，不读取 PID、用户名、命令行或异常文本。
    /// 所有 Process 对象在 finally 中 Dispose。
    /// </summary>
    public sealed class LiveModuleFactSource : IModuleFactSource
    {
        public ModuleFactResult Read()
        {
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName("steam");
                if (processes == null) return ModuleFactResult.QueryFailed();
                if (processes.Length == 0) return ModuleFactResult.NotRunning();

                var facts = new List<ModuleFact>();
                for (int i = 0; i < processes.Length; i++)
                {
                    Process process = processes[i];
                    if (process == null) return ModuleFactResult.QueryFailed();

                    ProcessModuleCollection modules;
                    try
                    {
                        modules = process.Modules;
                    }
                    catch (Exception)
                    {
                        return ModuleFactResult.QueryFailed();
                    }

                    if (modules == null) return ModuleFactResult.QueryFailed();

                    foreach (ProcessModule module in modules)
                    {
                        if (module == null) return ModuleFactResult.QueryFailed();

                        string name;
                        string sourcePath;
                        try
                        {
                            name = module.ModuleName;
                            if (string.IsNullOrWhiteSpace(name))
                                return ModuleFactResult.QueryFailed();
                            if (!ModuleFactSource.IsTargetName(name)) continue;
                            sourcePath = module.FileName;
                        }
                        catch (Exception)
                        {
                            return ModuleFactResult.QueryFailed();
                        }

                        facts.Add(new ModuleFact(ModuleFactSource.BaseName(name), sourcePath));
                    }
                }

                return ModuleFactResult.Available(facts);
            }
            catch (Exception)
            {
                return ModuleFactResult.QueryFailed();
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
    public static class ModuleFactSources
    {
        private static readonly IModuleFactSource DefaultSource =
            new FixedModuleFactSource(ModuleFactResult.Disabled());

        private static readonly IModuleFactSource SimulationSource =
            new FixedModuleFactSource(ModuleFactResult.Simulation());

        public static IModuleFactSource Default
        {
            get { return DefaultSource; }
        }

        public static IModuleFactSource Simulation
        {
            get { return SimulationSource; }
        }

        public static IModuleFactSource Live
        {
            get { return new LiveModuleFactSource(); }
        }

        public static IModuleFactSource ForUi(bool simulation)
        {
            return simulation ? SimulationSource : Live;
        }

        private sealed class FixedModuleFactSource : IModuleFactSource
        {
            private readonly ModuleFactResult _result;

            public FixedModuleFactSource(ModuleFactResult result)
            {
                _result = result;
            }

            public ModuleFactResult Read()
            {
                return _result;
            }
        }
    }

    /// <summary>K1/K2 已知目标模块名与严格路径辅助；不读取文件。</summary>
    public static class ModuleFactSource
    {
        private static readonly string[] TargetNames =
        {
            KernelFileProbe.InjectorFileName,
            "dwmapi.dll",
            "winmm.dll",
            "OpenSteamTool.dll"
        };

        public static bool IsTargetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;

            string fileName;
            try
            {
                fileName = Path.GetFileName(name);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (PathTooLongException)
            {
                return false;
            }

            foreach (string target in TargetNames)
            {
                if (string.Equals(fileName, target, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static string BaseName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            try
            {
                return Path.GetFileName(name);
            }
            catch (ArgumentException)
            {
                return name;
            }
            catch (NotSupportedException)
            {
                return name;
            }
            catch (PathTooLongException)
            {
                return name;
            }
        }
    }
}
