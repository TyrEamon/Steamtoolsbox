using System.Collections.Generic;
using System.Text;

namespace SteamToolbox.Core.Switching
{
    /// <summary>产品内的三个切换目标；不包含“未设置”或执行态。</summary>
    public enum SwitchPreset
    {
        Main,
        AltSt,
        AltOst
    }

    /// <summary>计划中用于区分不同对象的区域，避免把 ST/OST/配置/快照混成一条。</summary>
    public enum SwitchArea
    {
        Snapshot,
        StInjector,
        OstTriplet,
        TomlSwitch,
        ConfigTrace,
        StLua,
        OstLua,
        Manifest
    }

    /// <summary>计划动作只描述意图；本类型不提供执行方法。</summary>
    public enum SwitchAction
    {
        SnapshotDirectory,
        MoveOut,
        MoveIn,
        CopyIn,
        Rename,
        Scrub,
        Restore,
        Keep
    }

    public sealed class SwitchPlanStep
    {
        public SwitchArea Area { get; private set; }
        public SwitchAction Action { get; private set; }
        public string Source { get; private set; }
        public string Destination { get; private set; }
        public bool Required { get; private set; }
        public string Note { get; private set; }

        public SwitchPlanStep(
            SwitchArea area,
            SwitchAction action,
            string source,
            string destination,
            bool required,
            string note)
        {
            Area = area;
            Action = action;
            Source = source;
            Destination = destination;
            Required = required;
            Note = note;
        }

        public string AreaText
        {
            get
            {
                switch (Area)
                {
                    case SwitchArea.Snapshot: return "目录级快照";
                    case SwitchArea.StInjector: return "ST 注入器";
                    case SwitchArea.OstTriplet: return "OST 三件套";
                    case SwitchArea.TomlSwitch: return "toml 开关";
                    case SwitchArea.ConfigTrace: return "配置痕迹";
                    case SwitchArea.StLua: return "ST lua";
                    case SwitchArea.OstLua: return "OST lua";
                    default: return "manifest";
                }
            }
        }

        public string ActionText
        {
            get
            {
                switch (Action)
                {
                    case SwitchAction.SnapshotDirectory: return "目录级快照";
                    case SwitchAction.MoveOut: return "移出到暂存区";
                    case SwitchAction.MoveIn: return "从暂存区移回";
                    case SwitchAction.CopyIn: return "复制/投放到目标";
                    case SwitchAction.Rename: return "重命名";
                    case SwitchAction.Scrub: return "清理配置痕迹";
                    case SwitchAction.Restore: return "从快照恢复";
                    default: return "保持原状";
                }
            }
        }
    }

    /// <summary>
    /// 一次切换预览的纯数据结果。它只描述计划、前置条件、阻断和待确认项，
    /// 不提供 Execute/Write/Move/Copy/Process 方法，也不访问真实 profile。
    /// </summary>
    public sealed class SwitchPlan
    {
        public const string ExecutionSimulationText = "模拟目录可执行；真实目录始终拒绝";

        private readonly IReadOnlyList<SwitchPlanStep> _steps;
        private readonly IReadOnlyList<string> _preconditions;
        private readonly IReadOnlyList<string> _blockers;
        private readonly IReadOnlyList<string> _notices;

        public SwitchPreset Preset { get; private set; }
        public string DisplayName { get; private set; }

        public SwitchPlan(
            SwitchPreset preset,
            string displayName,
            IList<SwitchPlanStep> steps,
            IList<string> preconditions,
            IList<string> blockers,
            IList<string> notices)
        {
            Preset = preset;
            DisplayName = displayName;
            _steps = (steps == null ? new List<SwitchPlanStep>() : new List<SwitchPlanStep>(steps)).AsReadOnly();
            _preconditions = (preconditions == null ? new List<string>() : new List<string>(preconditions)).AsReadOnly();
            _blockers = (blockers == null ? new List<string>() : new List<string>(blockers)).AsReadOnly();
            _notices = (notices == null ? new List<string>() : new List<string>(notices)).AsReadOnly();
        }

        public IReadOnlyList<SwitchPlanStep> Steps { get { return _steps; } }
        public IReadOnlyList<string> Preconditions { get { return _preconditions; } }
        public IReadOnlyList<string> Blockers { get { return _blockers; } }
        public IReadOnlyList<string> Notices { get { return _notices; } }

        /// <summary>模拟执行已开放；真实目录仍由执行器在读取前拒绝。</summary>
        public bool ExecutionOpen { get { return true; } }

        public string ExecutionText { get { return ExecutionSimulationText; } }

        public string DisplayText
        {
            get
            {
                var sb = new StringBuilder();
                sb.AppendLine("预设: " + DisplayName);
                sb.AppendLine("执行状态: " + ExecutionText);
                sb.AppendLine();

                sb.AppendLine("前置条件:");
                if (_preconditions.Count == 0) sb.AppendLine("- 无");
                else foreach (string item in _preconditions) sb.AppendLine("- " + item);
                sb.AppendLine();

                sb.AppendLine("阻断:");
                if (_blockers.Count == 0) sb.AppendLine("- 无");
                else foreach (string item in _blockers) sb.AppendLine("- " + item);
                sb.AppendLine();

                sb.AppendLine("计划:");
                if (_steps.Count == 0) sb.AppendLine("- 无");
                else foreach (SwitchPlanStep step in _steps) sb.AppendLine(FormatStep(step));
                sb.AppendLine();

                sb.AppendLine("待确认:");
                if (_notices.Count == 0) sb.AppendLine("- 无");
                else foreach (string item in _notices) sb.AppendLine("- " + item);

                return sb.ToString();
            }
        }

        private static string FormatStep(SwitchPlanStep step)
        {
            var sb = new StringBuilder();
            sb.Append("- [").Append(step.AreaText).Append("] ");
            if (!string.IsNullOrEmpty(step.Source))
                sb.Append(step.Source).Append(" -> ");
            sb.Append(step.Destination);
            sb.Append("：").Append(step.ActionText);
            sb.Append(step.Required ? "（必需）" : "（按现状）");
            if (!string.IsNullOrEmpty(step.Note))
                sb.Append("；").Append(step.Note);
            return sb.ToString();
        }
    }

    public static class SwitchPresets
    {
        public static string Display(SwitchPreset preset)
        {
            switch (preset)
            {
                case SwitchPreset.Main: return "大号";
                case SwitchPreset.AltSt: return "小号-ST";
                case SwitchPreset.AltOst: return "小号-OST";
                default: return "未知";
            }
        }
    }
}
