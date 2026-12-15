using System;
using System.Globalization;
using System.IO;
using System.Text;
using SteamToolbox.Core.Diag;

namespace SteamToolbox.Core.Log
{
    /// <summary>
    /// 诊断日志：唯一写盘入口，只写 dataRoot\logs 下的独立 diag-*.log。
    /// 路径校验先于目录创建；日志内容在写出前整体脱敏；失败直接抛出，不吞异常。
    /// </summary>
    public static class DiagnosticLog
    {
        private const string LogDirectoryName = "logs";
        private const string LogFilePrefix = "diag-";

        /// <summary>
        /// 写一份诊断日志并返回实际文件路径。
        /// dataRoot 必须为绝对路径，且规范化后不得等于或位于 steamRoot 内。
        /// </summary>
        public static string Write(string dataRoot, string steamRoot, DiagnosticsRun run)
        {
            if (run == null) throw new ArgumentNullException("run");
            string logsDir = ValidateLocation(dataRoot, steamRoot);

            for (int i = 0; i < run.Count; i++)
            {
                if (run[i] == null)
                    throw new ArgumentException("诊断结果不能包含空项。", "run");
            }

            string content = Redactor.Clean(BuildContent(run));
            DateTime now = DateTime.Now;
            string stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

            Directory.CreateDirectory(logsDir);
            EnsureNoReparseInExistingChain(logsDir);
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);

            for (int attempt = 0; attempt < 8; attempt++)
            {
                string name = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}{1}-{2}.log",
                    LogFilePrefix,
                    stamp,
                    Guid.NewGuid().ToString("N"));
                string path = Path.Combine(logsDir, name);

                FileStream stream;
                try
                {
                    stream = new FileStream(
                        path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException)
                {
                    if (!File.Exists(path) || attempt == 7) throw;
                    continue;
                }

                using (stream)
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                return path;
            }

            throw new IOException("无法创建唯一的诊断日志文件。");
        }

        /// <summary>只读校验，可在普通操作日志初始化之前使用。</summary>
        public static string ValidateLocation(string dataRoot, string steamRoot)
        {
            string data = NormalizeDirectory(dataRoot, "数据目录");
            string steam = NormalizeOptionalDirectory(steamRoot, "Steam 目录");
            if (steam != null && IsSameOrInside(data, steam))
                throw new ArgumentException("数据目录必须位于 Steam 目录之外。", "dataRoot");
            if (steam != null) EnsureNoReparseInExistingChain(steam);
            string logsDir = Path.Combine(data, LogDirectoryName);
            EnsureNoReparseInExistingChain(logsDir);
            return logsDir;
        }

        private static string BuildContent(DiagnosticsRun run)
        {
            var sb = new StringBuilder();
            DateTime now = DateTime.Now;

            sb.AppendLine("SteamToolbox 诊断日志");
            sb.AppendLine("生成时间: " + now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("诊断范围: " + (run.Full ? "全面诊断" : "默认诊断"));
            sb.AppendLine("项目数: " + run.Count.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("K3 配对态: " + run.K3PairState);

            VerdictSummary verdict = VerdictEvaluator.Evaluate(run);
            sb.AppendLine("结论等级: " + verdict.Level);
            sb.AppendLine("结论标题: " + SingleLine(verdict.Headline));
            sb.AppendLine("完整性: " + SingleLine(verdict.CompletenessText));
            sb.AppendLine("符合性: " + SingleLine(verdict.ConformanceText));
            sb.AppendLine("结论详情: " + SingleLine(verdict.Detail));
            sb.AppendLine();

            for (int i = 0; i < run.Count; i++)
            {
                CheckItem item = run[i];
                sb.Append('[').Append(item.Id).Append("] ").Append(SingleLine(item.Name)).AppendLine();
                sb.AppendLine("  组: " + SingleLine(item.Group));
                sb.AppendLine("  关键项: " + (item.Key ? "是" : "否"));
                sb.AppendLine("  适用性: " + (item.App == Applicability.Applicable ? "适用" : "不适用"));
                sb.AppendLine("  结果: " + ResultTextForLog(item));
                sb.AppendLine("  期望: " + ExpectedText(item));
                sb.AppendLine("  符合性: " + CheckItem.ConformanceText(item.ConformanceKind));
                sb.AppendLine("  证据: " + CheckItem.EvidenceText(item.Evi));
                sb.AppendLine("  Basis: " + SingleLine(item.Basis));
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static string ResultTextForLog(CheckItem item)
        {
            if (item.App == Applicability.NotApplicable) return "—";
            if (item.Id == "E2")
            {
                if (item.Result == CheckResult.Present) return "一致";
                if (item.Result == CheckResult.Absent) return "偏离";
            }
            return CheckItem.ResultText(item.Result);
        }

        private static string ExpectedText(CheckItem item)
        {
            if (item.Id == "E2" && item.Expected == CheckResult.Present) return "一致";
            return item.Expected.HasValue
                ? CheckItem.ResultText(item.Expected.Value)
                : "未设置";
        }

        private static string SingleLine(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        private static string NormalizeOptionalDirectory(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (!IsAbsolute(path))
                throw new ArgumentException(label + "必须为完整绝对路径。", "steamRoot");
            return NormalizeDirectory(path, label);
        }

        private static string NormalizeDirectory(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path) || !IsAbsolute(path))
                throw new ArgumentException(label + "必须为完整绝对路径。", "dataRoot");

            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && full.Length > root.Length)
                full = full.TrimEnd('\\', '/');
            return full;
        }

        private static bool IsAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
            if (path.Length > 1 && path[1] == ':')
                return path.Length > 2 && (path[2] == '\\' || path[2] == '/');
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 检查 logs 路径中所有已存在的目录分量；任一分量是 reparse point 或同名文件即拒绝。
        /// 不存在但仍可创建的分量跳过；调用发生在任何 Directory.CreateDirectory 之前。
        /// </summary>
        private static void EnsureNoReparseInExistingChain(string path)
        {
            string current = Path.GetFullPath(path);
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException(
                            "日志路径的现有目录链包含重解析点，拒绝写入。");
                    }
                    if ((attributes & FileAttributes.Directory) == 0)
                    {
                        throw new IOException(
                            "日志路径的现有目录链中存在同名文件，拒绝写入。");
                    }
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }

                DirectoryInfo parent = Directory.GetParent(current);
                if (parent == null
                    || string.Equals(parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent.FullName;
            }
        }
    }
}
