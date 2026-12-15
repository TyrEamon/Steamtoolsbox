using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using SteamToolbox.Core.State;

namespace SteamToolbox.Core.Diag
{
    /// <summary>一次模块事实查询得到的 E1/E2 结果，保证两项消费同一快照。</summary>
    public sealed class LoadedModuleEvaluation
    {
        public CheckItem E1 { get; private set; }
        public CheckItem E2 { get; private set; }

        public LoadedModuleEvaluation(CheckItem e1, CheckItem e2)
        {
            E1 = e1;
            E2 = e2;
        }
    }

    /// <summary>
    /// E1：Steam 已加载模块的来源路径。只消费注入的模块事实，不自行读取本机进程。
    /// 无进程为 NotApplicable；进程存在且模块可枚举时，仅比较 K1/K2 已知目标模块名，
    /// 并严格判断其来源是否位于调用方选择的 steamRoot 目录边界内。
    /// 任一模块枚举失败、目标模块来源不可读或根目录不可信时一律 Unknown，不能伪装为 Absent。
    /// E2 只在期望 profile=大号、且同一快照的 E1 得到 Verified 的 Present/Absent 时判定一致/偏离。
    /// Basis 只保留计数或通用原因，不含路径、PID、用户名、模块名或异常内容。
    /// </summary>
    public static class LoadedModuleProbe
    {
        public const string E1ItemId = "E1";
        public const string E1ItemName = "Steam 已加载模块的来源路径";
        public const string E2ItemId = "E2";
        public const string E2ItemName = "期望状态 vs 实际加载是否一致";
        public const string Group = "加载态";

        /// <summary>原有 E1 独立入口：保持只读一次模块事实、只返回 E1 的行为。</summary>
        public static CheckItem ProbeE1(string steamRoot, IModuleFactSource source)
        {
            return ProbeE1AndE2(steamRoot, source, ExpectedProfile.Unset).E1;
        }

        /// <summary>
        /// Runner 使用的一次性入口：E1/E2 共享同一 ModuleFactResult，不重复 Read。
        /// E2 仅在大号 profile 且 E1 为 Verified 的确定结果时给出明确一致/偏离。
        /// </summary>
        public static LoadedModuleEvaluation ProbeE1AndE2(
            string steamRoot, IModuleFactSource source, ExpectedProfile expectedProfile)
        {
            CheckItem e1 = NewE1();
            CheckItem e2 = NewE2(expectedProfile);

            if (source == null)
            {
                Unknown(e1, "模块事实来源不可用");
                return Pair(e1, UnknownE2(e2, "模块事实来源不可用"));
            }

            ModuleFactResult facts;
            try
            {
                facts = source.Read();
            }
            catch (Exception)
            {
                Unknown(e1, "模块查询失败");
                return Pair(e1, UnknownE2(e2, "模块查询失败"));
            }

            if (facts == null)
            {
                Unknown(e1, "模块事实不可用");
                return Pair(e1, UnknownE2(e2, "模块事实不可用"));
            }

            switch (facts.Status)
            {
                case ModuleFactStatus.NotRunning:
                    NotApplicableE1(e1);
                    return Pair(e1, NotApplicableE2(e2));

                case ModuleFactStatus.Disabled:
                    Unknown(e1, "未注入模块事实来源");
                    return Pair(e1, UnknownE2(e2, "未注入模块事实来源"));

                case ModuleFactStatus.Simulation:
                    Unknown(e1, "模拟模式不检测本机进程模块");
                    return Pair(e1, UnknownE2(e2, "模拟模式不检测本机进程模块"));

                case ModuleFactStatus.QueryFailed:
                    Unknown(e1, "模块枚举失败");
                    return Pair(e1, UnknownE2(e2, "模块枚举失败"));

                case ModuleFactStatus.Available:
                    e1 = EvaluateAvailable(e1, steamRoot, facts.Modules);
                    return Pair(e1, EvaluateE2(e2, e1, expectedProfile));

                default:
                    Unknown(e1, "模块事实状态未知");
                    return Pair(e1, UnknownE2(e2, "模块事实状态未知"));
            }
        }

        private static CheckItem NewE1()
        {
            var item = new CheckItem(E1ItemId, E1ItemName, Group, true);
            item.Expected = null;
            return item;
        }

        private static CheckItem NewE2(ExpectedProfile expectedProfile)
        {
            var item = new CheckItem(E2ItemId, E2ItemName, Group, true);
            // E2 的期望固定为“一致”；只有大号 profile 才可能建立加载映射。
            item.Expected = expectedProfile == ExpectedProfile.Main
                ? CheckResult.Present
                : (CheckResult?)null;
            return item;
        }

        private static CheckItem EvaluateE2(
            CheckItem e2, CheckItem e1, ExpectedProfile expectedProfile)
        {
            if (e1.App == Applicability.NotApplicable)
                return NotApplicableE2(e2);

            if (expectedProfile == ExpectedProfile.Unset)
                return UnknownE2(e2, "当前期望 profile 未设置，无法核对加载一致性");
            if (expectedProfile != ExpectedProfile.Main)
                return UnknownE2(e2, "当前期望 profile 的加载映射未证实");

            if (!e1.IsChecked || e1.Evi != Evidence.Verified)
                return UnknownE2(e2, "E1 未得到可核对的模块来源");

            e2.Evi = Evidence.Verified;
            if (e1.Result == CheckResult.Present)
            {
                // 大号期望 K1/K2 目标模块不从所选 Steam 根加载；命中即偏离。
                e2.Result = CheckResult.Absent;
                e2.Basis = "实际加载与期望不一致：存在来自所选 Steam 根的已知目标模块";
            }
            else
            {
                e2.Result = CheckResult.Present;
                e2.Basis = "实际加载与期望一致：未发现来自所选 Steam 根的已知目标模块";
            }
            return e2;
        }

        private static LoadedModuleEvaluation Pair(CheckItem e1, CheckItem e2)
        {
            return new LoadedModuleEvaluation(e1, e2);
        }

        private static void NotApplicableE1(CheckItem item)
        {
            item.App = Applicability.NotApplicable;
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = "Steam 未运行，模块来源不适用";
        }

        private static CheckItem NotApplicableE2(CheckItem item)
        {
            item.App = Applicability.NotApplicable;
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Expected = null;
            item.Basis = "Steam 未运行，无法核对实际加载";
            return item;
        }

        private static CheckItem UnknownE2(CheckItem item, string basis)
        {
            item.App = Applicability.Applicable;
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = basis;
            return item;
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
