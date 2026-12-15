using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Data;
using SteamToolbox.UI.Pages;

namespace SteamToolbox.UI
{
    public sealed class MainForm : Form
    {
        private static readonly string[] NavTitles = { "首页", "环境诊断", "备份恢复", "操作日志", "设置" };

        private readonly AppSettings _settings;
        private readonly OpLog _log;
        private readonly SessionView _view = new SessionView();
        private readonly Panel _host = new Panel();
        private readonly Label _status = new Label();
        private readonly List<Button> _nav = new List<Button>();
        private readonly PageBase[] _pages = new PageBase[5];
        private readonly Timer _slowTimer = new Timer();

        private int _current;

        public MainForm(AppSettings settings, OpLog log)
        {
            _settings = settings;
            _log = log;

            _view.Settings = settings;
            _view.Log = log;
            _view.ProfileName = MockDiagnostics.ProfileName;
            _view.Items = new List<CheckItem>();

            Text = "SteamToolbox — 环境管理器（W1 预览）";
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1080, 700);
            MinimumSize = new Size(900, 600);

            BuildChrome();
            BuildPages();

            _slowTimer.Interval = 900;
            _slowTimer.Tick += delegate { FinishSlowScan(); };

            Navigate(0);
            RunDiagnostics(false);
        }

        private void BuildChrome()
        {
            var left = new Panel
            {
                Dock = DockStyle.Left,
                Width = 176,
                BackColor = Color.White,
                Padding = new Padding(0, 12, 0, 0)
            };

            var brand = new Label
            {
                Text = "SteamToolbox",
                Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
                ForeColor = Theme.Text,
                Dock = DockStyle.Top,
                Height = 40,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0)
            };
            // WinForms 将后加入的 Top 控件放在前面。
            for (int i = NavTitles.Length - 1; i >= 0; i--)
            {
                int index = i;
                var b = new Button
                {
                    Text = NavTitles[i],
                    Tag = index,
                    Dock = DockStyle.Top,
                    Height = 40,
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(16, 0, 0, 0),
                    BackColor = Color.White,
                    ForeColor = Theme.Text,
                    Font = Theme.Body,
                    Cursor = Cursors.Hand
                };
                b.FlatAppearance.BorderSize = 0;
                b.Click += delegate { Navigate(index); };
                left.Controls.Add(b);
                _nav.Insert(0, b);
            }
            left.Controls.Add(brand);

            _host.Dock = DockStyle.Fill;
            _host.BackColor = Theme.Bg;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Color.White, Padding = new Padding(12, 0, 12, 0) };
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Font = new Font("Microsoft YaHei UI", 8f);
            _status.ForeColor = Theme.TextSub;
            _status.Text = BuildStatusText();
            bottom.Controls.Add(_status);

            Controls.Add(_host);
            Controls.Add(bottom);
            Controls.Add(left);
        }

        private string BuildStatusText()
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return string.Format("v{0}　·　数据根 {1}　·　W1 预览（虚构样本，未读写真实 Steam 目录）",
                v, _settings.DataRoot);
        }

        private void BuildPages()
        {
            _pages[0] = new HomePage(_view, delegate { Navigate(1); }, delegate { RunDiagnostics(false); }, delegate { RunDiagnostics(true); });
            _pages[1] = new DiagnosticsPage(_view, RunDiagnostics);
            _pages[2] = new BackupPage(_view);
            _pages[3] = new LogPage(_view);
            _pages[4] = new SettingsPage(_view);

            foreach (var p in _pages)
            {
                p.Visible = false;
                _host.Controls.Add(p);
            }
        }

        private void Navigate(int index)
        {
            if (index < 0 || index >= _pages.Length) return;
            _current = index;

            for (int i = 0; i < _pages.Length; i++)
            {
                bool active = i == index;
                _pages[i].Visible = active;
                if (active) _pages[i].BringToFront();

                var nav = _nav[i];
                nav.BackColor = active ? Color.FromArgb(0xE8, 0xEF, 0xFD) : Color.White;
                nav.ForeColor = active ? Theme.Accent : Theme.Text;
                nav.Font = active ? new Font(Theme.Body, FontStyle.Bold) : Theme.Body;
            }

            if (_pages[index] != null) _pages[index].RefreshView();
        }

        /// <summary>
        /// 诊断（W1）：先给出含"检测中"的部分结论，再异步补全慢项。
        /// 这样能直接验证"未确认不得显示通过"的规则。
        /// </summary>
        private void RunDiagnostics(bool full)
        {
            _log.Write("diag.start", "scope", full ? "full" : "default", "driver", "mock");

            _view.Items = MockDiagnostics.Build();
            _view.Verdict = VerdictEvaluator.Evaluate(_view.Items);
            _status.Text = BuildStatusText() + "　·　" + (full ? "全面诊断" : "默认诊断") + "进行中…";

            RefreshAll();

            _slowTimer.Stop();
            _slowTimer.Start();
        }

        private void FinishSlowScan()
        {
            _slowTimer.Stop();
            MockDiagnostics.ResolveSlow(_view.Items);
            _view.Verdict = VerdictEvaluator.Evaluate(_view.Items);

            _log.Write("diag.done",
                "level", _view.Verdict.Level.ToString(),
                "deviations", _view.Verdict.Deviations.ToString(),
                "unknown", _view.Verdict.UnknownIds.Count.ToString());

            _status.Text = BuildStatusText();
            RefreshAll();
        }

        private void RefreshAll()
        {
            _pages[_current].RefreshView();
            if (_current != 0) _pages[0].RefreshView();
            if (_current != 3) _pages[3].RefreshView();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _slowTimer.Stop();
            _slowTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
