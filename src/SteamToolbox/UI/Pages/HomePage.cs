using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Switching;

namespace SteamToolbox.UI.Pages
{
    public sealed class HomePage : PageBase
    {
        private readonly SessionView _v;
        private readonly Action _openDiagnostics;
        private readonly Action _runDefault;
        private readonly Action _runFull;
        private readonly Action<SwitchPreset> _previewSwitch;

        private readonly Label _envProfile = Value();
        private readonly Label _envAccount = Value();
        private readonly Label _envLoaded = Value();
        private readonly Label _envKernel = Value();
        private readonly Label _verdictHead = new Label();
        private readonly Label _verdictCompleteness = Theme.Sub(string.Empty);
        private readonly Label _verdictConformance = Theme.Sub(string.Empty);
        private readonly Label _verdictNotApplicable = Theme.Sub(string.Empty);
        private readonly Label _verdictCounts = Theme.Sub(string.Empty);
        private readonly FlowLayoutPanel _recent = new FlowLayoutPanel();

        public HomePage(SessionView view, Action openDiagnostics, Action runDefault, Action runFull)
            : this(view, openDiagnostics, runDefault, runFull, null)
        {
        }

        public HomePage(
            SessionView view,
            Action openDiagnostics,
            Action runDefault,
            Action runFull,
            Action<SwitchPreset> previewSwitch)
        {
            _v = view;
            _openDiagnostics = openDiagnostics;
            _runDefault = runDefault;
            _runFull = runFull;
            _previewSwitch = previewSwitch;

            var stack = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Bg
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            stack.Controls.Add(Theme.Title("首页"));
            stack.Controls.Add(Theme.Sub("只读诊断：结果来自所选目录；未实现、检测失败与未判定项会明确列出。"));

            stack.Controls.Add(EnvCard());
            stack.Controls.Add(VerdictCard());
            stack.Controls.Add(ActionsCard());
            stack.Controls.Add(RecentCard());

            Controls.Add(stack);
        }

        private Control EnvCard()
        {
            var p = Card("当前环境");
            AddField(p, "期望 profile", _envProfile);
            AddField(p, "账号记录", _envAccount);
            AddField(p, "加载状态", _envLoaded);
            AddField(p, "内核状态", _envKernel);
            return p;
        }

        private Control VerdictCard()
        {
            var p = Card("检查结果");

            _verdictHead.AutoSize = true;
            _verdictHead.Font = Theme.H2;
            _verdictHead.Margin = new Padding(0, 0, 0, 6);
            Body(p).Controls.Add(_verdictHead);
            Body(p).Controls.Add(_verdictCompleteness);
            Body(p).Controls.Add(_verdictConformance);
            Body(p).Controls.Add(_verdictNotApplicable);
            Body(p).Controls.Add(_verdictCounts);

            var more = new FlatButton { Text = "查看诊断详情", Width = 132, Margin = new Padding(0, 6, 0, 0) };
            more.Click += delegate { if (_openDiagnostics != null) _openDiagnostics(); };
            Body(p).Controls.Add(more);
            return p;
        }

        private Control ActionsCard()
        {
            var p = Card("常用操作");
            var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0) };

            var d1 = new FlatButton { Text = "默认诊断", Width = 104 };
            d1.Click += delegate { if (_runDefault != null) _runDefault(); };

            var d2 = new FlatButton { Text = "全面诊断", Width = 104 };
            d2.Click += delegate { if (_runFull != null) _runFull(); };

            var d3 = new FlatButton { Text = "打开日志目录", Width = 120 };
            d3.Click += delegate { OpenInExplorer(_v.Log.DirectoryPath); };

            flow.Controls.Add(d1);
            flow.Controls.Add(d2);
            flow.Controls.Add(d3);
            Body(p).Controls.Add(flow);

            Body(p).Controls.Add(new Label
            {
                Text = "环境切换（先看逐文件计划，确认后才会真的动手）",
                Font = Theme.Body,
                ForeColor = Theme.TextSub,
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 4)
            });
            var preview = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0)
            };
            preview.Controls.Add(PreviewButton("切换到大号", SwitchPreset.Main));
            preview.Controls.Add(PreviewButton("切换到小号 ST", SwitchPreset.AltSt));
            preview.Controls.Add(PreviewButton("切换到小号 OST", SwitchPreset.AltOst));
            Body(p).Controls.Add(preview);
            return p;
        }

        private FlatButton PreviewButton(string text, SwitchPreset preset)
        {
            var button = new FlatButton
            {
                Text = text,
                Width = 164,
                Enabled = _previewSwitch != null
            };
            button.Click += delegate { if (_previewSwitch != null) _previewSwitch(preset); };
            return button;
        }

        private Control RecentCard()
        {
            var p = Card("最近记录");
            _recent.Dock = DockStyle.Top;
            _recent.AutoSize = true;
            _recent.FlowDirection = FlowDirection.TopDown;
            _recent.WrapContents = false;
            Body(p).Controls.Add(_recent);
            return p;
        }

        public override void RefreshView()
        {
            _envProfile.Text = _v.ProfileName;
            _envAccount.Text = _v.AccountCandidateSummary(Find("A1"));
            _envLoaded.Text = _v.LoadedModuleSummary(Find("E1"));

            var k1 = Find("K1");
            var k2 = Find("K2");
            var k3 = Find("K3");
            string kernel = "未知";
            if (k1 != null && k2 != null && k3 != null)
            {
                if (k1.Result == CheckResult.Present) kernel = "检测到注入组件在盘（ST 痕迹）";
                else if (k2.Result == CheckResult.Present) kernel = "检测到 OST 组件在盘";
                else if (k3.Result == CheckResult.Present) kernel = "检测到 OST 配置在盘";
                else if (k1.IsChecked && k2.IsChecked && k3.IsChecked) kernel = "已检查的组件与配置均未在盘";
            }
            _envKernel.Text = kernel;

            var v = _v.Verdict;
            if (v == null)
            {
                _verdictHead.Text = "尚未诊断";
                _verdictHead.ForeColor = Theme.TextSub;
                _verdictCompleteness.Text = "运行默认诊断后显示结果。";
                _verdictConformance.Text = string.Empty;
                _verdictNotApplicable.Text = string.Empty;
                _verdictCounts.Text = string.Empty;
            }
            else
            {
                _verdictHead.Text = v.Level == VerdictLevel.L4
                    ? string.Format("结论：发现 {0} 项偏离预期；另有 {1} 项关键项未能检测", v.Deviations, v.KeyPending)
                    : (v.Level == VerdictLevel.L3
                        ? string.Format("结论：无法判定，{0} 项关键项未能确认", v.KeyUnknownIds.Count)
                        : "结论：" + v.Headline);
                _verdictHead.ForeColor = ColorForLevel(v.Level);
                _verdictCompleteness.Text = v.CompletenessText;
                _verdictConformance.Text = v.ConformanceText;
                _verdictNotApplicable.Text = v.KeyNotApplicable == 0 ? string.Empty
                    : "部分检查不适用，未验证项请查看诊断详情。";
                _verdictCounts.Text = string.Format("偏离 {0} 项  ·  关键项未确定 {1} 项  ·  推断证据 {2} 项",
                    v.Deviations, v.KeyUnknownIds.Count, v.Inferred);
            }

            _recent.Controls.Clear();
            if (_v.LatestDiagnosticLog != null)
                _recent.Controls.Add(Theme.Sub("最近诊断已完成并记录；未确认项请查看环境诊断。"));
            var tail = _v.Log.Tail(5);
            if (tail.Length == 0)
            {
                _recent.Controls.Add(Theme.Sub("（暂无记录）"));
            }
            else
            {
                for (int i = tail.Length - 1; i >= 0; i--)
                {
                    var lbl = new Label
                    {
                        Text = RecentText(tail[i]),
                        Font = Theme.Mono,
                        ForeColor = Theme.TextSub,
                        AutoSize = true,
                        Margin = new Padding(0, 0, 0, 2)
                    };
                    _recent.Controls.Add(lbl);
                }
            }
        }

        private CheckItem Find(string id)
        {
            if (_v.Items == null) return null;
            foreach (var i in _v.Items) if (i.Id == id) return i;
            return null;
        }

        private static string RecentText(string line)
        {
            var time = Regex.Match(line, "\"ts\":\"([^\"]*)\"");
            var ev = Regex.Match(line, "\"event\":\"([^\"]*)\"");
            string action;
            switch (ev.Groups[1].Value)
            {
                case "app.start": action = "启动程序"; break;
                case "app.exit": action = "退出程序"; break;
                case "settings.save": action = "保存设置"; break;
                case "settings.profile": action = "保存期望 profile"; break;
                case "report.export": action = "导出脱敏报告"; break;
                case "diag.start": action = "开始诊断"; break;
                case "diag.done": action = "诊断完成"; break;
                case "app.crash": action = "记录到程序异常"; break;
                default: action = "操作记录（详情见操作日志）"; break;
            }
            return (time.Success ? time.Groups[1].Value + "　" : string.Empty) + action;
        }

        private static Color ColorForLevel(VerdictLevel l)
        {
            switch (l)
            {
                case VerdictLevel.L1: return Theme.Ok;
                case VerdictLevel.L2: return Theme.Ok;
                case VerdictLevel.L3: return Theme.Undetermined;
                default: return Theme.Bad;
            }
        }

        private static Panel Card(string title)
        {
            var p = new Panel
            {
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12),
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BorderStyle = BorderStyle.FixedSingle
            };
            var h = new Label { Text = title, Font = Theme.H2, ForeColor = Theme.Text, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 8) };
            var body = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(0, 6, 0, 0)
            };
            p.Controls.Add(body);
            p.Controls.Add(h);
            p.Tag = body;
            return p;
        }

        private static FlowLayoutPanel Body(Panel card)
        {
            return card.Tag as FlowLayoutPanel;
        }

        private static void AddField(Panel card, string name, Label value)
        {
            var body = card.Tag as FlowLayoutPanel;
            if (body == null) return;

            var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 4), Dock = DockStyle.Fill };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.Controls.Add(new Label { Text = name, Font = Theme.Body, ForeColor = Theme.TextSub, AutoSize = true, Margin = new Padding(0) }, 0, 0);
            row.Controls.Add(value, 1, 0);
            body.Controls.Add(row);
        }

        private static Label Value()
        {
            return new Label { Text = "—", Font = Theme.Body, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0) };
        }

        private static void OpenInExplorer(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path)) System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception) { }
        }
    }
}
