using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SteamToolbox.Core;

namespace SteamToolbox.UI.Pages
{
    /// <summary>
    /// 环境诊断：唯一允许展示技术细节的页面。
    /// 五列：名称 / 结果 / 期望 / 符合性 / 证据等级。技术细节集中在下方说明区。
    /// </summary>
    public sealed class DiagnosticsPage : PageBase
    {
        private readonly SessionView _v;
        private readonly Action<bool> _run;
        private readonly ListView _list = new ListView();
        private readonly Label _detail = new Label();
        private readonly Label _banner = new Label();
        private readonly Dictionary<string, ListViewGroup> _groups = new Dictionary<string, ListViewGroup>();

        public DiagnosticsPage(SessionView view, Action<bool> run)
        {
            _v = view;
            _run = run;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Theme.Bg
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            var title = Theme.Title("环境诊断");
            title.Margin = new Padding(0, 4, 18, 8);
            head.Controls.Add(title);

            var b1 = new FlatButton { Text = "默认诊断（只读）", Width = 140, Margin = new Padding(0, 4, 8, 8) };
            b1.Click += delegate { if (_run != null) _run(false); };
            var b2 = new FlatButton { Text = "全面诊断（只读）", Width = 140, Margin = new Padding(0, 4, 8, 8) };
            b2.Click += delegate { if (_run != null) _run(true); };
            head.Controls.Add(b1);
            head.Controls.Add(b2);
            root.Controls.Add(head, 0, 0);

            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.Dock = DockStyle.Fill;
            _list.Font = Theme.Body;
            _list.BackColor = Theme.Card;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.Columns.Add("检查项", 230);
            _list.Columns.Add("结果", 90);
            _list.Columns.Add("期望", 90);
            _list.Columns.Add("符合性", 90);
            _list.Columns.Add("证据等级", 110);
            _list.SelectedIndexChanged += delegate { ShowDetail(); };
            root.Controls.Add(_list, 0, 1);

            var foot = new Panel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
            _banner.Font = Theme.Body;
            _banner.ForeColor = Theme.TextSub;
            _banner.AutoSize = true;
            _banner.MaximumSize = new Size(900, 0);
            _banner.Text = "结果来自所选目录的只读探测；未实现项会显示未知。";
            _detail.Font = Theme.Mono;
            _detail.ForeColor = Theme.Text;
            _detail.AutoSize = true;
            _detail.MaximumSize = new Size(900, 0);
            _detail.Text = string.Empty;
            foot.Controls.Add(_detail);
            foot.Controls.Add(_banner);
            root.Controls.Add(foot, 0, 2);

            Controls.Add(root);
        }

        public override void RefreshView()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Groups.Clear();
            _groups.Clear();

            if (_v.Items != null)
            {
                foreach (var it in _v.Items)
                {
                    ListViewGroup g;
                    if (!_groups.TryGetValue(it.Group, out g))
                    {
                        g = new ListViewGroup(it.Group, it.Group);
                        _groups[it.Group] = g;
                        _list.Groups.Add(g);
                    }

                    var row = new ListViewItem(new string[]
                    {
                        it.Key ? "★ " + it.Id + "  " + it.Name : "   " + it.Id + "  " + it.Name,
                        _v.ResultText(it),
                        it.Id == "E2" && it.Expected == CheckResult.Present
                            ? "一致"
                            : (it.Expected.HasValue ? CheckItem.ResultText(it.Expected.Value) : "—"),
                        CheckItem.ConformanceText(it.ConformanceKind),
                        CheckItem.EvidenceText(it.Evi)
                    });
                    row.Group = g;
                    row.Tag = it;
                    row.ForeColor = ColorFor(it);
                    if (it.Key) row.Font = new Font(Theme.Body, FontStyle.Bold);
                    _list.Items.Add(row);
                }
            }

            _list.EndUpdate();

            var v = _v.Verdict;
            if (v != null) _banner.Text = v.CompletenessText + "　·　" + v.ConformanceText
                + "　·　结论：" + v.Headline + "　" + v.NotApplicableText
                + "\r\n本次检测目录：" + (_v.DiagnosticRoot ?? "尚未执行");
        }

        private void ShowDetail()
        {
            if (_list.SelectedItems.Count == 0) { _detail.Text = string.Empty; return; }
            var it = _list.SelectedItems[0].Tag as CheckItem;
            if (it == null) { _detail.Text = string.Empty; return; }
            _detail.Text = string.Format(
                "{0} {1}\r\n适用性：{2}　检测完整性：{3}　符合性：{4}\r\n依据：{5}",
                it.Key ? "[关键项]" : "[普通项]",
                it.Id + " " + it.Name,
                it.App == Applicability.NotApplicable ? "不适用" : "适用",
                it.App == Applicability.NotApplicable ? "不适用"
                    : (it.Result == CheckResult.Pending ? "检测中" : (it.IsChecked ? "已确定" : "未确定")),
                CheckItem.ConformanceText(it.ConformanceKind),
                it.Basis);
        }

        private static Color ColorFor(CheckItem it)
        {
            if (it.App == Applicability.NotApplicable) return Theme.NotApplicable;
            if (it.Result == CheckResult.Pending) return Theme.Busy;
            if (!it.IsChecked) return Theme.Undetermined;
            switch (it.ConformanceKind)
            {
                case Conformance.Conform: return Theme.Ok;
                case Conformance.Deviate: return Theme.Bad;
                default: return Theme.Undetermined;
            }
        }
    }
}
