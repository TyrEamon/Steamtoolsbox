using System.Drawing;
using System.Windows.Forms;
using SteamToolbox.Core.Switching;

namespace SteamToolbox.UI
{
    /// <summary>
    /// 只读切换计划预览。窗口只展示计划、前置条件、阻断和“执行尚未开放”，
    /// 不包含执行按钮，也不触碰真实目录或进程。
    /// </summary>
    public sealed class SwitchPreviewForm : Form
    {
        public SwitchPreviewForm(SwitchPlan plan)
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
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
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
            close.Anchor = AnchorStyles.Right;
            close.Left = ClientSize.Width - close.Width;
            bottom.Controls.Add(close);
            AcceptButton = close;
            CancelButton = close;

            Controls.Add(body);
            Controls.Add(bottom);
        }
    }
}
