using System.Drawing;
using System.Windows.Forms;
using SteamToolbox.Core.Switching;
using SteamToolbox.Core.Write;

namespace SteamToolbox.UI
{
    /// <summary>
    /// 切换计划预览。完整切换尚未开放；模拟目录可单独执行已实现的 K1 移动切片。
    /// </summary>
    public sealed class SwitchPreviewForm : Form
    {
        public bool ExecutionAttempted { get; private set; }

        public SwitchPreviewForm(
            SwitchPlan plan,
            bool simulation,
            string steamRoot,
            string dataRoot,
            string backupRoot)
        {
            Text = "切换预览 — " + (plan == null ? "无计划" : plan.DisplayName);
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(840, 620);
            MinimumSize = new Size(640, 440);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            var body = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                Font = Theme.Mono,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Text = plan == null ? "没有可显示的计划。" : plan.DisplayText
            };

            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                Padding = new Padding(0, 8, 0, 0),
                BackColor = Theme.Bg
            };
            var close = new FlatButton
            {
                Text = "关闭",
                Width = 88,
                DialogResult = DialogResult.OK
            };
            close.Dock = DockStyle.Right;
            bottom.Controls.Add(close);

            var execute = new FlatButton
            {
                Text = "仅模拟 K1 注入器移动",
                Width = 210,
                Dock = DockStyle.Left,
                Enabled = simulation
                    && plan != null
                    && (plan.Preset == SwitchPreset.Main
                        || plan.Preset == SwitchPreset.AltSt)
                    && SimulationRootGuard.IsMarked(steamRoot)
            };
            execute.Click += delegate
            {
                string scope = plan.Preset == SwitchPreset.Main
                    ? "把根目录 XInput1_4.dll 移入 config\\_st_parked"
                    : "把 config\\_st_parked\\XInput1_4.dll 移回根目录";
                string confirm = "本次仅在已标记的模拟目录执行 K1 注入器移动。\r\n\r\n"
                    + scope + "。\r\n"
                    + "会先创建并校验 config 目录级快照，并记录事务。\r\n"
                    + "不会执行计划中的 Lua、manifest、OST 或 config.vdf 步骤。\r\n\r\n"
                    + "继续？";
                if (MessageBox.Show(this, confirm, "确认模拟 K1 移动",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;

                ExecutionAttempted = true;
                execute.Enabled = false;
                SwitchExecutionResult result = SwitchExecutionService.Execute(
                    plan.Preset, steamRoot, dataRoot, backupRoot, true);
                body.Text += "\r\n\r\n本次模拟 K1 操作：\r\n"
                    + result.Status + "：" + result.Message
                    + (string.IsNullOrEmpty(result.SnapshotId)
                        ? string.Empty
                        : "\r\n快照 ID：" + result.SnapshotId)
                    + (string.IsNullOrEmpty(result.TransactionId)
                        ? string.Empty
                        : "\r\n事务 ID：" + result.TransactionId);
                if (result.Status == SwitchExecutionStatus.Committed)
                {
                    execute.Text = "模拟 K1 移动已完成";
                    execute.Enabled = false;
                }
                else
                {
                    execute.Enabled = true;
                }
            };
            bottom.Controls.Add(execute);
            AcceptButton = close;
            CancelButton = close;

            Controls.Add(body);
            Controls.Add(bottom);
            ActiveControl = close;
        }
    }
}
