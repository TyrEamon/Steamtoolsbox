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
        private readonly Label _stateTitle = new Label();
        private readonly Label _stateDetail = new Label();
        private readonly Label _stateAdvice = new Label();
        private readonly Label _stateEvidence = Theme.Sub(string.Empty);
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
            _stack = stack;

            stack.Controls.Add(Theme.Title("首页"));
            stack.Controls.Add(Theme.Sub("先看下面这一张卡：它直接告诉你现在能不能安全登大号。"));

            stack.Controls.Add(StateCard());
            stack.Controls.Add(EnvCard());
            stack.Controls.Add(VerdictCard());
            stack.Controls.Add(ActionsCard());
            stack.Controls.Add(RecentCard());

            Controls.Add(stack);
        }

        private TableLayoutPanel _stack;

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitCards();
        }

        /// <summary>卡片宽度跟着窗口走。卡里的正文是自动换行的长文本，宽度不限死就会被右边裁掉。</summary>
        private void FitCards()
        {
            if (_stack == null) return;

            int avail = Math.Max(420, Width - _stack.Margin.Horizontal - 2);
            _stack.MaximumSize = new Size(avail, 0);
            _stack.Width = avail;

            foreach (Control card in _stack.Controls)
            {
                int w = Math.Max(400, avail - card.Margin.Horizontal);
                card.MaximumSize = new Size(w, 0);
                card.Width = w;
            }

            RefreshStateWrap(avail);
        }

        private void RefreshStateWrap(int avail)
        {
            int w = Math.Max(320, avail - 56);
            var size = new Size(w, 0);
            _stateDetail.MaximumSize = size;
            _stateAdvice.MaximumSize = size;
            _stateEvidence.MaximumSize = size;
        }

        /// <summary>
        /// 首页第一张卡：给非专业用户的一句话结论 —— 现在是哪种环境、能不能登大号、要切就点哪个按钮。
        /// </summary>
        private Control StateCard()
        {
            var p = Card("现在是什么环境 · 能不能登大号");

            _stateTitle.AutoSize = true;
            _stateTitle.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            _stateTitle.Margin = new Padding(0, 0, 0, 6);
            Body(p).Controls.Add(_stateTitle);

            _stateDetail.AutoSize = true;
            _stateDetail.MaximumSize = new Size(720, 0);
            _stateDetail.Font = Theme.Body;
            _stateDetail.ForeColor = Theme.Text;
            _stateDetail.Margin = new Padding(0, 0, 0, 6);
            Body(p).Controls.Add(_stateDetail);

            _stateAdvice.AutoSize = true;
            _stateAdvice.MaximumSize = new Size(720, 0);
            _stateAdvice.Font = Theme.Body;
            _stateAdvice.ForeColor = Theme.Text;
            _stateAdvice.Margin = new Padding(0, 0, 0, 4);
            Body(p).Controls.Add(_stateAdvice);

            Body(p).Controls.Add(_stateEvidence);
            p.SizeChanged += delegate { WrapStateLabels(p); };
            return p;
        }

        /// <summary>标签按卡片实际宽度换行，窄窗口下也不会被裁掉右侧文字。</summary>
        private void WrapStateLabels(Control card)
        {
            int width = Math.Max(320, card.ClientSize.Width - 20);
            var size = new Size(width, 0);
            _stateTitle.MaximumSize = size;
            _stateDetail.MaximumSize = size;
            _stateAdvice.MaximumSize = size;
            _stateEvidence.MaximumSize = size;
            _stateDetail.Width = width;
            _stateAdvice.Width = width;
            _stateEvidence.Width = width;
        }

        private Control EnvCard()
        {
            var p = Card("细节：账号与组件");
            AddField(p, "期望模式", _envProfile);
            AddField(p, "登录的账号", _envAccount);
            AddField(p, "注入组件", _envLoaded);
            AddField(p, "在盘组件", _envKernel);
            return p;
        }

        private Control VerdictCard()
        {
            var p = Card("详细核对（可选，结果在「环境诊断」页）");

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

            EnvironmentState state = EnvironmentState.Probe(_v.Settings.SteamRoot);
            _stateTitle.Text = state.Title;
            _stateTitle.ForeColor = ColorForMode(state.Mode);
            _stateDetail.Text = state.Detail;
            _stateAdvice.Text = state.LoginAdvice;
            _stateAdvice.ForeColor = state.Mode == EnvironmentMode.BigClean ? Theme.Ok : Theme.Text;
            _stateEvidence.Text = "判定依据（只读）：" + state.EvidenceLine;

            var k1 = Find("K1");
            var k2 = Find("K2");
            var k3 = Find("K3");
            string kernel = "未知";
            if (k1 != null && k2 != null && k3 != null)
            {
                if (k1.Result == CheckResult.Present) kernel = "有 SteamTools 注入 dll（小号 ST 态的特征）";
                else if (k2.Result == CheckResult.Present) kernel = "有 OST 注入 dll（小号 OST 态的特征）";
                else if (k3.Result == CheckResult.Present) kernel = "只剩已停用的 OST 配置文件，不影响登大号";
                else if (k1.IsChecked && k2.IsChecked && k3.IsChecked) kernel = "没有注入组件";
            }
            _envKernel.Text = kernel;

            var v = _v.Verdict;
            if (v == null)
            {
                _verdictHead.Text = "还没做过详细核对";
                _verdictHead.ForeColor = Theme.TextSub;
                _verdictCompleteness.Text = "点上面的「默认诊断」可以做一次逐项核对；不看也不影响上面的环境结论。";
                _verdictConformance.Text = string.Empty;
                _verdictNotApplicable.Text = string.Empty;
                _verdictCounts.Text = string.Empty;
            }
            else
            {
                if (v.Level == VerdictLevel.L4)
                {
                    _verdictHead.Text = string.Format("有 {0} 项和预期不一致，建议点「切换到大号」修一遍", v.Deviations);
                    _verdictHead.ForeColor = Theme.Bad;
                }
                else if (v.Level == VerdictLevel.L3)
                {
                    _verdictHead.Text = string.Format("还有 {0} 项要 Steam 正在运行时才能核对", v.KeyUnknownIds.Count);
                    _verdictHead.ForeColor = Theme.TextSub;
                }
                else
                {
                    _verdictHead.Text = "核对通过：" + v.Headline;
                    _verdictHead.ForeColor = Theme.Ok;
                }

                _verdictCompleteness.Text = v.Level == VerdictLevel.L3
                    ? "这些项只影响细节判定，不影响上面的结论 —— 上面写着「干净的大号环境」就可以直接登大号。"
                    : "已核对 " + v.CompletenessText;
                _verdictConformance.Text = string.Empty;
                _verdictNotApplicable.Text = string.Empty;
                _verdictCounts.Text = v.Level == VerdictLevel.L3
                    ? "想知道具体是哪几项，去左边「环境诊断」页看。"
                    : string.Format("偏离 {0} 项 · 推断证据 {1} 项", v.Deviations, v.Inferred);
            }

            _verdictCompleteness.Visible = _verdictCompleteness.Text.Length > 0;
            _verdictConformance.Visible = _verdictConformance.Text.Length > 0;
            _verdictNotApplicable.Visible = _verdictNotApplicable.Text.Length > 0;
            _verdictCounts.Visible = _verdictCounts.Text.Length > 0;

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

        private static Color ColorForMode(EnvironmentMode m)
        {
            switch (m)
            {
                case EnvironmentMode.BigClean: return Theme.Ok;
                case EnvironmentMode.BigWithTraces: return Theme.Undetermined;
                case EnvironmentMode.SteamToolsSmall: return Theme.Accent;
                case EnvironmentMode.OstSmall: return Theme.Accent;
                case EnvironmentMode.Mixed: return Theme.Bad;
                default: return Theme.TextSub;
            }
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
