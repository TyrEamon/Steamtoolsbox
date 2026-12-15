using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Switching
{
    /// <summary>只读路径探测；故意不提供写入、移动、复制或进程方法。</summary>
    public interface ISwitchPathProbe
    {
        bool FileExists(string path);
        bool DirectoryExists(string path);
    }

    /// <summary>产品运行时使用的只读路径探针；不创建、修改或删除任何文件。</summary>
    public sealed class SwitchFileSystemProbe : ISwitchPathProbe
    {
        public bool FileExists(string path)
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        public bool DirectoryExists(string path)
        {
            return !string.IsNullOrEmpty(path) && Directory.Exists(path);
        }
    }

    /// <summary>
    /// 根据三个目标预设生成只读切换计划。模型不调用文件写入/移动/复制/进程 API；
    /// 所有路径都由用户选择的 Steam 根目录拼接，产品内没有开发机绝对路径。
    /// </summary>
    public static class SwitchPlanBuilder
    {
        private const string ConfigRelative = "config";
        private const string StLuaRelative = @"config\st-plug-in";
        private const string OstLuaRelative = @"config\lua";
        private const string ParkLuaRelative = @"config\_st_parked\lua";
        private const string ParkMainManifestRelative = @"config\_st_parked\manifest_main";
        private const string ParkCfgManifestRelative = @"config\_st_parked\manifest_cfg";
        private const string ParkOstRelative = @"config\_st_parked\ost";
        private const string ParkOstLuaRelative = @"config\_st_parked\ost\lua";
        private const string ParkInjectorRelative = @"config\_st_parked\XInput1_4.dll";
        private const string ConfigVdfRelative = @"config\config.vdf";
        private const string TomlName = "opensteamtool.toml";
        private const string TomlOffName = "opensteamtool.toml.off";

        private static readonly string[] OstFiles =
        {
            @"bin\dwmapi.dll",
            "winmm.dll",
            "OpenSteamTool.dll"
        };

        public static SwitchPlan Build(
            SwitchPreset preset,
            string steamRoot,
            string ostSourceRoot,
            ISwitchPathProbe probe)
        {
            var steps = new List<SwitchPlanStep>();
            var blockers = new List<string>();
            var notices = new List<string>();
            if (probe == null) probe = new MissingSwitchPathProbe();
            AddCommonNotices(notices);

            string rootFull;
            string rootReason;
            bool rootPathValid = TryRootPath(steamRoot, out rootFull, out rootReason);
            if (!rootPathValid)
            {
                AddBlocker(blockers, rootReason);
            }

            bool rootExists = rootPathValid && probe != null && probe.DirectoryExists(rootFull);
            if (rootPathValid && !rootExists)
            {
                AddBlocker(blockers, "Steam 根目录不存在或不可读");
            }

            bool configExists = rootExists && probe.DirectoryExists(Combine(rootFull, ConfigRelative));
            if (rootExists && !configExists)
            {
                AddBlocker(blockers, "config 目录不存在，无法执行目录级快照");
            }

            AddSnapshotStep(steps);

            if (preset == SwitchPreset.Main)
            {
                AddMainSteps(steps, blockers, notices, rootFull, rootExists, probe);
            }
            else if (preset == SwitchPreset.AltSt)
            {
                AddAltStSteps(steps, blockers, notices, rootFull, rootExists, probe);
            }
            else
            {
                AddAltOstSteps(steps, blockers, notices, rootFull, ostSourceRoot, rootExists, probe);
            }

            return new SwitchPlan(
                preset,
                SwitchPresets.Display(preset),
                steps,
                BuildPreconditions(),
                blockers,
                notices);
        }

        private static void AddMainSteps(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            AddStInjector(steps, notices, rootFull, rootExists, probe, SwitchAction.MoveOut);
            AddStLuaMove(steps, notices, rootFull, rootExists, probe, true);
            AddManifestMoves(steps, blockers, notices, rootFull, rootExists, probe, true);
            AddOstTripletMoves(steps, rootFull, rootExists, probe);
            AddOstLuaMove(steps, notices, rootFull, rootExists, probe);
            AddTomlStep(steps, blockers, notices, rootFull, rootExists, probe, false);
            AddConfigTraceStep(steps, blockers, notices, rootFull, rootExists, probe, SwitchPreset.Main);
        }

        private static void AddAltStSteps(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            AddStInjector(steps, notices, rootFull, rootExists, probe, SwitchAction.MoveIn);
            AddStLuaMove(steps, notices, rootFull, rootExists, probe, false);
            AddManifestMoves(steps, blockers, notices, rootFull, rootExists, probe, false);
            AddOstTripletMoves(steps, rootFull, rootExists, probe);
            AddTomlStep(steps, blockers, notices, rootFull, rootExists, probe, false);
            AddConfigTraceStep(steps, blockers, notices, rootFull, rootExists, probe, SwitchPreset.AltSt);
            AddNotice(notices, "旧脚本 small 分支不搬 config\\lua；本预览不把该目录列入移动计划。");
        }

        private static void AddAltOstSteps(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            string ostSourceRoot,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            AddStInjector(steps, notices, rootFull, rootExists, probe, SwitchAction.MoveOut);

            string ostRootFull = null;
            if (!string.IsNullOrWhiteSpace(ostSourceRoot))
            {
                string reason;
                if (!TryRootPath(ostSourceRoot, out ostRootFull, out reason))
                {
                    AddBlocker(blockers, "OST 注入源目录不是完整绝对路径");
                    ostRootFull = null;
                }
                else if (!probe.DirectoryExists(ostRootFull))
                {
                    AddBlocker(blockers, "OST 注入源目录不存在或不可读");
                }
            }

            AddOstTripletCopies(steps, blockers, notices, rootFull, ostRootFull, rootExists, probe);
            AddTomlStep(steps, blockers, notices, rootFull, rootExists, probe, true);
            AddOstLuaCopies(steps, notices, rootFull, rootExists, probe);
            AddConfigTraceStep(steps, blockers, notices, rootFull, rootExists, probe, SwitchPreset.AltOst);

            AddNotice(notices, "旧脚本 ost 分支不移动 manifest；本预览不把 manifest 列入 OST 计划。");
            AddNotice(notices, "旧脚本 ost 分支只投放 dwmapi.dll/OpenSteamTool.dll；权威 K2 将 winmm.dll 列入三件套，本预览按 docs 列出并标记待确认。");
            if (string.IsNullOrWhiteSpace(ostSourceRoot))
                AddNotice(notices, "未提供 OST 注入源目录；预览只使用暂存区候选，不猜测外部路径。");
        }

        private static void AddSnapshotStep(IList<SwitchPlanStep> steps)
        {
            steps.Add(new SwitchPlanStep(
                SwitchArea.Snapshot,
                SwitchAction.SnapshotDirectory,
                null,
                @"config\",
                true,
                "ARCHITECTURE §7：切换模式取 config 目录级快照；预览不创建快照"));
        }

        private static void AddStInjector(
            IList<SwitchPlanStep> steps,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            SwitchAction action)
        {
            string target = "XInput1_4.dll";
            string park = ParkInjectorRelative;
            if (action == SwitchAction.MoveOut)
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.StInjector,
                    SwitchAction.MoveOut,
                    target,
                    park,
                    false,
                    "若存在则移出；不存在不视为失败"));
                return;
            }

            bool parked = rootExists && probe.FileExists(Combine(rootFull, park));
            steps.Add(new SwitchPlanStep(
                SwitchArea.StInjector,
                SwitchAction.MoveIn,
                park,
                target,
                false,
                parked ? "从暂存区放回，执行前需确认版本" : "暂存区没有 DLL；旧脚本提示 SteamTools 启动时可重建"));
            if (!parked) AddNotice(notices, "暂存区没有 XInput1_4.dll；小号-ST 可能依赖 SteamTools 启动时重建。");
        }

        private static void AddStLuaMove(
            IList<SwitchPlanStep> steps,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            bool moveOut)
        {
            string source = StLuaRelative + @"\*.lua";
            string park = ParkLuaRelative + @"\*.lua";
            bool sourceExists = rootExists && probe.DirectoryExists(Combine(rootFull, StLuaRelative));
            bool parkExists = rootExists && probe.DirectoryExists(Combine(rootFull, ParkLuaRelative));
            if (moveOut)
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.StLua,
                    SwitchAction.MoveOut,
                    source,
                    park,
                    false,
                    sourceExists ? "只移动 lua 清单文件" : "st-plug-in 目录不存在，无 ST lua 可搬"));
                if (!sourceExists) AddNotice(notices, "未发现 config\\st-plug-in 目录；大号计划没有 ST lua 可移出。");
            }
            else
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.StLua,
                    SwitchAction.MoveIn,
                    park,
                    source,
                    false,
                    parkExists ? "放回 st-plug-in" : "暂存区没有 ST lua；保留现状"));
                if (!parkExists) AddNotice(notices, "暂存区没有 ST lua；小号-ST 保留当前 st-plug-in 内容。");
            }
        }

        private static void AddManifestMoves(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            bool moveOut)
        {
            AddNotice(notices, "manifest 按 lua→addappid 白名单逐文件搬移；不整目录移动 depotcache。");
            AddManifestMove(steps, notices, rootFull, rootExists, probe, moveOut,
                "depotcache", ParkMainManifestRelative);
            AddManifestMove(steps, notices, rootFull, rootExists, probe, moveOut,
                @"config\depotcache", ParkCfgManifestRelative);
        }

        private static void AddManifestMove(
            IList<SwitchPlanStep> steps,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            bool moveOut,
            string mainDirectory,
            string parkRelative)
        {
            string mainPath = Combine(rootFull, mainDirectory);
            string parkPath = Combine(rootFull, parkRelative);
            bool relevantExists = moveOut
                ? rootExists && probe.DirectoryExists(mainPath)
                : rootExists && probe.DirectoryExists(parkPath);
            if (!relevantExists)
            {
                AddNotice(notices, moveOut
                    ? "未发现 " + mainDirectory + " 的来源目录；计划不报错，但无 manifest 可搬。"
                    : "暂存区没有 " + parkRelative + "；计划保留现状。");
            }

            steps.Add(new SwitchPlanStep(
                SwitchArea.Manifest,
                moveOut ? SwitchAction.MoveOut : SwitchAction.MoveIn,
                moveOut ? mainDirectory + @"\[待识别的假入库清单]" : parkRelative + @"\[待识别的假入库清单]",
                moveOut ? parkRelative + @"\[待识别的假入库清单]" : mainDirectory + @"\[待识别的假入库清单]",
                true,
                "必须先生成逐文件白名单；绝不能移动目录中的全部清单"));
        }

        private static void AddOstTripletMoves(
            IList<SwitchPlanStep> steps,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            foreach (string file in OstFiles)
            {
                string leaf = Path.GetFileName(file);
                string park = ParkOstRelative + @"\" + leaf;
                bool present = rootExists && probe.FileExists(Combine(rootFull, file));
                steps.Add(new SwitchPlanStep(
                    SwitchArea.OstTriplet,
                    SwitchAction.MoveOut,
                    file,
                    park,
                    false,
                    present ? "若存在则移出，ST/OST 不并存" : "目标位置未发现该组件，按现状跳过"));
            }
        }

        private static void AddOstTripletCopies(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            string ostRootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            foreach (string file in OstFiles)
            {
                AddOstCopy(steps, blockers, notices, rootFull, ostRootFull, rootExists, probe, file, file);
            }
            AddNotice(notices, "winmm.dll 的来源与旧脚本不一致，执行前需确认源目录或目标现状。");
        }

        private static void AddOstCopy(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            string ostRootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            string targetRelative,
            string sourceRelative)
        {
            string leaf = Path.GetFileName(targetRelative);
            string parkFull = Combine(rootFull, ParkOstRelative + @"\" + leaf);
            bool targetExists = rootExists && probe.FileExists(Combine(rootFull, targetRelative));
            bool parkExists = rootExists && probe.DirectoryExists(Combine(rootFull, ParkOstRelative))
                && probe.FileExists(parkFull);
            bool sourceExists = !string.IsNullOrEmpty(ostRootFull)
                && probe.FileExists(Combine(ostRootFull, sourceRelative));

            string sourceLabel = null;
            if (targetExists)
                sourceLabel = "目标已存在";
            else if (parkExists)
                sourceLabel = "暂存区";
            else if (sourceExists)
                sourceLabel = "配置的 OST 源";
            else
            {
                sourceLabel = "未解析源";
                if (string.IsNullOrEmpty(ostRootFull))
                    AddBlocker(blockers, "OST 注入源目录未配置：" + leaf);
                else
                    AddBlocker(blockers, "OST 必需源缺失：" + leaf);
                AddNotice(notices, "执行前需要配置 OST 源目录，或确认暂存区已有 " + leaf + "。");
            }

            steps.Add(new SwitchPlanStep(
                SwitchArea.OstTriplet,
                targetExists ? SwitchAction.Keep : SwitchAction.CopyIn,
                sourceLabel,
                targetRelative,
                !targetExists,
                targetExists ? "目标已存在；执行时需确认版本/哈希" : "复制/投放到目标"));
        }

        private static void AddOstLuaMove(
            IList<SwitchPlanStep> steps,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            bool exists = rootExists && probe.DirectoryExists(Combine(rootFull, OstLuaRelative));
            if (!exists)
            {
                AddNotice(notices, "未发现 config\\lua 目录；没有 OST lua 可移出。");
            }
            steps.Add(new SwitchPlanStep(
                SwitchArea.OstLua,
                SwitchAction.MoveOut,
                OstLuaRelative + @"\*.lua",
                ParkOstLuaRelative + @"\*.lua",
                false,
                "移出 OST lua，避免大号启动时被 OST 读取"));
        }

        private static void AddOstLuaCopies(
            IList<SwitchPlanStep> steps,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe)
        {
            string[] sources =
            {
                StLuaRelative,
                ParkLuaRelative,
                ParkOstLuaRelative
            };
            foreach (string source in sources)
            {
                bool exists = rootExists && probe.DirectoryExists(Combine(rootFull, source));
                if (!exists)
                    AddNotice(notices, "未发现 " + source + "；该来源没有 lua 可复制。");
                steps.Add(new SwitchPlanStep(
                    SwitchArea.OstLua,
                    SwitchAction.CopyIn,
                    source + @"\*.lua",
                    OstLuaRelative + @"\*.lua",
                    false,
                    "复制到 config\\lua，不移动源目录"));
            }
        }

        private static void AddTomlStep(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            bool enableOst)
        {
            bool toml = rootExists && probe.FileExists(Combine(rootFull, TomlName));
            bool off = rootExists && probe.FileExists(Combine(rootFull, TomlOffName));
            if (toml && off)
                AddNotice(notices, "opensteamtool.toml 与 .off 同时存在；执行前需确认开关状态，预览不猜测。");

            if (enableOst)
            {
                if (toml)
                {
                    steps.Add(new SwitchPlanStep(
                        SwitchArea.TomlSwitch, SwitchAction.Keep, null, TomlName, false,
                        "保持开启（HM 写 config\\lua）"));
                }
                else if (off)
                {
                    steps.Add(new SwitchPlanStep(
                        SwitchArea.TomlSwitch, SwitchAction.Rename, TomlOffName, TomlName, false,
                        "从 .off 恢复开启"));
                }
                else
                {
                    steps.Add(new SwitchPlanStep(
                        SwitchArea.TomlSwitch, SwitchAction.Rename, TomlOffName, TomlName, true,
                        "缺少 toml 与 .off，无法建立 OST 开关"));
                    AddBlocker(blockers, "未发现 opensteamtool.toml 或 .off，OST 开关来源缺失");
                }
                return;
            }

            if (toml)
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.TomlSwitch, SwitchAction.Rename, TomlName, TomlOffName, false,
                    "停用 toml，HM 改判 SteamTools（写 st-plug-in）"));
            }
            else if (off)
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.TomlSwitch, SwitchAction.Keep, null, TomlOffName, false,
                    "toml 已停用"));
            }
            else
            {
                steps.Add(new SwitchPlanStep(
                    SwitchArea.TomlSwitch, SwitchAction.Rename, TomlName, TomlOffName, false,
                    "两个开关文件都不存在；计划保留此动作供执行前确认"));
                AddNotice(notices, "未发现 opensteamtool.toml 或 .off；不猜测 HM 的默认判定。");
            }
        }

        private static void AddConfigTraceStep(
            IList<SwitchPlanStep> steps,
            IList<string> blockers,
            IList<string> notices,
            string rootFull,
            bool rootExists,
            ISwitchPathProbe probe,
            SwitchPreset preset)
        {
            if (preset == SwitchPreset.Main)
            {
                bool configExists = rootExists
                    && probe.FileExists(Combine(rootFull, ConfigVdfRelative));
                if (!configExists)
                    AddBlocker(blockers, "config.vdf 不存在，无法清理配置痕迹");
                steps.Add(new SwitchPlanStep(
                    SwitchArea.ConfigTrace,
                    SwitchAction.Scrub,
                    null,
                    ConfigVdfRelative,
                    true,
                    "需使用已审计的 C# 结构化清理；appid 列表执行时确认，不硬编码，不调用 st_scrub.py"));
                if (!configExists)
                    AddNotice(notices, "config.vdf 缺失；大号计划无法摘除假入库钥匙。");
                return;
            }

            if (preset == SwitchPreset.AltSt)
            {
                AddBlocker(blockers, "小号配置恢复来源尚未选择并验证为 BackupRef");
                AddNotice(notices, "旧脚本的暂存快照不能作为恢复来源；只允许使用本产品校验过的备份。");
                steps.Add(new SwitchPlanStep(
                    SwitchArea.ConfigTrace,
                    SwitchAction.Restore,
                    "已校验的配置备份（待选择）",
                    ConfigVdfRelative,
                    true,
                    "仅接受 BackupStore 签发的 BackupRef，执行前必须再校验"));
                return;
            }

            steps.Add(new SwitchPlanStep(
                SwitchArea.ConfigTrace,
                SwitchAction.Keep,
                null,
                ConfigVdfRelative,
                false,
                "旧脚本 ost 分支不处理配置痕迹；本预览不写 config.vdf"));
        }

        private static IList<string> BuildPreconditions()
        {
            return new List<string>
            {
                "Steam 根目录由用户在设置中选择；预览不显示、也不硬编码盘符。",
                "执行前正常请求退出 Steam 与 SteamTools；不自动强杀进程。",
                "任何写操作前对 config\\ 做目录级恢复快照；快照失败即中止。",
                "本预览只读；不写入、不移动、不复制、不改名、不启动或结束进程。",
                "不自动保存期望 profile；本预览也不读取 state.json。"
            };
        }

        private static void AddCommonNotices(IList<string> notices)
        {
            AddNotice(notices, "路径冲突待确认：旧脚本使用 config\\stplug-in，权威 docs 使用 config\\st-plug-in；本预览按 docs。");
            AddNotice(notices, "暂存区布局待确认：本预览沿用旧脚本 config\\_st_parked 的相对布局，正式执行前需设计事务/快照路径。");
            AddNotice(notices, "旧脚本暂存的配置文件不是本产品备份；小号-ST 恢复必须选择并验证 BackupRef。");
            AddNotice(notices, "lua 通配符仅用于预览；manifest 必须先逐文件识别，不能移动目录中的全部清单。");
            AddNotice(notices, "预览只做存在性探测，不读取或解析 config.vdf 内容；结构化清理/恢复需在写操作 Preflight 实现。");
            AddNotice(notices, "旧脚本会调用 lua-fix.ps1；INVENTORY 标记 V1.0 不做 lua 转换，本预览不把 lua 规整列入计划。");
            AddNotice(notices, "旧脚本会强制结束进程并调用 st_scrub.py；本预览不执行进程操作或外部脚本，配置痕迹需按 docs 用 C# 实现。");
            AddNotice(notices, "执行前需确认 SteamTools/OST 启动器路径；本预览不读取第三方工具路径。");
        }

        private static bool TryRootPath(string root, out string fullRoot, out string reason)
        {
            fullRoot = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(root))
            {
                reason = "Steam 根目录未配置";
                return false;
            }
            try
            {
                if (!Path.IsPathRooted(root))
                {
                    reason = "Steam 根目录不是完整绝对路径";
                    return false;
                }
                fullRoot = Path.GetFullPath(root);
                if (!string.Equals(
                    Path.GetPathRoot(root), Path.GetPathRoot(fullRoot), StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Steam 根目录不是完整绝对路径";
                    return false;
                }
                return true;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根目录不是完整绝对路径";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根目录不是完整绝对路径";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根目录路径过长";
                return false;
            }
            catch (SecurityException)
            {
                reason = "Steam 根目录不可用";
                return false;
            }
        }

        private static string Combine(string root, string relative)
        {
            if (string.IsNullOrEmpty(root)) return relative;
            return Path.Combine(root, relative.Replace('/', '\\'));
        }

        private static void AddBlocker(IList<string> blockers, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            foreach (string existing in blockers)
                if (string.Equals(existing, reason, StringComparison.Ordinal)) return;
            blockers.Add(reason);
        }

        private static void AddNotice(IList<string> notices, string note)
        {
            if (string.IsNullOrWhiteSpace(note)) return;
            foreach (string existing in notices)
                if (string.Equals(existing, note, StringComparison.Ordinal)) return;
            notices.Add(note);
        }

        private sealed class MissingSwitchPathProbe : ISwitchPathProbe
        {
            public bool FileExists(string path) { return false; }
            public bool DirectoryExists(string path) { return false; }
        }
    }
}
