using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// E1：Steam 已加载模块的来源路径。只消费注入的模块事实，不自行读取本机进程。
    /// 无进程为 NotApplicable；进程存在且模块可枚举时，仅比较 K1/K2 已知目标模块名，
    /// 并严格判断其来源是否位于调用方选择的 steamRoot 目录边界内。
    /// 任一模块枚举失败、目标模块来源不可读或根目录不可信时一律 Unknown，不能伪装为 Absent。
    /// Basis 只保留计数或通用原因，不含路径、PID、用户名、模块名或异常内容。
    /// </summary>
    public static class LoadedModuleProbe
    {
        public const string E1ItemId = "E1";
        public const string E1ItemName = "Steam 已加载模块的来源路径";
        public const string Group = "加载态";

        public static CheckItem ProbeE1(string steamRoot, IModuleFactSource source)
        {
            var item = new CheckItem(E1ItemId, E1ItemName, Group, true);
            item.Expected = null;

            if (source == null) return Unknown(item, "模块事实来源不可用");

            ModuleFactResult facts;
            try
            {
                facts = source.Read();
            }
            catch (Exception)
            {
                return Unknown(item, "模块查询失败");
            }

            if (facts == null) return Unknown(item, "模块事实不可用");

            switch (facts.Status)
            {
                case ModuleFactStatus.NotRunning:
                    item.App = Applicability.NotApplicable;
                    item.Result = CheckResult.Unknown;
                    item.Evi = Evidence.Unknown;
                    item.Basis = "Steam 未运行，模块来源不适用";
                    return item;

                case ModuleFactStatus.Disabled:
                    return Unknown(item, "未注入模块事实来源");

                case ModuleFactStatus.Simulation:
                    return Unknown(item, "模拟模式不检测本机进程模块");

                case ModuleFactStatus.QueryFailed:
                    return Unknown(item, "模块枚举失败");

                case ModuleFactStatus.Available:
                    return EvaluateAvailable(item, steamRoot, facts.Modules);

                default:
                    return Unknown(item, "模块事实状态未知");
            }
        }

        private static CheckItem EvaluateAvailable(
            CheckItem item, string steamRoot, IReadOnlyList<ModuleFact> modules)
        {
            string rootWithSeparator;
            string rootReason;
            if (!TryTrustedRoot(steamRoot, out rootWithSeparator, out rootReason))
                return Unknown(item, rootReason);

            if (modules == null) return Unknown(item, "模块事实不可用");

            int knownTargets = 0;
            int fromRoot = 0;
            int sourceUnavailable = 0;

            foreach (ModuleFact module in modules)
            {
                if (module == null || string.IsNullOrWhiteSpace(module.Name))
                    return Unknown(item, "模块事实不可用");
                if (!ModuleFactSource.IsTargetName(module.Name)) continue;

                knownTargets++;
                string fullModulePath;
                if (!TryFullPath(module.SourcePath, out fullModulePath))
                {
                    sourceUnavailable++;
                    continue;
                }

                if (fullModulePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                    fromRoot++;
            }

            if (sourceUnavailable > 0)
                return Unknown(item, "目标模块来源不可读");

            if (fromRoot > 0)
            {
                item.Result = CheckResult.Present;
                item.Evi = Evidence.Verified;
                item.Basis = "来自所选 Steam 根的已知目标模块 " + fromRoot + " 个";
                return item;
            }

            item.Result = CheckResult.Absent;
            item.Evi = Evidence.Verified;
            item.Basis = knownTargets == 0
                ? "未发现已知目标模块"
                : "已知目标模块 " + knownTargets + " 个，均不在所选 Steam 根";
            return item;
        }

        private static bool TryTrustedRoot(
            string steamRoot, out string rootWithSeparator, out string reason)
        {
            rootWithSeparator = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                reason = "Steam 根路径为空";
                return false;
            }

            string fullRoot;
            try
            {
                if (!Path.IsPathRooted(steamRoot))
                {
                    reason = "Steam 根路径不是绝对路径";
                    return false;
                }

                fullRoot = Path.GetFullPath(steamRoot);
                if (!string.Equals(Path.GetPathRoot(steamRoot), Path.GetPathRoot(fullRoot),
                    StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Steam 根路径不是绝对路径";
                    return false;
                }
                FileAttributes attributes = File.GetAttributes(fullRoot);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    reason = "Steam 根路径不是目录";
                    return false;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "Steam 根路径是重解析点，来源比较不可信";
                    return false;
                }
            }
            catch (FileNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "Steam 根目录不可读";
                return false;
            }
            catch (SecurityException)
            {
                reason = "Steam 根目录不可读";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长";
                return false;
            }
            catch (IOException)
            {
                reason = "读取 Steam 根目录失败";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径不可信";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径不可信";
                return false;
            }

            rootWithSeparator = WithTrailingSeparator(fullRoot);
            return true;
        }

        private static bool TryFullPath(string path, out string fullPath)
        {
            fullPath = null;
            if (string.IsNullOrWhiteSpace(path)) return false;

            try
            {
                if (!Path.IsPathRooted(path)) return false;
                fullPath = Path.GetFullPath(path);
                if (!string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(fullPath),
                    StringComparison.OrdinalIgnoreCase)) return false;
                return true;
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
            catch (SecurityException)
            {
                return false;
            }
        }

        private static string WithTrailingSeparator(string path)
        {
            if (path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                || path.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                return path;
            }
            return path + Path.DirectorySeparatorChar;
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
