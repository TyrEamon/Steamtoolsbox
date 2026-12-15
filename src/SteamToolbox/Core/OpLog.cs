using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SteamToolbox.Core
{
    /// <summary>普通操作日志：追加式 JSONL，写盘前统一脱敏。与恢复事务记录完全分离。</summary>
    public sealed class OpLog
    {
        private readonly object _gate = new object();
        private readonly string _dir;
        private readonly string _file;

        public OpLog(string dataRoot)
        {
            _dir = Path.Combine(dataRoot, "logs");
            Directory.CreateDirectory(_dir);
            _file = Path.Combine(_dir, "oplog.jsonl");
        }

        public string DirectoryPath { get { return _dir; } }
        public string FilePath { get { return _file; } }

        public void Write(string evt, params string[] keyValues)
        {
            var sb = new StringBuilder();
            sb.Append("{\"ts\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\"");
            sb.Append(",\"event\":\"").Append(Esc(evt)).Append("\"");
            if (keyValues != null)
            {
                for (int i = 0; i + 1 < keyValues.Length; i += 2)
                {
                    sb.Append(",\"").Append(Esc(keyValues[i])).Append("\":\"")
                      .Append(Esc(Redactor.Clean(keyValues[i + 1]))).Append("\"");
                }
            }
            sb.Append("}");

            lock (_gate)
            {
                try { File.AppendAllText(_file, sb.ToString() + Environment.NewLine, Encoding.UTF8); }
                catch (Exception) { /* 日志失败不得影响主流程 */ }
            }
        }

        /// <summary>从已读入的日志行取尾部并再次脱敏；只影响返回值，不修改源文件。</summary>
        public static string[] RedactTailLines(string[] allLines, int maxLines)
        {
            if (allLines == null || maxLines <= 0) return new string[0];
            int start = Math.Max(0, allLines.Length - maxLines);
            var result = new string[allLines.Length - start];
            for (int i = start; i < allLines.Length; i++)
                result[i - start] = Redactor.Clean(allLines[i]);
            return result;
        }

        /// <summary>读最近 N 行（UI 只读展示用），返回值再次脱敏以兼容旧日志。</summary>
        public string[] Tail(int maxLines)
        {
            lock (_gate)
            {
                try
                {
                    if (!File.Exists(_file)) return new string[0];
                    var all = File.ReadAllLines(_file, Encoding.UTF8);
                    return RedactTailLines(all, maxLines);
                }
                catch (Exception)
                {
                    return new string[0];
                }
            }
        }

        private static string Esc(string v)
        {
            if (v == null) return string.Empty;
            return v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }
}
