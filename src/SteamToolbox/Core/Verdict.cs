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
        /// <summary>关键项中结果、期望或证据尚不足以作出可靠结论的 ID。</summary>
        public readonly List<string> KeyUnknownIds = new List<string>();
        public readonly List<string> KeyNotApplicableIds = new List<string>();

        /// <summary>完整性一行文案：已核对 / 不适用 / 未确定。</summary>
        public string CompletenessText
        {
            get
            {
                return string.Format("完整性 {0}/{1} 已核对（不适用 {2}，未确定 {3}）",
                    KeyChecked, KeyTotal, KeyNotApplicable, KeyPending);
            }
        }

        public string ConformanceText
        {
            get
            {
                if (Deviations > 0) return string.Format("符合性 已判定项 {0} 项偏离", Deviations);
                if (KeyUnknownIds.Count > 0) return string.Format("符合性 {0} 项未能判定", KeyUnknownIds.Count);
                return "符合性 已判定项均符合";
            }
        }

        public string NotApplicableText
        {
            get
            {
                return KeyNotApplicableIds.Count == 0 ? string.Empty
                    : "未验证：" + string.Join("、", KeyNotApplicableIds.ToArray()) + "（前提不成立）";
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

                if (it.App == Applicability.NotApplicable)
                {
                    if (it.Key) { s.KeyNotApplicable++; s.KeyNotApplicableIds.Add(it.Id); }
                    continue;
                }

                if (!it.IsChecked)
                {
                    if (it.Key) { s.KeyPending++; s.KeyUnknownIds.Add(it.Id); }
                    s.UnknownIds.Add(it.Id);
                    continue;
                }

                if (it.Key) s.KeyChecked++;
                if (it.Key && it.Evi == Evidence.Inferred) s.Inferred++;
                if (it.Key && (it.ConformanceKind == Conformance.Undetermined || it.Evi == Evidence.Unknown))
                {
                    s.UnknownIds.Add(it.Id);
                    s.KeyUnknownIds.Add(it.Id);
                }
                if (it.Key && it.ConformanceKind == Conformance.Deviate)
                {
                    s.Deviations++;
                    s.DeviationIds.Add(it.Id);
                }
            }

            // SPEC §2.2：完整性只看 Applicable 的 9 个 ★；非关键项未知不影响完整性。
            // 缺少 Expected 只影响符合性；确定 Result 仍计为已核对。
            bool complete = s.KeyTotal > 0
                && (s.KeyChecked + s.KeyNotApplicable) == s.KeyTotal;
            bool allConform = s.Deviations == 0 && s.KeyUnknownIds.Count == 0;

            if (s.Deviations > 0) s.Level = VerdictLevel.L4;
            else if (!complete || !allConform) s.Level = VerdictLevel.L3;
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
                    var headline = string.Format("发现 {0} 项偏离预期（{1}）", s.Deviations, Join(s.DeviationIds));
                    if (s.KeyPending > 0)
                        headline += string.Format("；另有 {0} 项未能检测", s.KeyPending);
                    return headline;
                case VerdictLevel.L3:
                    return string.Format("无法判定：{0} 项未能确定（{1}）", s.KeyUnknownIds.Count, Join(s.KeyUnknownIds));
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
            if (s.KeyNotApplicableIds.Count > 0)
                sb.Append("；").Append(s.NotApplicableText);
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
