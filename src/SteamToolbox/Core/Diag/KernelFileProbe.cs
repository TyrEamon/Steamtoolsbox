using System;
using System.IO;
using System.Security;
using System.Text;

namespace SteamToolbox.Core.Diag
{
    /// <summary>K3 的配置配对态；Unknown 表示至少一侧无法确认，不能当成“仅启用”。</summary>
    public enum K3PairState
    {
        BothAbsent,
        EnabledOnly,
        DisabledOnly,
        BothPresent,
        Unknown
    }

    public sealed class K3ProbeResult
    {
        public CheckItem Item;
        public K3PairState PairState;
    }

    /// <summary>
    /// K1/K2/K3 只读文件事实探测。只读取文件元数据，不写盘。
    /// 不使用 File.Exists，以保留“不存在”与“无权限/IO 失败”的区别。
    /// 本切片不携带 Expected，符合性由上层根据期望 profile 计算。
    /// </summary>
    public static class KernelFileProbe
    {
        public const string ItemId = "K1";
        public const string ItemName = "根目录注入器 XInput1_4.dll";
        public const string ItemGroup = "内核二进制";
        public const string InjectorFileName = "XInput1_4.dll";

        public const string K2ItemId = "K2";
        public const string K2ItemName = @"OST 三件套（bin\dwmapi.dll / winmm.dll / OpenSteamTool.dll）";

        public const string K3ItemId = "K3";
        public const string K3ItemName = "opensteamtool.toml / .off 配对状态";
        public const string OpenSteamToolTomlFileName = "opensteamtool.toml";
        public const string OpenSteamToolTomlOffFileName = "opensteamtool.toml.off";

        // K2 固定检测顺序：bin\dwmapi.dll、根目录 winmm.dll、根目录 OpenSteamTool.dll。
        private static readonly string[] OstRelativePaths =
        {
            @"bin\dwmapi.dll",
            "winmm.dll",
            "OpenSteamTool.dll"
        };

        public static CheckItem ProbeK1(string steamRoot)
        {
            var item = new CheckItem(ItemId, ItemName, ItemGroup, true);

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Unknown(item, "Steam 根路径为空，无法探测");
            }

            string path;
            string reason;
            if (!TryCombine(steamRoot, InjectorFileName, out path, out reason))
            {
                return Unknown(item, reason);
            }

            FileFact fact = InspectFile(path, null, "同名路径是目录而非文件，无法判定为注入器文件");
            switch (fact.Result)
            {
                case CheckResult.Present:
                    item.Result = CheckResult.Present;
                    item.Evi = Evidence.Verified;
                    item.Basis = string.Format("只读探测：{0} 存在，大小 {1} 字节", InjectorFileName, fact.Size);
                    return item;
                case CheckResult.Absent:
                    item.Result = CheckResult.Absent;
                    item.Evi = Evidence.Verified;
                    item.Basis = string.Format("只读探测：{0} 不存在", InjectorFileName);
                    return item;
                default:
                    return Unknown(item, fact.Detail);
            }
        }

        /// <summary>
        /// K2 恒 Applicable，逐路径记录事实；任一存在即 Present，三路径明确不存在才 Absent。
        /// 部分命中只写“命中 n/3”，不表述为完整三件套；Expected 留空。
        /// </summary>
        public static CheckItem ProbeK2(string steamRoot)
        {
            var item = new CheckItem(K2ItemId, K2ItemName, ItemGroup, true);
            item.App = Applicability.Applicable;

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return UnknownK2(item, "Steam 根路径为空，无法探测");
            }

            // 先用只读属性确认根目录本身；根缺失/不可访问仍为 Unknown，
            // 不能把“bin 子目录缺失”与“根目录不存在”混为一谈。
            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return UnknownK2(item, rootReason);
            }

            var facts = new FileFact[OstRelativePaths.Length];
            for (int i = 0; i < OstRelativePaths.Length; i++)
            {
                string path;
                string reason;
                if (!TryCombine(steamRoot, OstRelativePaths[i], out path, out reason))
                {
                    facts[i] = UnknownFact(reason);
                    continue;
                }

                facts[i] = InspectFile(path, steamRoot, "同名路径是目录而非文件，无法判定为文件");
            }

            int present = 0;
            int unknown = 0;
            foreach (var fact in facts)
            {
                if (fact.Result == CheckResult.Present) present++;
                else if (fact.Result == CheckResult.Unknown) unknown++;
            }

            item.Basis = BuildK2Basis(facts, present, unknown);
            if (present > 0)
            {
                item.Result = CheckResult.Present;
                item.Evi = Evidence.Verified;
            }
            else if (unknown > 0)
            {
                item.Result = CheckResult.Unknown;
                item.Evi = Evidence.Unknown;
            }
            else
            {
                item.Result = CheckResult.Absent;
                item.Evi = Evidence.Verified;
            }

            return item;
        }

        /// <summary>
        /// K3 只读配对探测：只回答配置痕迹的存在性，不推断实际加载或当前生效。
        /// 两路径任一存在 -> Present；均明确不存在 -> Absent；无 Present 且有 Unknown -> Unknown。
        /// </summary>
        public static K3ProbeResult ProbeK3(string steamRoot)
        {
            var item = new CheckItem(K3ItemId, K3ItemName, ItemGroup, true);
            item.App = Applicability.Applicable;
            var result = new K3ProbeResult { Item = item, PairState = K3PairState.Unknown };

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return UnknownK3(result, "Steam 根路径为空，无法探测");
            }

            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return UnknownK3(result, rootReason);
            }

            string tomlPath;
            string offPath;
            string reason;
            if (!TryCombine(steamRoot, OpenSteamToolTomlFileName, out tomlPath, out reason))
            {
                return UnknownK3(result, reason);
            }
            if (!TryCombine(steamRoot, OpenSteamToolTomlOffFileName, out offPath, out reason))
            {
                return UnknownK3(result, reason);
            }

            FileFact toml = InspectFile(tomlPath, steamRoot,
                "同名路径是目录而非文件，无法判定为启用配置");
            FileFact off = InspectFile(offPath, steamRoot,
                "同名路径是目录而非文件，无法判定为停用配置");

            result.PairState = DetermineK3PairState(toml.Result, off.Result);
            item.Basis = BuildK3Basis(result.PairState, toml, off);

            if (toml.Result == CheckResult.Present || off.Result == CheckResult.Present)
            {
                item.Result = CheckResult.Present;
                item.Evi = Evidence.Verified;
            }
            else if (toml.Result == CheckResult.Unknown || off.Result == CheckResult.Unknown
                || toml.Result == CheckResult.Pending || off.Result == CheckResult.Pending)
            {
                item.Result = CheckResult.Unknown;
                item.Evi = Evidence.Unknown;
            }
            else
            {
                item.Result = CheckResult.Absent;
                item.Evi = Evidence.Verified;
            }

            return result;
        }

        private static K3ProbeResult UnknownK3(K3ProbeResult result, string reason)
        {
            FileFact unknown = UnknownFact(reason);
            result.PairState = K3PairState.Unknown;
            result.Item.Result = CheckResult.Unknown;
            result.Item.Evi = Evidence.Unknown;
            result.Item.Basis = BuildK3Basis(K3PairState.Unknown, unknown, unknown);
            return result;
        }

        private static K3PairState DetermineK3PairState(CheckResult toml, CheckResult off)
        {
            if (toml == CheckResult.Unknown || off == CheckResult.Unknown
                || toml == CheckResult.Pending || off == CheckResult.Pending)
            {
                return K3PairState.Unknown;
            }
            if (toml == CheckResult.Present)
            {
                return off == CheckResult.Present ? K3PairState.BothPresent : K3PairState.EnabledOnly;
            }
            if (off == CheckResult.Present)
            {
                return K3PairState.DisabledOnly;
            }
            return K3PairState.BothAbsent;
        }

        private static string BuildK3Basis(K3PairState state, FileFact toml, FileFact off)
        {
            var sb = new StringBuilder();
            sb.Append("K3 配对态：").Append(K3PairStateText(state));
            if (state == K3PairState.BothPresent)
            {
                sb.Append("（配对冲突，不推断当前生效）");
            }
            else if (state == K3PairState.EnabledOnly || state == K3PairState.DisabledOnly)
            {
                sb.Append("（不推断实际加载）");
            }
            sb.Append("；").Append(OpenSteamToolTomlFileName).Append("=").Append(FactText(toml));
            sb.Append("；").Append(OpenSteamToolTomlOffFileName).Append("=").Append(FactText(off));
            return sb.ToString();
        }

        private static string K3PairStateText(K3PairState state)
        {
            switch (state)
            {
                case K3PairState.BothAbsent: return "均不存在";
                case K3PairState.EnabledOnly: return "仅启用配置";
                case K3PairState.DisabledOnly: return "仅停用配置";
                case K3PairState.BothPresent: return "两者同时存在";
                default: return "无法检测";
            }
        }

        private static CheckItem UnknownK2(CheckItem item, string reason)
        {
            var facts = new FileFact[OstRelativePaths.Length];
            for (int i = 0; i < facts.Length; i++)
            {
                facts[i] = UnknownFact(reason);
            }

            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = BuildK2Basis(facts, 0, facts.Length);
            return item;
        }

        private static string BuildK2Basis(FileFact[] facts, int present, int unknown)
        {
            var sb = new StringBuilder();
            sb.Append("K2 逐路径：");
            for (int i = 0; i < facts.Length; i++)
            {
                if (i > 0) sb.Append("；");
                sb.Append(OstRelativePaths[i]).Append("=").Append(FactText(facts[i]));
            }
            sb.Append("；命中 ").Append(present).Append("/3");
            if (unknown > 0)
            {
                sb.Append("，未知 ").Append(unknown);
            }
            return sb.ToString();
        }

        private static string FactText(FileFact fact)
        {
            switch (fact.Result)
            {
                case CheckResult.Present: return "存在";
                case CheckResult.Absent: return "不存在";
                default: return "未知（" + fact.Detail + "）";
            }
        }

        private static bool TryCombine(string root, string relative, out string path, out string reason)
        {
            path = null;
            reason = null;
            try
            {
                path = Path.Combine(root, relative);
                return true;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效，无法探测";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持，无法探测";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "探测路径过长（PathTooLongException）";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限构造探测路径";
                return false;
            }
        }

        private static bool TryCheckRoot(string root, out string reason)
        {
            reason = null;
            try
            {
                FileAttributes attributes = File.GetAttributes(root);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    reason = "Steam 根路径不是目录，无法探测";
                    return false;
                }
                return true;
            }
            catch (FileNotFoundException)
            {
                reason = "Steam 根目录不存在，无法探测";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                reason = "Steam 根目录不存在或路径无效，无法探测";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限访问 Steam 根目录（UnauthorizedAccessException）";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长（PathTooLongException）";
                return false;
            }
            catch (IOException)
            {
                reason = "读取 Steam 根目录失败（IOException）";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持（NotSupportedException）";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限访问 Steam 根目录（SecurityException）";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效（ArgumentException）";
                return false;
            }
        }

        private static FileFact InspectFile(string path, string knownRoot, string directoryReason)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return UnknownFact(directoryReason);
                }

                long size = new FileInfo(path).Length;
                return new FileFact { Result = CheckResult.Present, Size = size };
            }
            catch (FileNotFoundException)
            {
                return new FileFact { Result = CheckResult.Absent };
            }
            catch (DirectoryNotFoundException)
            {
                if (knownRoot != null)
                {
                    string rootReason;
                    if (TryCheckRoot(knownRoot, out rootReason))
                    {
                        // 根目录仍可读，说明只是 bin 等子目录缺失，目标文件明确不存在。
                        return new FileFact { Result = CheckResult.Absent };
                    }
                    return UnknownFact("Steam 根目录在探测过程中不可用：" + rootReason);
                }
                return UnknownFact("Steam 根目录不存在或路径无效，无法确认是未部署还是路径配置错误");
            }
            catch (UnauthorizedAccessException)
            {
                return UnknownFact("无权限读取文件元数据（UnauthorizedAccessException）");
            }
            catch (PathTooLongException)
            {
                return UnknownFact("探测路径过长（PathTooLongException）");
            }
            catch (IOException)
            {
                return UnknownFact("读取文件元数据失败（IOException）");
            }
            catch (NotSupportedException)
            {
                return UnknownFact("探测路径格式不受支持（NotSupportedException）");
            }
            catch (SecurityException)
            {
                return UnknownFact("无权限读取文件元数据（SecurityException）");
            }
            catch (ArgumentException)
            {
                return UnknownFact("探测路径无效（ArgumentException）");
            }
        }

        private static FileFact UnknownFact(string reason)
        {
            return new FileFact { Result = CheckResult.Unknown, Detail = reason };
        }

        private static CheckItem Unknown(CheckItem item, string reason)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = "探测失败：" + reason;
            return item;
        }

        private sealed class FileFact
        {
            public CheckResult Result;
            public long Size;
            public string Detail;
        }
    }
}
