using System;
using System.Collections.Generic;
using System.IO;
using SteamToolbox.Core.Switching;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 只验证纯数据计划。夹具是内存中的布尔事实，不创建/删除文件，不启动进程。
    /// </summary>
    internal static class SwitchPlanChecks
    {
        public static void Run(Action<string, bool> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-switch-plan-" + Guid.NewGuid().ToString("N"));
            string config = Path.Combine(root, "config");
            var probe = new RecordingProbe();
            probe.AddDirectory(root);
            probe.AddDirectory(config);
            probe.AddFile(Path.Combine(config, "config.vdf"));
            probe.AddFile(Path.Combine(root, "opensteamtool.toml"));

            SwitchPlan main = SwitchPlanBuilder.Build(SwitchPreset.Main, root, null, probe);
            check("切换计划：大号是移出 ST 注入器、OST 三件套和 lua，而不是投放",
                Has(main, SwitchArea.StInjector, SwitchAction.MoveOut)
                && Has(main, SwitchArea.OstTriplet, SwitchAction.MoveOut)
                && Has(main, SwitchArea.StLua, SwitchAction.MoveOut)
                && Has(main, SwitchArea.OstLua, SwitchAction.MoveOut)
                && !Has(main, SwitchArea.OstTriplet, SwitchAction.CopyIn));
            check("切换计划：大号包含目录级快照、toml 关闭和配置痕迹清理",
                Has(main, SwitchArea.Snapshot, SwitchAction.SnapshotDirectory)
                && HasDestination(main, SwitchArea.TomlSwitch, SwitchAction.Rename, "opensteamtool.toml.off")
                && Has(main, SwitchArea.ConfigTrace, SwitchAction.Scrub));
            check("切换计划：未识别假入库清单前阻断，绝不规划移动全部 manifest",
                HasBlocker(main, "逐文件识别假入库 manifest")
                && !main.DisplayText.Contains(@"\*.manifest"));

            SwitchPlan altSt = SwitchPlanBuilder.Build(SwitchPreset.AltSt, root, null, probe);
            check("切换计划：小号-ST 从小号暂存区移回 ST 注入器、lua 和 manifest",
                Has(altSt, SwitchArea.StInjector, SwitchAction.MoveIn)
                && Has(altSt, SwitchArea.StLua, SwitchAction.MoveIn)
                && Has(altSt, SwitchArea.Manifest, SwitchAction.MoveIn)
                && Has(altSt, SwitchArea.OstTriplet, SwitchAction.MoveOut));
            check("切换计划：小号-ST 关闭 toml 并恢复小号配置快照",
                HasDestination(altSt, SwitchArea.TomlSwitch, SwitchAction.Rename, "opensteamtool.toml.off")
                && Has(altSt, SwitchArea.ConfigTrace, SwitchAction.Restore)
                && !Has(altSt, SwitchArea.OstTriplet, SwitchAction.CopyIn)
                && HasBlocker(altSt, "BackupRef")
                && !altSt.DisplayText.Contains("snapshot_small_config.vdf"));

            string ostRoot = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-ost-source-" + Guid.NewGuid().ToString("N"));
            var ostProbe = new RecordingProbe();
            ostProbe.AddDirectory(root);
            ostProbe.AddDirectory(config);
            ostProbe.AddFile(Path.Combine(config, "config.vdf"));
            ostProbe.AddFile(Path.Combine(root, "opensteamtool.toml.off"));
            ostProbe.AddDirectory(ostRoot);
            ostProbe.AddDirectory(Path.Combine(ostRoot, "bin"));
            ostProbe.AddFile(Path.Combine(ostRoot, "bin", "dwmapi.dll"));
            ostProbe.AddFile(Path.Combine(ostRoot, "winmm.dll"));
            ostProbe.AddFile(Path.Combine(ostRoot, "OpenSteamTool.dll"));

            SwitchPlan altOst = SwitchPlanBuilder.Build(SwitchPreset.AltOst, root, ostRoot, ostProbe);
            check("切换计划：小号-OST 投放三件套、开启 toml、复制 lua、保持配置痕迹",
                Count(altOst, SwitchArea.OstTriplet, SwitchAction.CopyIn) == 3
                && HasDestination(altOst, SwitchArea.TomlSwitch, SwitchAction.Rename, "opensteamtool.toml")
                && Has(altOst, SwitchArea.OstLua, SwitchAction.CopyIn)
                && Has(altOst, SwitchArea.ConfigTrace, SwitchAction.Keep)
                && Has(altOst, SwitchArea.StInjector, SwitchAction.MoveOut));
            check("切换计划：三个预设都不会把预览标记为可执行",
                main.ExecutionOpen == false
                && altSt.ExecutionOpen == false
                && altOst.ExecutionOpen == false
                && main.DisplayText.Contains(SwitchPlan.ExecutionNotOpenText)
                && altSt.DisplayText.Contains(SwitchPlan.ExecutionNotOpenText)
                && altOst.DisplayText.Contains(SwitchPlan.ExecutionNotOpenText));
            check("切换计划：计划文本不包含用户配置的绝对根路径",
                !ContainsIgnoreCase(main.DisplayText, root)
                && !ContainsIgnoreCase(altSt.DisplayText, root)
                && !ContainsIgnoreCase(altOst.DisplayText, root)
                && !ContainsIgnoreCase(altOst.DisplayText, ostRoot));
            check("切换计划：OST 源未配置且暂存区无组件时给出阻断，而不是猜路径",
                BuildMissingOst(root, config));

            SwitchPlan noRoot = SwitchPlanBuilder.Build(
                SwitchPreset.Main, "   ", null, new RecordingProbe());
            check("切换计划：Steam 根目录未配置时阻断",
                HasBlocker(noRoot, "Steam 根目录未配置"));

            var noConfigProbe = new RecordingProbe();
            noConfigProbe.AddDirectory(root);
            SwitchPlan noConfig = SwitchPlanBuilder.Build(
                SwitchPreset.Main, root, null, noConfigProbe);
            check("切换计划：缺少 config 目录时仍列出目录级快照并阻断",
                Has(noConfig, SwitchArea.Snapshot, SwitchAction.SnapshotDirectory)
                && HasBlocker(noConfig, "config 目录不存在"));

            check("切换计划：预览只通过只读探测接口读取事实",
                probe.ReadCalls > 0 && ProbeInterfaceOnlyReads());
        }

        private static bool BuildMissingOst(string root, string config)
        {
            var probe = new RecordingProbe();
            probe.AddDirectory(root);
            probe.AddDirectory(config);
            probe.AddFile(Path.Combine(config, "config.vdf"));
            SwitchPlan p = SwitchPlanBuilder.Build(SwitchPreset.AltOst, root, null, probe);
            return HasBlocker(p, "OST 注入源目录未配置")
                && HasBlocker(p, "opensteamtool.toml");
        }

        private static bool Has(SwitchPlan plan, SwitchArea area, SwitchAction action)
        {
            foreach (SwitchPlanStep step in plan.Steps)
                if (step.Area == area && step.Action == action) return true;
            return false;
        }

        private static int Count(SwitchPlan plan, SwitchArea area, SwitchAction action)
        {
            int count = 0;
            foreach (SwitchPlanStep step in plan.Steps)
                if (step.Area == area && step.Action == action) count++;
            return count;
        }

        private static bool HasDestination(
            SwitchPlan plan,
            SwitchArea area,
            SwitchAction action,
            string suffix)
        {
            foreach (SwitchPlanStep step in plan.Steps)
            {
                if (step.Area == area
                    && step.Action == action
                    && step.Destination != null
                    && step.Destination.EndsWith(suffix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static bool HasBlocker(SwitchPlan plan, string text)
        {
            foreach (string blocker in plan.Blockers)
                if (blocker.IndexOf(text, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            return text != null
                && value != null
                && text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ProbeInterfaceOnlyReads()
        {
            foreach (var method in typeof(ISwitchPathProbe).GetMethods())
            {
                if (method.DeclaringType != typeof(ISwitchPathProbe)) continue;
                if (method.Name != "FileExists" && method.Name != "DirectoryExists")
                    return false;
            }
            return true;
        }

        private sealed class RecordingProbe : ISwitchPathProbe
        {
            private readonly HashSet<string> _files =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _directories =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public int ReadCalls { get; private set; }

            public void AddFile(string path) { _files.Add(Normalize(path)); }
            public void AddDirectory(string path) { _directories.Add(Normalize(path)); }

            public bool FileExists(string path)
            {
                ReadCalls++;
                return _files.Contains(Normalize(path));
            }

            public bool DirectoryExists(string path)
            {
                ReadCalls++;
                return _directories.Contains(Normalize(path));
            }

            private static string Normalize(string path)
            {
                if (string.IsNullOrEmpty(path)) return string.Empty;
                try
                {
                    return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
                }
                catch (Exception)
                {
                    return path;
                }
            }
        }
    }
}
