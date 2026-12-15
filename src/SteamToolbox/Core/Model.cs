using System;

namespace SteamToolbox.Core
{
    /// <summary>该项在当前环境下是否适用（不适用 ≠ 检测失败）。</summary>
    public enum Applicability { Applicable, NotApplicable }

    /// <summary>检测结果：存在 / 不存在 / 未知（工具失败）/ 检测中。</summary>
    public enum CheckResult { Present, Absent, Unknown, Pending }

    /// <summary>证据等级：直接观测 / 推断 / 无证据。</summary>
    public enum Evidence { Verified, Inferred, Unknown }

    /// <summary>与期望 profile 比对后的符合性，独立于证据等级。</summary>
    public enum Conformance { Conform, Deviate, Undetermined }

    /// <summary>结论四级，优先级 L4 &gt; L3 &gt; L2 &gt; L1。</summary>
    public enum VerdictLevel { L1, L2, L3, L4 }

    public sealed class CheckItem
    {
        public string Id;
        public string Name;
        public string Group;
        public bool Key;
        public Applicability App;
        public CheckResult Result;
        public Evidence Evi;
        public CheckResult? Expected;
        public string Basis;

        public CheckItem(string id, string name, string group, bool key)
        {
            Id = id;
            Name = name;
            Group = group;
            Key = key;
            App = Applicability.Applicable;
            Result = CheckResult.Pending;
            Evi = Evidence.Unknown;
            Basis = string.Empty;
        }

        /// <summary>检查完整性：只回答"有没有确定结果"，不回答"是否符合期望"。</summary>
        public bool IsChecked
        {
            get
            {
                return App == Applicability.Applicable
                       && (Result == CheckResult.Present || Result == CheckResult.Absent);
            }
        }

        /// <summary>期望符合性：未检测、不适用、无期望时一律未判定。</summary>
        public Conformance ConformanceKind
        {
            get
            {
                if (App == Applicability.NotApplicable) return Conformance.Undetermined;
                if (!IsChecked) return Conformance.Undetermined;
                if (!Expected.HasValue) return Conformance.Undetermined;
                return Expected.Value == Result ? Conformance.Conform : Conformance.Deviate;
            }
        }

        public static string ResultText(CheckResult r)
        {
            switch (r)
            {
                case CheckResult.Present: return "存在";
                case CheckResult.Absent: return "不存在";
                case CheckResult.Unknown: return "未知";
                default: return "检测中";
            }
        }

        public static string EvidenceText(Evidence e)
        {
            switch (e)
            {
                case Evidence.Verified: return "直接观测";
                case Evidence.Inferred: return "推断";
                default: return "无";
            }
        }

        public static string ConformanceText(Conformance c)
        {
            switch (c)
            {
                case Conformance.Conform: return "符合";
                case Conformance.Deviate: return "偏离";
                default: return "未判定";
            }
        }
    }
}
