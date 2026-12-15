using System;
using System.Collections.Generic;
using SteamToolbox.Core.Backup;
using SteamToolbox.UI.Pages;

namespace SteamToolbox.SelfTest
{
    /// <summary>备份页纯文本投影自检：不创建窗口、不读取真实目录。</summary>
    internal static class BackupPageChecks
    {
        public static void Run(Action<string, bool> check)
        {
            foreach (BackupFailureKind kind in Enum.GetValues(typeof(BackupFailureKind)))
            {
                string text = BackupPageText.Explain(kind);
                check(
                    "备份页错误文案非空：" + kind,
                    !string.IsNullOrWhiteSpace(text));
                check(
                    "备份页错误文案不含绝对路径：" + kind,
                    text.IndexOf(@":\", StringComparison.Ordinal) < 0
                    && text.IndexOf(@"\\", StringComparison.Ordinal) < 0);
            }

            check(
                "备份页提示重叠风险",
                BackupPageText.Explain(BackupFailureKind.PathOverlap)
                    .IndexOf("重叠", StringComparison.Ordinal) >= 0);
            check(
                "备份页提示重解析点风险",
                BackupPageText.Explain(BackupFailureKind.ReparsePoint)
                    .IndexOf("重解析点", StringComparison.Ordinal) >= 0);
            check(
                "备份页提示源对象缺失",
                BackupPageText.Explain(BackupFailureKind.SourceMissing)
                    .IndexOf("不存在", StringComparison.Ordinal) >= 0);
            check(
                "备份页解释损坏并拒绝",
                BackupPageText.Explain(BackupFailureKind.PayloadDamaged)
                    .IndexOf("已损坏", StringComparison.Ordinal) >= 0
                && BackupPageText.Explain(BackupFailureKind.PayloadDamaged)
                    .IndexOf("拒绝", StringComparison.Ordinal) >= 0);
            check(
                "备份页字节数格式",
                BackupPageText.FormatBytes(1536) == "1.5 KiB"
                && BackupPageText.FormatBytes(0) == "0 B");

            CheckListStatus(check);
            CheckFeedbackReset(check);
        }

        private static void CheckListStatus(Action<string, bool> check)
        {
            var ids = new List<string> { "20200101T000000000Z-aaaaaaaaaaaa" };
            var present = new SnapshotListResult(ids, 0, BackupRootState.Present);
            var skipped = new SnapshotListResult(ids, 2, BackupRootState.Present);
            var onlySkipped = new SnapshotListResult(
                new List<string>(), 1, BackupRootState.Present);
            var missing = new SnapshotListResult(
                new List<string>(), 0, BackupRootState.Missing);
            var unreadable = new SnapshotListResult(
                new List<string>(), 0, BackupRootState.Unreadable);

            string presentText = BackupPageText.SnapshotListStatus(present);
            string skippedText = BackupPageText.SnapshotListStatus(skipped);
            string onlySkippedText = BackupPageText.SnapshotListStatus(onlySkipped);
            string missingText = BackupPageText.SnapshotListStatus(missing);
            string unreadableText = BackupPageText.SnapshotListStatus(unreadable);

            check(
                "备份页列举状态显示有效快照数",
                presentText.IndexOf("已列出 1 个", StringComparison.Ordinal) >= 0);
            check(
                "备份页列举状态显示跳过候选数",
                skippedText.IndexOf("2 个候选", StringComparison.Ordinal) >= 0
                && skippedText.IndexOf("跳过", StringComparison.Ordinal) >= 0);
            check(
                "仅损坏候选时明确没有可用快照",
                onlySkippedText.IndexOf("没有可用快照", StringComparison.Ordinal) >= 0
                && onlySkippedText.IndexOf("跳过", StringComparison.Ordinal) >= 0);
            check(
                "缺失备份根明确不存在",
                missingText.IndexOf("不存在", StringComparison.Ordinal) >= 0);
            check(
                "不可读备份根明确不可读",
                unreadableText.IndexOf("不可读", StringComparison.Ordinal) >= 0);
            check(
                "列举状态不含绝对路径",
                !HasAbsolutePath(presentText)
                && !HasAbsolutePath(skippedText)
                && !HasAbsolutePath(onlySkippedText)
                && !HasAbsolutePath(missingText)
                && !HasAbsolutePath(unreadableText));
            check(
                "列举状态不冒充校验通过",
                skippedText.IndexOf("校验通过", StringComparison.Ordinal) < 0
                && onlySkippedText.IndexOf("校验通过", StringComparison.Ordinal) < 0);
        }

        private static void CheckFeedbackReset(Action<string, bool> check)
        {
            var feedback = new BackupPageFeedback();
            feedback.MarkVerified("校验结果：通过", "校验通过");
            check("完成校验后反馈状态为已验证", feedback.IsVerified);

            bool programmaticReset = feedback.ShouldResetForSelection(false, true);
            if (programmaticReset) feedback.ResetForSelection("new-id");
            check(
                "程序性选择不会覆盖刚写入的成功结果",
                !programmaticReset && feedback.IsVerified);
            check(
                "忙碌时不重置当前结果",
                !feedback.ShouldResetForSelection(true, false));
            check(
                "用户切换快照应触发重置",
                feedback.ShouldResetForSelection(false, false));

            feedback.ResetForSelection("20200101T000000000Z-bbbbbbbbbbbb");
            check(
                "切换快照清除旧校验成功结果",
                !feedback.IsVerified
                && feedback.ResultText.IndexOf("尚未校验", StringComparison.Ordinal) >= 0
                && feedback.StatusText.IndexOf("校验通过", StringComparison.Ordinal) < 0);
            check(
                "切换快照提示不含绝对路径",
                !HasAbsolutePath(feedback.ResultText)
                && !HasAbsolutePath(feedback.StatusText));

            feedback.MarkVerified("校验结果：通过", "校验通过");
            feedback.ResetForOperation("正在重新校验…");
            check(
                "开始新操作清除旧校验成功结果",
                !feedback.IsVerified
                && feedback.ResultText.IndexOf("操作进行中", StringComparison.Ordinal) >= 0
                && feedback.StatusText.IndexOf("校验通过", StringComparison.Ordinal) < 0);

            feedback.MarkVerified("校验结果：通过", "校验通过");
            feedback.ResetForSelection(null);
            check(
                "切换对象同时清除结果和状态",
                !feedback.IsVerified
                && feedback.ResultText.IndexOf("对象已切换", StringComparison.Ordinal) >= 0
                && feedback.StatusText.IndexOf("旧校验结果已清除", StringComparison.Ordinal) >= 0);
        }

        private static bool HasAbsolutePath(string text)
        {
            return !string.IsNullOrEmpty(text)
                && (text.IndexOf(@":\", StringComparison.Ordinal) >= 0
                    || text.IndexOf(@"\\", StringComparison.Ordinal) >= 0);
        }
    }
}
