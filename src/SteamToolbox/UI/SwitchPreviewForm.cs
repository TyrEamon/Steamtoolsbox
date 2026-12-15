using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using SteamToolbox.Core.Switching;
using SteamToolbox.Core.Write;

namespace SteamToolbox.UI
{
    /// <summary>
    /// 切换计划与执行。动作表放进可滚动列表，底部按钮固定在窗口里，
    /// 再长的计划也点得到；确认改成窗口内的两步（先「执行」，再「确认开始」），
    /// 不再弹一个塞满几十行的消息框。
    /// </summary>
    public sealed class SwitchPreviewForm : Form
    {
        public bool ExecutionAttempted { get; private set; }

        private readonly SwitchPlan _plan;
        private readonly SwitchOperationPlan _operations;
        private readonly bool _simulation;
        private readonly string _steamRoot;
        private readonly string _dataRoot;
        private readonly string _backupRoot;
        private readonly string _ostSourceRoot;
        private readonly SwitchRealOptions _realOptions;

        private FlatButton _execute;
        private FlatButton _close;
        private Label _hint;
        private Label _confirm;
        private Label _resultHead;
        private TextBox _resultBox;
        private bool _armed;

        public SwitchPreviewForm(
            SwitchPlan plan,
            bool simulation,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            string ostSourceRoot,
            SwitchRealOptions realOptions)
        {
            _plan = plan;
            _simulation = simulation;
            _steamRoot = steamRoot;
            _dataRoot = dataRoot;
            _backupRoot = backupRoot;
            _ostSourceRoot = ostSourceRoot;
            _realOptions = realOptions;

            Text = "环境切换 — " + (plan == null ? "无计划" : plan.DisplayName)
                + (simulation ? "（模拟目录）" : "（真实目录）");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            // 逐文件动作表由解析器给出，展示的是执行器真正会做的事；
            // 解析只探测存在性与 lua→manifest 白名单，不写任何文件。
            if (plan != null)
            {
                try
                {
                    _operations = SwitchOperationPlanner.Build(plan.Preset, steamRoot, ostSourceRoot);
                }
                catch (Exception)
                {
                    _operations = null;
                }
            }

            int stepCount = _operations == null ? 0 : _operations.Operations.Count;
            Rectangle work = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(
                Math.Min(900, Math.Max(700, work.Width - 160)),
                Math.Min(720, Math.Max(480, work.Height - 120)));
            MinimumSize = new Size(680, 420);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 7,
                Padding = new Padding(16, 12, 16, 12),
                BackColor = Theme.Bg
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56f));

            var head = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = Theme.H2,
                ForeColor = Theme.Text,
                Margin = new Padding(0, 0, 0, 6),
                Text = (simulation ? "模拟目录执行：" : "真实目录执行：")
                    + (plan == null ? "没有可切换的方案" : plan.DisplayName)
                    + "\r\n目标目录：" + (string.IsNullOrWhiteSpace(steamRoot) ? "未选择" : steamRoot)
            };

            var summary = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                MaximumSize = new Size(ClientSize.Width - 60, 0),
                ForeColor = Theme.TextSub,
                Margin = new Padding(0, 0, 0, 8),
                Text = ScopeText(plan == null ? SwitchPreset.Main : plan.Preset)
                    + BuildActionSummary(plan, simulation, realOptions)
            };

            var stepHead = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ForeColor = Theme.TextSub,
                Margin = new Padding(0, 4, 0, 2),
                Text = "下面这一份动作表是按你磁盘上的实际文件算出来的，共 " + stepCount + " 步；执行器就照它做。"
            };

            // 长路径必须能换行看全，所以用可换行的只读文本框而不是列表框
            var steps = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Mono,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Margin = new Padding(0, 0, 0, 6),
                Text = FillSteps(_operations)
            };
            steps.SelectionStart = 0;

            var tail = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                MaximumSize = new Size(ClientSize.Width - 60, 0),
                ForeColor = Theme.TextSub,
                Margin = new Padding(0, 0, 0, 4),
                Text = BuildTail(_operations)
            };
            tail.Visible = tail.Text.Length > 0;

            _resultHead = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ForeColor = Theme.TextSub,
                Margin = new Padding(0, 0, 0, 2),
                Visible = false
            };

            _resultBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Height = 96,
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                Font = Theme.Mono,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 0, 0, 6),
                Visible = false
            };

            var resultWrap = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 120,
                Margin = new Padding(0),
                Visible = false
            };
            resultWrap.Controls.Add(_resultBox);
            resultWrap.Controls.Add(_resultHead);
            _resultBox.Dock = DockStyle.Fill;
            _resultHead.Dock = DockStyle.Top;

            var bottom = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                BackColor = Theme.Bg
            };

            bool hasPlan = plan != null && _operations != null;
            bool canExecute = hasPlan
                && !_operations.HasConflicts
                && (simulation
                    ? SimulationRootGuard.IsMarked(steamRoot)
                    : realOptions != null && File.Exists(Path.Combine(steamRoot ?? string.Empty, "steam.exe")));

            _close = new FlatButton
            {
                Text = "关闭",
                Width = 96,
                DialogResult = DialogResult.OK
            };
            _close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _close.Location = new Point(0, 8);

            _execute = new FlatButton
            {
                Text = canExecute
                    ? (simulation ? "在模拟目录执行整个计划" : "执行切换…")
                    : "无法执行",
                Width = 240,
                Enabled = canExecute
            };
            _execute.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _execute.Location = new Point(0, 8);

            _hint = new Label
            {
                Dock = DockStyle.None,
                AutoSize = false,
                ForeColor = Theme.TextSub,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = BuildHint(_operations, simulation, canExecute, realOptions),
                Location = new Point(252, 8),
                Height = 36
            };

            bottom.Controls.Add(_hint);
            bottom.Controls.Add(_execute);
            bottom.Controls.Add(_close);
            bottom.Resize += delegate
            {
                _close.Left = Math.Max(0, bottom.Width - _close.Width);
                _hint.Width = Math.Max(120, _close.Left - _execute.Right - 24);
            };

            _execute.Click += delegate { OnExecuteClicked(); };

            // 第二步确认用整行大字写清后果，按钮旁边只放短句，避免长句被挤成一条缝
            _confirm = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                MaximumSize = new Size(ClientSize.Width - 60, 0),
                ForeColor = Theme.Bad,
                Margin = new Padding(0, 6, 0, 0),
                Visible = false
            };

            root.Controls.Add(head, 0, 0);
            root.Controls.Add(summary, 0, 1);
            root.Controls.Add(tail, 0, 3);
            root.Controls.Add(resultWrap, 0, 4);
            root.Controls.Add(_confirm, 0, 5);
            root.Controls.Add(bottom, 0, 6);

            // 动作表上方钉一行说明，列表自己滚动，窗口再矮也点得到底部按钮
            var stepWrap = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            stepWrap.Controls.Add(steps);
            stepWrap.Controls.Add(stepHead);
            steps.Dock = DockStyle.Fill;
            stepHead.Dock = DockStyle.Top;
            root.Controls.Add(stepWrap, 0, 2);

            AcceptButton = _close;
            CancelButton = _close;

            Controls.Add(root);
            ActiveControl = _close;

            summary.MaximumSize = new Size(ClientSize.Width - 60, 0);
            tail.MaximumSize = new Size(ClientSize.Width - 60, 0);
        }

        private void OnExecuteClicked()
        {
            if (_plan == null || _operations == null) return;

            // 两步确认：第一次只是把"真的要做什么"钉在按钮旁边，第二次才动手。
            if (!_armed)
            {
                _armed = true;
                _execute.Text = _simulation ? "确认：开始模拟执行" : "确认：现在真的开始切换";
                _hint.ForeColor = Theme.TextSub;
                _hint.Text = "再点一次左边这个按钮就开始。";
                _confirm.Text = BuildShortConfirm(_plan.Preset, _operations, _simulation, _realOptions);
                _confirm.Visible = true;
                return;
            }

            _armed = false;
            _confirm.Visible = false;
            ExecutionAttempted = true;
            _execute.Enabled = false;
            _execute.Text = "正在执行…";
            _hint.ForeColor = Theme.TextSub;
            _hint.Text = "正在按动作表逐步执行并校验，请不要关窗口。";
            Cursor = Cursors.WaitCursor;
            Application.DoEvents();

            SwitchExecutionResult result;
            try
            {
                result = SwitchPresetExecutor.Execute(
                    _plan.Preset, _steamRoot, _dataRoot, _backupRoot, _ostSourceRoot, _simulation, _realOptions);
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            var text = new StringBuilder();
            text.Append(result.Status).Append("：").Append(result.Message)
                .Append("\r\n动作：执行 ").Append(result.StepsExecuted).Append(" 步 · 跳过 ").Append(result.StepsSkipped).Append(" 项");
            if (!string.IsNullOrEmpty(result.SnapshotId)) text.Append("\r\n快照 ID：").Append(result.SnapshotId);
            if (!string.IsNullOrEmpty(result.TransactionId)) text.Append("\r\n事务 ID：").Append(result.TransactionId);
            if (result.SafeHalt)
                text.Append("\r\n\r\n已进入 SAFE_HALT：请保留事务目录现场，不要继续任何写操作。");

            _resultHead.Text = _simulation ? "本次模拟执行结果：" : "本次真实切换结果：";
            _resultHead.Visible = true;
            _resultBox.Text = text.ToString();
            _resultBox.Visible = true;
            _resultBox.Parent.Visible = true;

            _hint.ForeColor = result.Status == SwitchExecutionStatus.Committed ? Theme.Ok : Theme.Bad;
            _hint.Text = result.Status == SwitchExecutionStatus.Committed
                ? (_simulation ? "模拟执行完成。" : "切换完成。")
                : "没有切成功，原因见下面的结果。";

            if (result.Status == SwitchExecutionStatus.Committed)
            {
                _execute.Text = _simulation ? "模拟执行已完成" : "切换已完成";
                _execute.Enabled = false;
            }
            else
            {
                _execute.Text = "重试执行…";
                _execute.Enabled = true;
            }
        }

        private static string FillSteps(SwitchOperationPlan operations)
        {
            var text = new StringBuilder();
            if (operations == null)
                return "解析失败，未生成动作表。";
            if (operations.Operations.Count == 0)
            {
                text.Append("没有可执行动作：这些文件现在都已经在该模式该在的位置。\r\n")
                    .Append("如果你预期它应该搬文件，先确认设置页的 Steam 目录指向真正的安装目录。");
                return text.ToString();
            }
            for (int i = 0; i < operations.Operations.Count; i++)
            {
                SwitchOperation operation = operations.Operations[i];
                if (i > 0) text.Append("\r\n");
                text.Append((i + 1).ToString().PadLeft(3)).Append(". ").Append(operation.Text);
            }
            return text.ToString();
        }

        private static string BuildTail(SwitchOperationPlan operations)
        {
            if (operations == null) return string.Empty;
            var text = new StringBuilder();
            if (operations.Skipped.Count > 0)
            {
                text.Append("按计划跳过 ").Append(operations.Skipped.Count).Append(" 项：");
                int shown = 0;
                for (int i = 0; i < operations.Skipped.Count && shown < 4; i++, shown++)
                {
                    text.Append("\r\n· [").Append(operations.Skipped[i].Area)
                        .Append("] ").Append(operations.Skipped[i].Reason);
                }
                if (operations.Skipped.Count > shown)
                    text.Append("\r\n· 其余 ").Append(operations.Skipped.Count - shown).Append(" 项见「环境诊断」与操作日志。");
            }

            if (operations.HasConflicts)
            {
                if (text.Length > 0) text.Append("\r\n");
                text.Append("阻断项（存在即拒绝执行）：");
                for (int i = 0; i < operations.Conflicts.Count; i++)
                    text.Append("\r\n× ").Append(operations.Conflicts[i]);
            }
            return text.ToString();
        }

        /// <summary>两步确认时写在大字行里的后果清单：只讲会动到什么，不重复动作表。</summary>
        private static string BuildShortConfirm(
            SwitchPreset preset, SwitchOperationPlan operations, bool simulation, SwitchRealOptions realOptions)
        {
            if (simulation)
                return "再点一次就往模拟目录写 " + operations.Operations.Count + " 步并逐条校验；不会碰进程与 config.vdf。";

            var text = new StringBuilder();
            if (preset == SwitchPreset.Main && string.IsNullOrWhiteSpace(realOptions.SmallAccountId))
                text.Append("！小号 SteamID64 还没填：程序没法核对现在登录的是不是小号。")
                    .Append("如果你现在登的是大号，这一步会把大号配置存成「小号快照」，之后切小号会带着大号登录态。")
                    .Append("建议先去设置页填好小号 SteamID64。").Append("\r\n");
            text.Append("再点一次就真的动手，会做这些事：").Append("\r\n");
            text.Append("· 按上面那份动作表写 ").Append(operations.Operations.Count).Append(" 个文件，失败按逆序回滚").Append("\r\n");
            text.Append("· ")
                .Append(realOptions.StopSteamFirst ? "先结束 Steam / SteamTools 进程（最多等 5 秒）" : "Steam 正在运行就直接拒绝执行")
                .Append("\r\n");
            text.Append("· ")
                .Append(preset == SwitchPreset.Main
                    ? "保存小号配置快照，并摘掉 config.vdf 里的假入库钥匙"
                    : preset == SwitchPreset.AltSt
                        ? "用小号配置快照覆盖 config.vdf，并规整 stplug-in 下的 lua"
                        : "不修改 config.vdf")
                .Append("\r\n");
            text.Append("· ")
                .Append(LoginTargetText(preset, realOptions))
                .Append("\r\n");
            text.Append("· ")
                .Append(realOptions.LaunchAfterSwitch
                    ? "完成后启动" + (preset == SwitchPreset.AltSt ? " SteamTools.exe" : " steam.exe")
                    : "完成后不启动任何程序");
            return text.ToString();
        }

        /// <summary>账号这一步单独讲：文件切干净了，Steam 仍会按旧账号自动登录。</summary>
        private static string LoginTargetText(SwitchPreset preset, SwitchRealOptions realOptions)
        {
            bool toBig = preset == SwitchPreset.Main;
            string id = toBig ? realOptions.BigAccountId : realOptions.SmallAccountId;
            string which = toBig ? "大号" : "小号";
            if (string.IsNullOrWhiteSpace(id))
            {
                return "！" + which + " SteamID64 没填：切完 Steam 可能仍自动登录原来的账号"
                    + "（账号这一步只改 loginusers.vdf 与注册表 AutoLoginUser）";
            }
            return "把 Steam 的自动登录改成" + which + " " + id.Trim()
                + "（改 loginusers.vdf 与注册表 AutoLoginUser）";
        }

        private static string BuildHint(
            SwitchOperationPlan operations, bool simulation, bool canExecute, SwitchRealOptions realOptions)
        {
            if (operations != null && operations.HasConflicts)
                return "计划有阻断项，执行器会在写入前拒绝；原因见列表下方。";
            if (canExecute)
                return simulation
                    ? "会先快照再逐步执行、逐步校验。"
                    : "会先结束 Steam 并快照，再逐步执行；失败按逆序回滚。";
            if (!simulation && realOptions == null)
                return "没有真实执行参数；先在设置页保存路径。";
            if (!simulation)
                return "这个目录没有 steam.exe；到设置页选对 Steam 目录再试。";
            return "当前目录不是带标记的模拟目录；只显示计划。";
        }

        private static string BuildActionSummary(
            SwitchPlan plan, bool simulation, SwitchRealOptions realOptions)
        {
            if (plan == null) return string.Empty;
            var text = new StringBuilder();
            text.Append("\r\n").Append(simulation ? "范围：模拟目录可执行整份动作表" : "范围：真实目录，确认后立即动手");
            if (!simulation && realOptions != null)
            {
                text.Append(" · ")
                    .Append(realOptions.StopSteamFirst ? "自动结束 Steam 进程" : "不结束进程（运行中即拒绝）")
                    .Append(" · ")
                    .Append(realOptions.LaunchAfterSwitch ? "完成后启动对应程序" : "完成后不启动");
                if (plan.Preset == SwitchPreset.AltSt)
                    text.Append("\r\nSteamTools.exe：")
                        .Append(string.IsNullOrWhiteSpace(realOptions.SteamToolsExe)
                            ? "未设置（小号 ST 切完不会自动启动）"
                            : realOptions.SteamToolsExe);
                if (string.IsNullOrWhiteSpace(realOptions.SmallAccountId))
                    text.Append("\r\n小号 SteamID64：未设置 —— 程序无法核对当前登录的是不是小号，"
                        + (plan.Preset == SwitchPreset.Main
                            ? "这一步会把当前账号的配置存成「小号快照」。"
                            : "切小号时会直接覆盖 config.vdf。"));
                text.Append("\r\n自动登录账号：").Append(LoginTargetText(plan.Preset, realOptions));
            }
            return text.ToString();
        }

        private static string ScopeText(SwitchPreset preset)
        {
            switch (preset)
            {
                case SwitchPreset.Main:
                    return "大号：移出 K1 注入器、ST lua、按白名单逐文件移出假入库 manifest、"
                        + "移出 OST 三件套与 OST lua、停用 opensteamtool.toml、摘除 config.vdf 里的假入库钥匙。";
                case SwitchPreset.AltSt:
                    return "小号-ST：放回 K1 注入器与 ST lua、按暂存清单放回 manifest、"
                        + "移出 OST 三件套、停用 opensteamtool.toml、恢复小号 config.vdf 并规整 lua。";
                default:
                    return "小号-OST：移出 K1 注入器、从暂存区或配置源投放 OST 三件套、"
                        + "复制 lua 到 config\\lua、启用 opensteamtool.toml。";
            }
        }
    }
}
