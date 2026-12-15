using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SteamToolbox.Core.Steam;

namespace SteamToolbox.UI
{
    /// <summary>
    /// 从本机 loginusers.vdf 里挑一个账号填进设置页。
    /// 只读该文件，不改任何东西；挑完由调用方把 id 写进输入框。
    /// </summary>
    public sealed class AccountPickerForm : Form
    {
        private readonly ListBox _list = new ListBox();

        private AccountPickerForm(IList<SteamLoginAccount> accounts)
        {
            Text = "从本机已登录账号里选";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(460, 320);
            BackColor = Theme.Bg;

            Label hint = Theme.Sub(
                "读的是 Steam 目录下的 config\\loginusers.vdf（只读）。"
                + "标着「最近登录」的就是 Steam 现在会自动进的那个号。");
            hint.Dock = DockStyle.Top;
            hint.AutoSize = false;
            hint.Height = 48;
            hint.MaximumSize = Size.Empty;
            hint.Padding = new Padding(12, 10, 12, 0);

            _list.Dock = DockStyle.Fill;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.Font = Theme.Body;
            _list.IntegralHeight = false;
            for (int i = 0; i < accounts.Count; i++)
            {
                SteamLoginAccount account = accounts[i];
                _list.Items.Add(account.Describe() + (account.MostRecent ? "　← 最近登录" : string.Empty));
            }
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;

            var ok = new FlatButton { Text = "用这个", Width = 96, DialogResult = DialogResult.OK };
            var cancel = new FlatButton { Text = "取消", Width = 88, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 10, 12, 0)
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            Controls.Add(_list);
            Controls.Add(buttons);
            Controls.Add(hint);
            AcceptButton = ok;
            CancelButton = cancel;
            Accounts = accounts;
        }

        private IList<SteamLoginAccount> Accounts { get; set; }

        /// <summary>弹出选择框；取消或列表为空时返回 null。</summary>
        public static SteamLoginAccount Pick(IWin32Window owner, IList<SteamLoginAccount> accounts)
        {
            if (accounts == null || accounts.Count == 0) return null;
            using (var form = new AccountPickerForm(accounts))
            {
                if (form.ShowDialog(owner) != DialogResult.OK) return null;
                int index = form._list.SelectedIndex;
                return index >= 0 && index < accounts.Count ? accounts[index] : null;
            }
        }
    }
}
