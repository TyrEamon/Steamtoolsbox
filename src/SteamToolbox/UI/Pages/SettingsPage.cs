using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Log;
using SteamToolbox.App;

namespace SteamToolbox.UI.Pages
{
    /// <summary>设置与关于。不提供 Defender 排除项、代理、自动更新、第三方工具路径（按 m14739 决定）。</summary>
    public sealed class SettingsPage : PageBase
    {
        private readonly SessionView _v;
        private readonly TextBox _steamRoot = new TextBox();
        private readonly TextBox _dataRoot = new TextBox();
        private readonly TextBox _backupRoot = new TextBox();
        private readonly FlatButton _browseSteam = new FlatButton { Text = "选择…", Width = 76 };
        private readonly NumericUpDown _keep = new NumericUpDown();
        private readonly CheckBox _confirm = new CheckBox();
        private readonly CheckBox _onStart = new CheckBox();

        public SettingsPage(SessionView view)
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
            stack.Controls.Add(Theme.Title("设置"));
            stack.Controls.Add(Theme.Sub("路径与保护策略。修改路径不会移动任何现有文件；真实配置写入需每次单独确认。"));

            var grid = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                Width = 880,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _steamRoot.Width = 500;
            _dataRoot.Width = 500;
            _backupRoot.Width = 500;

            var steamPath = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _browseSteam.Click += delegate
            {
                using (var dialog = new FolderBrowserDialog
                {
                    Description = "选择 Steam 安装目录",
                    ShowNewFolderButton = false
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) _steamRoot.Text = dialog.SelectedPath;
                }
            };
            steamPath.Controls.Add(_steamRoot);
            steamPath.Controls.Add(_browseSteam);
            AddRow(grid, "Steam 目录", steamPath);
            AddRow(grid, "数据根目录", _dataRoot);
            AddRow(grid, "备份根目录", _backupRoot);

            _keep.Minimum = 1;
            _keep.Maximum = 100;
            _keep.Width = 80;
            AddRow(grid, "保留快照数", _keep);

            _confirm.Text = "涉及真实重要配置文件的修改，每次单独确认";
            _confirm.AutoSize = true;
            _confirm.Font = Theme.Body;
            _confirm.Margin = new Padding(0, 6, 0, 0);
            AddRow(grid, "写前确认", _confirm);

            _onStart.Text = "启动后自动执行默认诊断（只读）";
            _onStart.AutoSize = true;
            _onStart.Font = Theme.Body;
            AddRow(grid, "启动诊断", _onStart);

            var save = new FlatButton { Text = "保存设置", Width = 110, Margin = new Padding(0, 10, 0, 0) };
            save.Click += delegate { SaveAll(); };
            AddRow(grid, string.Empty, save);

            stack.Controls.Add(grid);
            stack.Controls.Add(AboutCard());

            Controls.Add(stack);
        }

        public override void RefreshView()
        {
            var s = _v.Settings;
            _steamRoot.Text = s.SteamRoot;
            _dataRoot.Text = s.DataRoot;
            _backupRoot.Text = s.BackupRoot ?? string.Empty;
            _keep.Value = Math.Max(_keep.Minimum, Math.Min(_keep.Maximum, s.SnapshotKeep));
            _confirm.Checked = s.ConfirmEveryWrite;
            _onStart.Checked = s.DiagnosticsOnStart;

            // 模拟模式的目录只来自命令行，不能在设置页改写为其他真实目录。
            bool editable = s.PersistSettings;
            _steamRoot.ReadOnly = !editable;
            _dataRoot.ReadOnly = !editable;
            _backupRoot.ReadOnly = !editable;
            _browseSteam.Enabled = editable;
        }

        private void SaveAll()
        {
            var s = _v.Settings;
            string steamRoot = _steamRoot.Text.Trim();
            string dataRoot = string.IsNullOrWhiteSpace(_dataRoot.Text) ? AppSettings.DefaultDataRoot() : _dataRoot.Text.Trim();
            string backupRoot = _backupRoot.Text.Trim();

            // 模拟模式只允许使用 --simulation-root 与 --simulation-data-root/backups。
            if (!s.PersistSettings
                && (steamRoot != s.SteamRoot
                    || dataRoot != s.DataRoot
                    || backupRoot != (s.BackupRoot ?? string.Empty)))
            {
                MessageBox.Show(
                    "模拟目录验证：目录由启动参数固定，不能在设置页修改为其他路径。",
                    "路径固定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RefreshView();
                return;
            }

            try
            {
                LaunchOptions.ValidateDataRoot(steamRoot, dataRoot);
                DiagnosticLog.ValidateLocation(dataRoot, steamRoot);
                LaunchOptions.ValidateDataRoot(steamRoot, Path.GetDirectoryName(_v.Log.DirectoryPath));
                if (backupRoot.Length > 0) LaunchOptions.ValidateDataRoot(steamRoot, backupRoot);
            }
            catch (Exception ex)
            {
                MessageBox.Show(Redactor.Clean(ex.Message), "路径无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var pending = new AppSettings
            {
                SteamRoot = steamRoot, DataRoot = dataRoot, BackupRoot = backupRoot,
                SnapshotKeep = (int)_keep.Value, ConfirmEveryWrite = _confirm.Checked,
                DiagnosticsOnStart = _onStart.Checked, PersistSettings = s.PersistSettings
            };
            if (!pending.Save())
            {
                MessageBox.Show("设置保存失败，请检查配置目录权限。", "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            s.SteamRoot = steamRoot;
            s.DataRoot = dataRoot;
            s.BackupRoot = backupRoot;
            s.SnapshotKeep = (int)_keep.Value;
            s.ConfirmEveryWrite = _confirm.Checked;
            s.DiagnosticsOnStart = _onStart.Checked;

            _v.Log.Write("settings.save",
                "steamRoot", s.SteamRoot,
                "dataRoot", s.DataRoot,
                "backupRoot", s.ResolvedBackupRoot,
                "confirmEveryWrite", s.ConfirmEveryWrite ? "1" : "0");

            MessageBox.Show(s.PersistSettings ? "已保存。数据根变更需重启生效。"
                : "模拟目录验证：设置仅在本次进程中生效，不保存到私人配置。", "设置",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshView();
        }

        private static Control AboutCard()
        {
            var p = new Panel
            {
                Width = 880,
                Height = 152,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0),
                BorderStyle = BorderStyle.FixedSingle
            };
            var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

            var asm = Assembly.GetExecutingAssembly();
            string ver = asm.GetName().Version.ToString();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (info != null && !string.IsNullOrEmpty(info.InformationalVersion)) ver = info.InformationalVersion;

            body.Controls.Add(new Label { Text = "关于", Font = Theme.H2, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
            body.Controls.Add(Line("版本：" + ver));
            body.Controls.Add(Line("构建：GitHub Actions（windows-2025，Release，net48）"));
            body.Controls.Add(Line("当前功能：只读诊断与脱敏报告；备份页可手动创建/校验配置快照，从备份恢复仍未开放。"));
            body.Controls.Add(Line("说明：诊断仅报告已观测事实及其局限，不预测账号后果。"));
            p.Controls.Add(body);
            return p;
        }

        private static Label Line(string text)
        {
            return new Label
            {
                Text = text,
                Font = Theme.Body,
                ForeColor = Theme.TextSub,
                AutoSize = true,
                MaximumSize = new Size(840, 0),
                Margin = new Padding(0, 0, 0, 4)
            };
        }

        private static void AddRow(TableLayoutPanel grid, string label, Control control)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (!string.IsNullOrEmpty(label))
                grid.Controls.Add(new Label { Text = label, Font = Theme.Body, ForeColor = Theme.TextSub, AutoSize = true, Margin = new Padding(0, 8, 0, 8) }, 0, row);
            control.Margin = new Padding(0, 6, 0, 6);
            grid.Controls.Add(control, 1, row);
        }
    }
}
