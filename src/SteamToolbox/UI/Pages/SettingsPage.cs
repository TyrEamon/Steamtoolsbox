using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Log;
using SteamToolbox.Core.State;
using SteamToolbox.Core.Steam;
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
        private readonly ComboBox _profile = new ComboBox();
        private readonly Label _profileHint = Theme.Sub(string.Empty);
        private readonly Action _profileSaved;

        // 真实切换需要的外部位置与进程策略。
        private readonly TextBox _steamToolsExe = new TextBox();
        private readonly TextBox _ostSource = new TextBox();
        private readonly TextBox _smallId = new TextBox();
        private readonly TextBox _bigId = new TextBox();
        private readonly CheckBox _stopSteam = new CheckBox();
        private readonly CheckBox _launchAfter = new CheckBox();

        public SettingsPage(SessionView view) : this(view, null)
        {
        }

        public SettingsPage(SessionView view, Action profileSaved)
        {
            _v = view;
            _profileSaved = profileSaved;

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

            _profile.DropDownStyle = ComboBoxStyle.DropDownList;
            _profile.Width = 170;
            _profile.Items.Add(new ProfileChoice(ExpectedProfile.Unset));
            _profile.Items.Add(new ProfileChoice(ExpectedProfile.Main));
            _profile.Items.Add(new ProfileChoice(ExpectedProfile.AltSt));
            _profile.Items.Add(new ProfileChoice(ExpectedProfile.AltOst));
            _profileHint.MaximumSize = new Size(650, 0);
            _profileHint.Text = "保存在数据根的 state.json；修改数据根后从新位置读取，不迁移旧文件。";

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

            var profileFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var saveProfile = new FlatButton { Text = "保存 profile", Width = 110, Margin = new Padding(8, 0, 0, 0) };
            saveProfile.Click += delegate { SaveProfile(); };
            profileFlow.Controls.Add(_profile);
            profileFlow.Controls.Add(saveProfile);
            AddRow(grid, "期望 profile", profileFlow);
            AddRow(grid, string.Empty, _profileHint);

            _keep.Minimum = 1;
            _keep.Maximum = 100;
            _keep.Width = 80;
            AddRow(grid, "保留快照数", _keep);

            _steamToolsExe.Width = 500;
            _ostSource.Width = 500;
            _smallId.Width = 200;
            _bigId.Width = 200;
            var browseTools = new FlatButton { Text = "选择…", Width = 76, Margin = new Padding(8, 0, 0, 0) };
            browseTools.Click += delegate
            {
                using (var dialog = new OpenFileDialog
                {
                    Title = "选择 SteamTools.exe",
                    Filter = "可执行文件 (*.exe)|*.exe",
                    CheckFileExists = true
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) _steamToolsExe.Text = dialog.FileName;
                }
            };
            var toolsFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            toolsFlow.Controls.Add(_steamToolsExe);
            toolsFlow.Controls.Add(browseTools);
            AddRow(grid, "SteamTools.exe", toolsFlow);

            var browseOst = new FlatButton { Text = "选择…", Width = 76, Margin = new Padding(8, 0, 0, 0) };
            browseOst.Click += delegate
            {
                using (var dialog = new FolderBrowserDialog
                {
                    Description = "选择 OST 注入文件来源目录（含 dwmapi.dll / OpenSteamTool.dll）",
                    ShowNewFolderButton = false
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) _ostSource.Text = dialog.SelectedPath;
                }
            };
            var ostFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            ostFlow.Controls.Add(_ostSource);
            ostFlow.Controls.Add(browseOst);
            AddRow(grid, "OST 注入源", ostFlow);
            AddRow(grid, string.Empty, Theme.Sub("暂存区已有 OST 文件时优先用暂存区；这里只作为首次投放的来源。配置后点“保存设置”生效。"));

            AddRow(grid, "小号 SteamID64", _smallId);
            AddRow(grid, string.Empty, Theme.Sub(
                "用于判断“当前在线账号是不是小号”，切小号时也用它把 Steam 的自动登录指回小号。留空时大号切换会无条件保存小号配置快照（与脚本行为一致）。"));

            var pickBig = new FlatButton { Text = "从本机选…", Width = 96, Margin = new Padding(8, 0, 0, 0) };
            pickBig.Click += delegate
            {
                var accounts = LoginUsersFile.Read(_steamRoot.Text.Trim());
                if (accounts.Count == 0)
                {
                    MessageBox.Show(
                        "没读到 config\\loginusers.vdf 里的账号。先确认上面的 Steam 目录填对了，并至少用目标账号登录过一次 Steam。",
                        "没有可选的账号", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                SteamLoginAccount picked = AccountPickerForm.Pick(this, accounts);
                if (picked != null) _bigId.Text = picked.Id;
            };
            var bigFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            bigFlow.Controls.Add(_bigId);
            bigFlow.Controls.Add(pickBig);
            AddRow(grid, "大号 SteamID64", bigFlow);
            AddRow(grid, string.Empty, Theme.Sub(
                "切到大号时把 Steam 的自动登录改成这个号（改 loginusers.vdf 与注册表 AutoLoginUser）。"
                + "输入 17 位数字，例如 7656119…；要先用该号在本机登录过一次，账号才在清单里。"));

            _stopSteam.Text = "切换前自动结束 steam / steamwebhelper / SteamTools";
            _stopSteam.AutoSize = true;
            _stopSteam.Font = Theme.Body;
            _stopSteam.Margin = new Padding(0, 6, 0, 0);
            AddRow(grid, "进程处理", _stopSteam);

            _launchAfter.Text = "切换完成后启动对应程序（小号-ST 启 SteamTools，其余启 Steam）";
            _launchAfter.AutoSize = true;
            _launchAfter.Font = Theme.Body;
            AddRow(grid, string.Empty, _launchAfter);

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
            _steamToolsExe.Text = s.SteamToolsExe ?? string.Empty;
            _ostSource.Text = s.OstSourceRoot ?? string.Empty;
            _smallId.Text = s.SmallAccountId ?? string.Empty;
            _bigId.Text = s.BigAccountId ?? string.Empty;
            _stopSteam.Checked = s.StopSteamBeforeSwitch;
            _launchAfter.Checked = s.LaunchAfterSwitch;
            SelectProfile(_v.ExpectedProfile);
            _profileHint.Text = ProfileHint(_v.ExpectedProfileStatus);

            // 模拟模式的目录只来自命令行，不能在设置页改写为其他真实目录。
            bool editable = s.PersistSettings;
            _steamRoot.ReadOnly = !editable;
            _dataRoot.ReadOnly = !editable;
            _backupRoot.ReadOnly = !editable;
            _browseSteam.Enabled = editable;
            _steamToolsExe.ReadOnly = !editable;
            _ostSource.ReadOnly = !editable;
            _smallId.ReadOnly = !editable;
            _bigId.ReadOnly = !editable;
            _stopSteam.Enabled = editable;
            _launchAfter.Enabled = editable;
        }

        /// <summary>SteamID64 必须 17 位数字；留空表示不启用账号切换。</summary>
        private bool ValidAccountId(string text, string which)
        {
            string value = (text ?? string.Empty).Trim();
            if (value.Length == 0) return true;
            if (value.Length == 17)
            {
                bool digits = true;
                for (int i = 0; i < value.Length; i++)
                {
                    if (value[i] < '0' || value[i] > '9') { digits = false; break; }
                }
                if (digits) return true;
            }
            MessageBox.Show(
                which + " SteamID64 必须是 17 位数字（例如 76561199588502456），现在是“" + value + "”。",
                "账号格式不对", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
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
            bool dataRootChanged = !string.Equals(dataRoot, s.DataRoot, StringComparison.OrdinalIgnoreCase);
            if (!ValidAccountId(_smallId.Text, "小号") || !ValidAccountId(_bigId.Text, "大号")) return;
            var pending = new AppSettings
            {
                SteamRoot = steamRoot, DataRoot = dataRoot, BackupRoot = backupRoot,
                SnapshotKeep = (int)_keep.Value, ConfirmEveryWrite = _confirm.Checked,
                DiagnosticsOnStart = _onStart.Checked, PersistSettings = s.PersistSettings,
                SteamToolsExe = _steamToolsExe.Text.Trim(),
                OstSourceRoot = _ostSource.Text.Trim(),
                SmallAccountId = _smallId.Text.Trim(),
                BigAccountId = _bigId.Text.Trim(),
                StopSteamBeforeSwitch = _stopSteam.Checked,
                LaunchAfterSwitch = _launchAfter.Checked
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
            s.SteamToolsExe = _steamToolsExe.Text.Trim();
            s.OstSourceRoot = _ostSource.Text.Trim();
            s.SmallAccountId = _smallId.Text.Trim();
            s.BigAccountId = _bigId.Text.Trim();
            s.StopSteamBeforeSwitch = _stopSteam.Checked;
            s.LaunchAfterSwitch = _launchAfter.Checked;
            // 数据根可能已改变：期望 profile 必须从新的 state.json 重新读取，不能沿用旧根的值。
            _v.ReloadExpectedProfile();

            _v.Log.Write("settings.save",
                "steamRoot", s.SteamRoot,
                "dataRoot", s.DataRoot,
                "backupRoot", s.ResolvedBackupRoot,
                "confirmEveryWrite", s.ConfirmEveryWrite ? "1" : "0",
                "expectedProfile", _v.ProfileName);

            MessageBox.Show(s.PersistSettings
                    ? (dataRootChanged
                        ? "已保存。数据根变更需重启后对日志/运行目录生效；期望 profile 已从新数据根读取，旧 state.json 不会自动迁移。"
                        : "已保存。")
                    : "模拟目录验证：设置仅在本次进程中生效，不保存到私人配置。",
                "设置", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshView();
            if (_profileSaved != null) _profileSaved();
        }

        private void SaveProfile()
        {
            var s = _v.Settings;
            if (s == null) return;

            string displayedDataRoot = string.IsNullOrWhiteSpace(_dataRoot.Text)
                ? AppSettings.DefaultDataRoot()
                : _dataRoot.Text.Trim();
            if (!string.Equals(displayedDataRoot, s.DataRoot, StringComparison.OrdinalIgnoreCase))
            {
                SelectProfile(_v.ExpectedProfile);
                MessageBox.Show(
                    "数据根输入尚未保存。请先点击“保存设置”，再保存期望 profile。",
                    "期望 profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ExpectedProfile selected = SelectedProfile();
            try
            {
                LaunchOptions.ValidateDataRoot(s.SteamRoot, s.DataRoot);
            }
            catch (Exception)
            {
                SelectProfile(_v.ExpectedProfile);
                MessageBox.Show("数据根目录不能位于 Steam 目录内，请先修正路径。",
                    "期望 profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!ExpectedProfileStore.Save(s.DataRoot, selected))
            {
                // 保存失败时保持内存中的旧值，选择框也回到旧值。
                SelectProfile(_v.ExpectedProfile);
                MessageBox.Show(
                    "期望 profile 保存失败，原选择未改变。请检查目录权限；若 state.json 损坏或版本不支持，先保留原文件并人工处理。",
                    "期望 profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _v.ExpectedProfile = selected;
            _v.ExpectedProfileStatus = ExpectedProfileReadStatus.Ok;
            _profileHint.Text = ProfileHint(_v.ExpectedProfileStatus);
            _v.Log.Write("settings.profile", "profile", ExpectedProfiles.Display(selected));
            MessageBox.Show("期望 profile 已保存。", "期望 profile",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (_profileSaved != null) _profileSaved();
        }

        private ExpectedProfile SelectedProfile()
        {
            var choice = _profile.SelectedItem as ProfileChoice;
            return choice == null ? ExpectedProfile.Unset : choice.Value;
        }

        private void SelectProfile(ExpectedProfile profile)
        {
            foreach (object item in _profile.Items)
            {
                var choice = item as ProfileChoice;
                if (choice != null && choice.Value == profile)
                {
                    _profile.SelectedItem = choice;
                    return;
                }
            }
            _profile.SelectedIndex = 0;
        }

        private static string ProfileHint(ExpectedProfileReadStatus status)
        {
            if (status == ExpectedProfileReadStatus.Corrupt
                || status == ExpectedProfileReadStatus.Unsupported
                || status == ExpectedProfileReadStatus.InvalidRoot
                || status == ExpectedProfileReadStatus.IoError)
            {
                return "state.json 无法读取，按未设置处理；损坏或未知版本的文件不会被自动覆盖。";
            }
            return "保存在数据根的 state.json；修改数据根后从新位置读取，不迁移旧文件。";
        }

        private sealed class ProfileChoice
        {
            public readonly ExpectedProfile Value;

            public ProfileChoice(ExpectedProfile value)
            {
                Value = value;
            }

            public override string ToString()
            {
                return ExpectedProfiles.Display(Value);
            }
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
            body.Controls.Add(Line("当前功能：大号 / 小号-ST / 小号-OST 三种真实切换与模拟切换；切换先建快照、逐步校验、失败逆序回滚。"));
            body.Controls.Add(Line("说明：切换会结束 Steam 进程并处理 config.vdf；诊断仅报告已观测事实及其局限。"));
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
