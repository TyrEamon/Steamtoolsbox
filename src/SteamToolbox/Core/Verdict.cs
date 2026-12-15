using System;
using System.Collections.Generic;
using System.Text;

namespace SteamToolbox.Core
{
    public sealed class VerdictSummary
    {
        public int KeyTotal;
        public int KeyChecked;
        public int KeyNotApplicable;
        public int KeyPending;
        public int Deviations;
        public int Inferred;
        public VerdictLevel Level;
        public string Headline;
        public string Detail;
        public readonly List<string> DeviationIds = new List<string>();
        public readonly List<string> UnknownIds = new List<string>();

        /// <summary>完整性一行文案：已核对 / 不适用 / 未确定。</summary>
        public string CompletenessText
        {
            get
            {
                return string.Format("完整性 {0}/{1} 已核对（不适用 {2}，未确定 {3}）",
                    KeyChecked, KeyTotal, KeyNotApplicable, KeyPending);
            }
        }
    }

    /// <summary>
    /// 两级独立判定：完整性（是否测得出来）与符合性（是否符合期望）。
    /// 完整 ≠ 合规：9 项全部 Verified 但结果偏离时，结论必须是 L4。
    /// </summary>
    public static class VerdictEvaluator
    {
        public static VerdictSummary Evaluate(IList<CheckItem> items)
        {
            var s = new VerdictSummary();
            if (items == null) items = new List<CheckItem>();

            foreach (var it in items)
            {
                if (it.Key) s.KeyTotal++;

                if (it.App == Applicability.NotApplicable) { if (it.Key) s.KeyNotApplicable++; continue; }

                if (!it.IsChecked)
                {
                    if (it.Key) s.KeyPending++;
                    s.UnknownIds.Add(it.Id);
                    continue;
                }

                if (it.Key) s.KeyChecked++;
                if (it.Key && it.Evi == Evidence.Inferred) s.Inferred++;
                if (it.Key && it.ConformanceKind == Conformance.Undetermined)
                    s.UnknownIds.Add(it.Id);
                if (it.Key && it.ConformanceKind == Conformance.Deviate)
                {
                    s.Deviations++;
                    s.DeviationIds.Add(it.Id);
                }
            }

            bool complete = s.KeyTotal > 0 && s.UnknownIds.Count == 0;
            bool allConform = s.Deviations == 0;

            if (!allConform) s.Level = VerdictLevel.L4;
            else if (!complete) s.Level = VerdictLevel.L3;
            else if (s.Inferred > 0) s.Level = VerdictLevel.L2;
            else s.Level = VerdictLevel.L1;

            s.Headline = BuildHeadline(s);
            s.Detail = BuildDetail(s);
            return s;
        }

        private static string BuildHeadline(VerdictSummary s)
        {
            switch (s.Level)
            {
                case VerdictLevel.L4:
                    return string.Format("发现 {0} 项偏离预期（{1}）", s.Deviations, Join(s.DeviationIds));
                case VerdictLevel.L3:
                    return string.Format("无法判定：{0} 项未能确定（{1}）", s.UnknownIds.Count, Join(s.UnknownIds));
                case VerdictLevel.L2:
                    return string.Format("与期望一致，但其中 {0} 项来自推断而非直接观测", s.Inferred);
                default:
                    return "与期望 profile 一致（全部直接观测）";
            }
        }

        private static string BuildDetail(VerdictSummary s)
        {
            var sb = new StringBuilder();
            sb.Append(s.CompletenessText);
            if (s.Level == VerdictLevel.L4 && s.KeyPending > 0)
                sb.Append("；另有 ").Append(s.KeyPending).Append(" 项关键项未确定，偏离结论不受影响但覆盖不完整");
            if (s.Level == VerdictLevel.L3)
                sb.Append("；未确定项不能当作符合，也不能当作异常");
            sb.Append("。");
            return sb.ToString();
        }

        private static string Join(List<string> ids)
        {
            if (ids == null || ids.Count == 0) return "无";
            return string.Join("、", ids.ToArray());
        }
    }
}
