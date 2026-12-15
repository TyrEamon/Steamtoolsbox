using System;
using System.Drawing;
using System.Windows.Forms;
using SteamToolbox.Core;

namespace SteamToolbox.UI.Pages
{
    /// <summary>备份恢复：W1 只展示设计中的事务流程与安全护栏，所有动作按钮禁用。</summary>
    public sealed class BackupPage : PageBase
    {
        private readonly SessionView _v;

        public BackupPage(SessionView view)
        {
            _v = view;

            var stack = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Theme.Bg
            };
            stack.Controls.Add(Theme.Title("备份恢复"));
            stack.Controls.Add(Theme.Sub("阶段二实现。W1 不创建快照、不写入、不还原任何真实文件。"));

            stack.Controls.Add(Card("快照（强制）", new[]
            {
                "任何写入前先落一份完整、保真的快照（不脱敏、不改字节、保留原始哈希）。",
                "快照与事务记录分目录存放；事务记录损坏时可从快照侧兜底。",
                "空间不足、目标文件被占用、快照未提交——任一条件不满足即拒绝继续。"
            }));

            stack.Controls.Add(Card("恢复事务", new[]
            {
                "① 预检（源备份哈希校验、目标可写、空间 ≥ 需求量 × 2）→ ② 快照 → ③ 写暂存 → ④ 原子替换 → ⑤ 校验哈希 → ⑥ 提交事务。",
                "原子替换使用 File.Replace(source: 暂存文件, destination: 目标文件, backupFileName: 原文件备份)。",
                "失败路径：可回滚 → 自动回滚并标记 rolled_back；回滚失败 → SAFE_HALT 停止一切写入并要求人工介入。",
                "恢复过程中再次崩溃：重启后据事务状态文件判定，未提交的一律先回滚。"
            }));

            stack.Controls.Add(Card("报告与备份的区别", new[]
            {
                "脱敏诊断报告：给人看、可上传，绝不能作为恢复来源（哈希必然不一致）。",
                "恢复备份：完整原始字节，只在本地受保护目录内，不出仓库、不上传。"
            }));

            var actionRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            actionRow.Controls.Add(Disabled("创建快照"));
            actionRow.Controls.Add(Disabled("从备份恢复"));
            actionRow.Controls.Add(Disabled("校验备份"));
            stack.Controls.Add(actionRow);

            var note = Theme.Sub("当前数据根：" + _v.Settings.DataRoot + "　备份根：" + _v.Settings.ResolvedBackupRoot + "（阶段二前不写入）");
            note.Margin = new Padding(0, 8, 0, 0);
            stack.Controls.Add(note);

            Controls.Add(stack);
        }

        public override void RefreshView()
        {
        }

        private static Control Card(string title, string[] lines)
        {
            var p = new Panel
            {
                Width = 880,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12),
                BorderStyle = BorderStyle.FixedSingle
            };
            var body = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false
            };
            body.Controls.Add(new Label { Text = title, Font = Theme.H2, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
            foreach (var line in lines)
            {
                body.Controls.Add(new Label
                {
                    Text = "· " + line,
                    Font = Theme.Body,
                    ForeColor = Theme.TextSub,
                    AutoSize = true,
                    MaximumSize = new Size(840, 0),
                    Margin = new Padding(0, 0, 0, 4)
                });
            }
            p.Controls.Add(body);
            p.Tag = body;
            return p;
        }

        private static FlatButton Disabled(string text)
        {
            return new FlatButton
            {
                Text = text,
                Width = 120,
                Enabled = false,
                BackColor = Color.FromArgb(0xF0, 0xF1, 0xF3),
                ForeColor = Theme.TextSub
            };
        }
    }
}
