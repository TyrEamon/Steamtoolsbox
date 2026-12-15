using System;
using System.Globalization;
using SteamToolbox.Core.Backup;

namespace SteamToolbox.UI.Pages
{
    /// <summary>备份页的纯文本投影：不读取目录、不携带绝对路径、不输出异常详情。</summary>
    public static class BackupPageText
    {
        public static string Explain(BackupFailureKind kind)
        {
            switch (kind)
            {
                case BackupFailureKind.InvalidArgument:
                case BackupFailureKind.InvalidPath:
                case BackupFailureKind.InvalidObject:
                    return "路径或对象无效；请检查设置后重试。";
                case BackupFailureKind.PathOverlap:
                    return "备份根与 Steam 根重叠；请选择独立的备份目录。";
                case BackupFailureKind.ReparsePoint:
                    return "所选路径包含重解析点（符号链接/联接）；已拒绝访问。";
                case BackupFailureKind.SourceMissing:
                    return "源配置对象不存在；请确认 Steam 目录下存在 config 目录及所选对象。";
                case BackupFailureKind.SourceUnreadable:
                    return "源配置对象无法读取；可能被占用或权限不足。";
                case BackupFailureKind.SourceInvalid:
                    return "源配置对象不是普通文件；已拒绝。";
                case BackupFailureKind.SourceTooLarge:
                    return "源配置对象超过 64 MiB 上限；已拒绝。";
                case BackupFailureKind.SourceChanged:
                    return "源配置对象在读取时发生变化；请关闭正在写入的程序后重试。";
                case BackupFailureKind.BackupWriteFailed:
                    return "无法写入备份根；请检查权限与可用空间。";
                case BackupFailureKind.PayloadMismatch:
                    return "备份写入后校验不一致；已保留现场，但不会签发可用备份。";
                case BackupFailureKind.ManifestMissing:
                    return "未找到符合本产品格式的备份清单；已拒绝。";
                case BackupFailureKind.ManifestChecksumMismatch:
                    return "备份清单自身校验失败；已拒绝使用该备份。";
                case BackupFailureKind.ManifestInvalid:
                    return "备份清单格式无效；已拒绝使用该备份。";
                case BackupFailureKind.PayloadDamaged:
                    return "备份已损坏，不能作为恢复来源；已拒绝。";
                default:
                    return "操作未通过校验；已拒绝。";
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes >= 1024L * 1024)
                return (bytes / (1024d * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
            if (bytes >= 1024)
                return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }
    }
}
