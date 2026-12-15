using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using SteamToolbox.Core.Switching;
using SteamToolbox.Core.Write;

namespace SteamToolbox.UI
{
    /// <summary>
    /// 切换计划与执行。计划始终先展示；模拟目录执行整份动作表，
    /// 真实目录需要在设置里确认路径后再单独确认一次，执行器仍然逐步校验、
    /// 失败按逆序回滚。
    /// </summary>
    public sealed class SwitchPreviewForm : Form
    {
        public bool ExecutionAttempted { get; private set; }

        public SwitchPreviewForm(
            SwitchPlan plan,
            bool simulation,
            string steamRoot,
            string dataRoot,
            string backupRoot,
            string ostSourceRoot,
            SwitchRealOptions realOptions)
        {
            Text = "环境切换 — " + (plan == null ? "无计划" : plan.DisplayName)
                + (simulation ? "（模拟目录）" : "（真实目录）");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(880, 640);
            MinimumSize = new Size(680, 460);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            // 逐文件动作表由解析器给出，展示的是执行器真正会做的事；
            // 解析只探测存在性与 lua→manifest 白名单，不写任何文件。
            SwitchOperationPlan operations = null;
            if (plan != null)
            {
                try
                {
                    operations = SwitchOperationPlanner.Build(
                        plan.Preset, steamRoot, ostSourceRoot);
                }
                catch (Exception)
                {
                    operations = null;
                }
            }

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
                Text = "环境切换 — " + (plan == null ? "无计划" : plan.DisplayName)
                    + "\r\n目标目录：" + (string.IsNullOrWhiteSpace(steamRoot) ? "未选择" : steamRoot)
                    + BuildOperationSummary(operations)
                    + BuildActionSummary(plan, simulation, steamRoot, realOptions)
            };

            bool hasPlan = plan != null && operations != null;
            bool canExecute = hasPlan
                && !operations.HasConflicts
                && (simulation
                    ? SimulationRootGuard.IsMarked(steamRoot)
                    : realOptions != null && File.Exists(Path.Combine(steamRoot ?? string.Empty, "steam.exe")));

            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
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

            var execute = new FlatButton
            {
                Text = simulation ? "在模拟目录执行整个计划" : "执行切换（真实目录）",
                Width = 210,
                Dock = DockStyle.Left,
                Enabled = canExecute
            };

            var hint = new Label
            {
                Dock = DockStyle.Fill,
                Text = BuildHint(operations, simulation, canExecute, realOptions),
                Font = Theme.Sub(string.Empty).Font,
                ForeColor = Theme.TextSub,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false
            };

            execute.Click += delegate
            {
                SwitchPreset preset = plan.Preset;
                string confirm = BuildConfirmText(preset, plan, operations, simulation,
                    steamRoot, backupRoot, realOptions);
                if (MessageBox.Show(this, confirm,
                    simulation ? "确认模拟执行" : "确认在真实目录执行切换",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;

                ExecutionAttempted = true;
                execute.Enabled = false;
                Cursor = Cursors.WaitCursor;
                SwitchExecutionResult result;
                try
                {
                    result = SwitchPresetExecutor.Execute(
                        preset, steamRoot, dataRoot, backupRoot, ostSourceRoot, simulation, realOptions);
                }
                finally
                {
                    Cursor = Cursors.Default;
                }

                body.Text += (simulation ? "\r\n\r\n本次模拟执行：\r\n" : "\r\n\r\n本次真实切换：\r\n")
                    + result.Status + "：" + result.Message
                    + "\r\n动作：执行 " + result.StepsExecuted + " 步 · 跳过 " + result.StepsSkipped + " 项"
                    + (string.IsNullOrEmpty(result.SnapshotId)
                        ? string.Empty
                        : "\r\n快照 ID：" + result.SnapshotId)
                    + (string.IsNullOrEmpty(result.TransactionId)
                        ? string.Empty
                        : "\r\n事务 ID：" + result.TransactionId)
                    + (result.SafeHalt
                        ? "\r\n\r\n已进入 SAFE_HALT：请保留事务目录现场，不要继续任何写操作。"
                        : string.Empty);
                body.SelectionStart = body.TextLength;
                body.ScrollToCaret();

                if (result.Status == SwitchExecutionStatus.Committed)
                {
                    execute.Text = simulation ? "模拟执行已完成" : "切换已完成";
                    execute.Enabled = false;
                }
                else
                {
                    execute.Enabled = true;
                }
            };

            bottom.Controls.Add(hint);
            bottom.Controls.Add(execute);
            bottom.Controls.Add(close);

            AcceptButton = close;
            CancelButton = close;

            Controls.Add(body);
            Controls.Add(bottom);
            ActiveControl = close;
        }

        private static string BuildHint(
            SwitchOperationPlan operations, bool simulation, bool canExecute, SwitchRealOptions realOptions)
        {
            if (operations != null && operations.HasConflicts)
                return "计划存在阻断项，执行器会在写入前拒绝；上面已列出原因。";
            if (canExecute)
                return simulation
                    ? "会先创建并校验 config 目录级快照，再逐步执行、逐步校验。"
                    : "会先结束 Steam 进程并创建快照，再逐步执行、逐步校验；失败按逆序回滚。";
            if (!simulation && realOptions == null)
                return "未提供真实执行参数；只在设置页保存路径后才能真实切换。";
            if (!simulation)
                return "该目录没有 steam.exe；请到设置页选择正确的 Steam 目录。";
            return "当前目录不是带标记的模拟目录；只显示计划。";
        }

        private static string BuildConfirmText(
            SwitchPreset preset,
            SwitchPlan plan,
            SwitchOperationPlan operations,
            bool simulation,
            string steamRoot,
            string backupRoot,
            SwitchRealOptions realOptions)
        {
            var text = new StringBuilder();
            text.Append(simulation ? "本次只在已标记的模拟目录执行 " : "本次在真实 Steam 目录执行 ")
                .Append(plan.DisplayName).Append(" 的整份动作表。\r\n\r\n")
                .Append(ScopeText(preset)).Append("\r\n\r\n")
                .Append("共 ").Append(operations.Operations.Count).Append(" 步：\r\n");
            for (int i = 0; i < operations.Operations.Count; i++)
            {
                text.Append("  ").Append(i + 1).Append(". ")
                    .Append(operations.Operations[i].Text).Append("\r\n");
            }

            text.Append("\r\n目标目录：").Append(steamRoot).Append("\r\n")
                .Append("快照目录：").Append(backupRoot).Append("\r\n")
                .Append("\r\n会先创建并校验 config 目录级快照，再逐步执行并校验哈希；任一步失败按逆序回滚。\r\n");

            if (simulation)
            {
                text.Append("不会结束或启动任何进程，也不写 config.vdf。\r\n");
            }
            else
            {
                text.Append(realOptions.StopSteamFirst
                        ? "会先结束 steam / steamwebhelper / SteamTools 进程（最多等 5 秒）。\r\n"
                        : "不会自动结束进程；若 Steam 正在运行，执行器会直接拒绝。\r\n")
                    .Append("会按脚本同等逻辑处理 config.vdf：")
                    .Append(preset == SwitchPreset.Main
                        ? "保存小号配置快照并摘除假入库钥匙；\r\n"
                        : preset == SwitchPreset.AltSt
                            ? "用小号配置快照覆盖 config.vdf，并规整 stplug-in 下的 lua；\r\n"
                            : "不修改 config.vdf；\r\n")
                    .Append(realOptions.LaunchAfterSwitch
                        ? "完成后会启动" + (preset == SwitchPreset.AltSt ? " SteamTools.exe。\r\n" : " steam.exe。\r\n")
                        : "完成后不启动任何程序。\r\n");
            }

            text.Append("\r\n继续？");
            return text.ToString();
        }

        private static string BuildActionSummary(
            SwitchPlan plan, bool simulation, string steamRoot, SwitchRealOptions realOptions)
        {
            if (plan == null) return string.Empty;
            var text = new StringBuilder();
            text.Append("\r\n\r\n执行范围：")
                .Append(simulation ? "模拟目录可执行整份动作表" : "真实目录可执行整份动作表（逐次确认）");
            if (!simulation && realOptions != null)
            {
                text.Append("\r\n真实执行：")
                    .Append(realOptions.StopSteamFirst ? "自动结束 Steam 进程" : "不结束进程（运行中即拒绝）")
                    .Append(" · ")
                    .Append(realOptions.LaunchAfterSwitch ? "完成后启动对应程序" : "完成后不启动");
                text.Append("\r\nSteamTools.exe：")
                    .Append(string.IsNullOrWhiteSpace(realOptions.SteamToolsExe)
                        ? "未设置（小号模式将无法启动 SteamTools）"
                        : realOptions.SteamToolsExe);
                text.Append("\r\n小号 SteamID64：")
                    .Append(string.IsNullOrWhiteSpace(realOptions.SmallAccountId)
                        ? "未设置（大号模式会无条件保存快照）"
                        : realOptions.SmallAccountId);
            }
            return text.ToString();
        }

        private static string BuildOperationSummary(SwitchOperationPlan operations)
        {
            if (operations == null) return "\r\n\r\n逐文件动作：解析失败，未生成动作表。";
            var text = new StringBuilder();
            text.Append("\r\n\r\n逐文件动作（执行器实际会做的，共 ")
                .Append(operations.Operations.Count).Append(" 步）：");
            for (int i = 0; i < operations.Operations.Count; i++)
            {
                SwitchOperation operation = operations.Operations[i];
                text.Append("\r\n  ").Append(operation.Index + 1).Append(". ")
                    .Append(operation.Text);
            }
            if (operations.Operations.Count == 0)
            {
                text.Append("\r\n  （没有可执行动作）")
                    .Append("\r\n  0 步 = 这些文件现在都已经在该模式该在的位置。")
                    .Append("\r\n  如果你预期它应该搬文件，先确认设置页的 Steam 目录指向真正的安装目录。");
            }

            if (operations.Skipped.Count > 0)
            {
                text.Append("\r\n\r\n按计划跳过：");
                for (int i = 0; i < operations.Skipped.Count; i++)
                {
                    text.Append("\r\n  · [").Append(operations.Skipped[i].Area)
                        .Append("] ").Append(operations.Skipped[i].Reason);
                }
            }

            if (operations.HasConflicts)
            {
                text.Append("\r\n\r\n阻断项（存在即拒绝执行）：");
                for (int i = 0; i < operations.Conflicts.Count; i++)
                    text.Append("\r\n  × ").Append(operations.Conflicts[i]);
            }

            if (operations.SteamRoot != null)
                text.Append("\r\n\r\n动作目标是上面显示的 Steam 根目录；下面的路径均为相对路径。");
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
