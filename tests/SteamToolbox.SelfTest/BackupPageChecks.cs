using System;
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
        }
    }
}
