using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SteamToolbox.Core;

namespace SteamToolbox.UI.Pages
{
    /// <summary>操作日志：只读展示 oplog.jsonl 尾部，并可导出脱敏报告（报告不是恢复来源）。</summary>
    public sealed class LogPage : PageBase
    {
        private readonly SessionView _v;
        private readonly ListView _list = new ListView();
        private readonly Label _logNote = Theme.Sub(string.Empty);
        private static readonly Regex Ts = new Regex("\"ts\":\"([^\"]*)\"", RegexOptions.Compiled);
        private static readonly Regex Ev = new Regex("\"event\":\"([^\"]*)\"", RegexOptions.Compiled);

        public LogPage(SessionView view)
        {
            _v = view;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Bg };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
            var t = Theme.Title("操作日志");
            t.Margin = new Padding(0, 4, 18, 8);
            head.Controls.Add(t);

            var refresh = new FlatButton { Text = "刷新", Width = 76, Margin = new Padding(0, 4, 8, 8) };
            refresh.Click += delegate { RefreshView(); };
            var export = new FlatButton { Text = "导出脱敏报告", Width = 130, Margin = new Padding(0, 4, 8, 8) };
            export.Click += delegate { ExportReport(); };
            var open = new FlatButton { Text = "打开日志目录", Width = 120, Margin = new Padding(0, 4, 8, 8) };
            open.Click += delegate { OpenDir(_v.Log.DirectoryPath); };
            head.Controls.Add(refresh);
            head.Controls.Add(export);
            head.Controls.Add(open);
            root.Controls.Add(head, 0, 0);

            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.Dock = DockStyle.Fill;
            _list.Font = Theme.Body;
            _list.BackColor = Theme.Card;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.Columns.Add("时间", 160);
            _list.Columns.Add("事件", 200);
            _list.Columns.Add("内容", 620);
            root.Controls.Add(_list, 0, 1);

            var foot = new Panel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
            _logNote.MaximumSize = new Size(900, 0);
            foot.Controls.Add(_logNote);
            root.Controls.Add(foot, 0, 2);

            Controls.Add(root);
        }

        public override void RefreshView()
        {
            _logNote.Text = _v.DiagnosticLogError != null
                ? "最近诊断结果已保留，但诊断日志保存失败（" + _v.DiagnosticLogError + "）。请检查数据目录权限与剩余空间。"
                : (_v.LatestDiagnosticLog == null ? "操作记录与脱敏报告存放在数据根的 logs 目录。"
                    : "最近诊断已记录：" + Path.GetFileName(_v.LatestDiagnosticLog) + "；可通过打开日志目录查看。");
            _list.BeginUpdate();
            _list.Items.Clear();
            var lines = _v.Log.Tail(200);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i];
                string ts = Match(Ts, line);
                string ev = Match(Ev, line);
                string rest = line;
                if (rest.Length > 200) rest = rest.Substring(0, 200) + "…";
                _list.Items.Add(new ListViewItem(new[] { ts, ev, rest }));
            }
            _list.EndUpdate();
        }

        private void ExportReport()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# SteamToolbox 诊断报告（脱敏）");
                sb.AppendLine();
                sb.AppendLine("- 生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("- profile：" + (_v.ProfileName ?? "未设置"));
                sb.AppendLine("- 说明：本报告经脱敏处理，**不可**作为恢复来源；恢复必须使用完整保真的本地备份。");
                sb.AppendLine();

                var v = _v.Verdict;
                if (v != null)
                {
                    sb.AppendLine("## 结论");
                    sb.AppendLine();
                    sb.AppendLine("- " + v.Headline);
                    sb.AppendLine("- " + v.CompletenessText);
                    sb.AppendLine("- " + v.ConformanceText);
                    if (!string.IsNullOrEmpty(v.NotApplicableText)) sb.AppendLine("- " + v.NotApplicableText);
                    sb.AppendLine();
                }

                sb.AppendLine("## 检查项");
                sb.AppendLine();
                sb.AppendLine("| 项 | 名称 | 结果 | 期望 | 符合性 | 证据 | 依据 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
                if (_v.Items != null)
                {
                    foreach (var it in _v.Items)
                    {
                        sb.AppendLine(string.Format("| {0}{1} | {2} | {3} | {4} | {5} | {6} | {7} |",
                            it.Id, it.Key ? "★" : string.Empty,
                            it.Name,
                            it.App == Applicability.NotApplicable ? "—" : CheckItem.ResultText(it.Result),
                            it.Expected.HasValue ? CheckItem.ResultText(it.Expected.Value) : "—",
                            CheckItem.ConformanceText(it.ConformanceKind),
                            CheckItem.EvidenceText(it.Evi),
                            it.Basis ?? string.Empty));
                    }
                }

                string name = "report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".md";
                string path = Path.Combine(_v.Log.DirectoryPath, name);
                File.WriteAllText(path, Redactor.Clean(sb.ToString()), new UTF8Encoding(false));
                _v.Log.Write("report.export", "file", path);
                RefreshView();
                MessageBox.Show("已导出：" + path, "导出脱敏报告", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导出失败：" + Redactor.Clean(ex.Message), "导出脱敏报告",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string Match(Regex r, string s)
        {
            var m = r.Match(s);
            return m.Success ? m.Groups[1].Value : string.Empty;
        }

        private static void OpenDir(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path)) System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception) { }
        }
    }
}
