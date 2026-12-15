using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Diag;
using SteamToolbox.Core.Log;
using SteamToolbox.Core.State;
using SteamToolbox.Core.Switching;
using SteamToolbox.UI.Pages;

namespace SteamToolbox.UI
{
    public sealed class MainForm : Form
    {
        private static readonly string[] NavTitles = { "首页", "环境诊断", "清单导入", "备份恢复", "操作日志", "设置" };

        private readonly AppSettings _settings;
        private readonly OpLog _log;
        private readonly IProcessFactSource _processFacts;
        private readonly IModuleFactSource _moduleFacts;
        private readonly SessionView _view = new SessionView();
        private readonly Panel _host = new Panel();
        private readonly Label _status = new Label();
        private readonly List<Button> _nav = new List<Button>();
        private readonly PageBase[] _pages = new PageBase[6];
        private int _diagnosticGeneration;

        private int _current;

        public MainForm(
            AppSettings settings,
            OpLog log,
            IProcessFactSource processFacts,
            IModuleFactSource moduleFacts)
        {
            _settings = settings;
            _log = log;
            // 正常启动由 Program 注入 Live；缺失时退回不查询进程/模块的默认来源，避免自检误读本机。
            _processFacts = processFacts ?? ProcessFactSources.Default;
            _moduleFacts = moduleFacts ?? ModuleFactSources.Default;

            _view.Settings = settings;
            _view.Log = log;
            _view.IsSimulation = !settings.PersistSettings;
            _view.SimulationSteamRoot = settings.SteamRoot;
            _view.SimulationDataRoot = settings.DataRoot;
            _view.SimulationBackupRoot = settings.ResolvedBackupRoot;
            _view.ReloadExpectedProfile();
            _view.Items = new List<CheckItem>();

            Text = "SteamToolbox — 环境管理器" + (settings.PersistSettings ? "" : "（模拟目录验证）");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 760);
            MinimumSize = new Size(900, 640);

            BuildChrome();
            BuildPages();

            Navigate(0);
            Shown += delegate
            {
                if (_settings.DiagnosticsOnStart && !string.IsNullOrWhiteSpace(_settings.SteamRoot))
                    RunDiagnostics(false);
                else _status.Text = BuildStatusText() + "　·　请选择 Steam 目录后执行诊断";
            };
        }

        private void BuildChrome()
        {
            var left = new Panel
            {
                Dock = DockStyle.Left,
                Width = 200,
                BackColor = Color.White,
                Padding = new Padding(0, 12, 0, 0)
            };

            var brand = new Label
            {
                Text = "SteamToolbox",
                Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
                ForeColor = Theme.Text,
                Dock = DockStyle.Top,
                Height = 40,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0)
            };
            // WinForms 将后加入的 Top 控件放在前面。
            for (int i = NavTitles.Length - 1; i >= 0; i--)
            {
                int index = i;
                var b = new Button
                {
                    Text = NavTitles[i],
                    Tag = index,
                    Dock = DockStyle.Top,
                    Height = 40,
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(16, 0, 0, 0),
                    BackColor = Color.White,
                    ForeColor = Theme.Text,
                    Font = Theme.Body,
                    Cursor = Cursors.Hand
                };
                b.FlatAppearance.BorderSize = 0;
                b.Click += delegate { Navigate(index); };
                left.Controls.Add(b);
                _nav.Insert(0, b);
            }
            left.Controls.Add(brand);

            _host.Dock = DockStyle.Fill;
            _host.BackColor = Theme.Bg;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Color.White, Padding = new Padding(12, 0, 12, 0) };
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Font = new Font("Microsoft YaHei UI", 8f);
            _status.ForeColor = Theme.TextSub;
            _status.Text = BuildStatusText();
            bottom.Controls.Add(_status);

            Controls.Add(_host);
            Controls.Add(bottom);
            Controls.Add(left);
        }

        private string BuildStatusText()
        {
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            string version = info == null ? asm.GetName().Version.ToString() : info.InformationalVersion.Split('+')[0];
            return string.Format("v{0}　·　诊断只读　·　备份页手动创建/校验快照　·　期望 {1}，未实现项保留未知{2}",
                version, _view.ProfileName, _settings.PersistSettings ? "" : "　·　模拟目录验证");
        }

        private void BuildPages()
        {
            _pages[0] = new HomePage(
                _view,
                delegate { Navigate(1); },
                delegate { RunDiagnostics(false); },
                delegate { RunDiagnostics(true); },
                ShowSwitchPreview);
            _pages[1] = new DiagnosticsPage(_view, RunDiagnostics);
            _pages[2] = new ManifestPage(_view);
            _pages[3] = new BackupPage(_view);
            _pages[4] = new LogPage(_view);
            _pages[5] = new SettingsPage(_view, RefreshHomeAndLog);

            foreach (var p in _pages)
            {
                p.Visible = false;
                _host.Controls.Add(p);
            }
        }

        private void ShowSwitchPreview(SwitchPreset preset)
        {
            if (preset == SwitchPreset.AltOst && !HasOstSource())
            {
                MessageBox.Show(
                    this,
                    "这台机器还没有 OST 注入源：设置页的“OST 注入源”为空，暂存区里也没有 OST 文件。\r\n"
                    + "只用 SteamTools 内核的话不需要 OST，直接切大号 / 小号 ST 就行。",
                    "OST 模式不可用",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            // 计划在窗体里先展示；真实目录上按逐文件动作执行，模拟目录只做演练。
            // 点下去立刻变成等待光标：计划是现场扫磁盘算出来的，慢一点也要让用户看见在动
            Cursor = Cursors.WaitCursor;
            SwitchPlan plan = SwitchPlanBuilder.Build(
                preset,
                _settings.SteamRoot,
                null,
                new SwitchFileSystemProbe());
            Cursor = Cursors.Default;
            bool executionAttempted;
            using (var dialog = new SwitchPreviewForm(
                plan,
                _view.IsSimulation,
                _settings.SteamRoot,
                _settings.DataRoot,
                _settings.ResolvedBackupRoot,
                _settings.OstSourceRoot,
                _view.IsSimulation ? null : BuildRealOptions()))
            {
                dialog.ShowDialog(this);
                executionAttempted = dialog.ExecutionAttempted;
            }
            if (executionAttempted) RunDiagnostics(false);
        }

        /// <summary>
        /// OST 模式需要注入源：设置里的 OST-Plus 目录，或者暂存区里已经收着的一套 OST 文件。
        /// </summary>
        private bool HasOstSource()
        {
            if (!string.IsNullOrEmpty(_settings.OstSourceRoot)
                && Directory.Exists(_settings.OstSourceRoot))
            {
                return true;
            }
            string parked = Path.Combine(
                _settings.SteamRoot ?? string.Empty, @"config\_st_parked\ost");
            return Directory.Exists(parked);
        }

        /// <summary>
        /// 真实执行参数来自设置页；未保存 Steam 目录时上层不会走到这里（计划本身就无法生成）。
        /// </summary>
        private SwitchRealOptions BuildRealOptions()
        {
            var options = SwitchRealOptions.Default(_settings.SmallAccountId);
            options.StopSteamFirst = _settings.StopSteamBeforeSwitch;
            options.LaunchAfterSwitch = _settings.LaunchAfterSwitch;
            options.SteamToolsExe = _settings.SteamToolsExe;
            return options;
        }

        private void Navigate(int index)
        {
            if (index < 0 || index >= _pages.Length) return;
            _current = index;

            for (int i = 0; i < _pages.Length; i++)
            {
                bool active = i == index;
                _pages[i].Visible = active;
                if (active) _pages[i].BringToFront();

                var nav = _nav[i];
                nav.BackColor = active ? Color.FromArgb(0xE8, 0xEF, 0xFD) : Color.White;
                nav.ForeColor = active ? Theme.Accent : Theme.Text;
                nav.Font = active ? new Font(Theme.Body, FontStyle.Bold) : Theme.Body;
            }

            if (_pages[index] != null) _pages[index].RefreshView();
        }

        /// <summary>
        /// 先显示检测中骨架，在后台对所选目录只读探测；不混用虚构样本。
        /// </summary>
        private async void RunDiagnostics(bool full)
        {
            if (string.IsNullOrWhiteSpace(_settings.SteamRoot))
            {
                _status.Text = "请先在设置中选择 Steam 安装目录。";
                Navigate(5);
                return;
            }
            int generation = ++_diagnosticGeneration;
            string root = _settings.SteamRoot;
            // 每轮开始时重新解析，确保设置页本轮保存的新备份根立即生效。
            string backupRoot = _settings.ResolvedBackupRoot;
            ExpectedProfile expectedProfile = _view.ExpectedProfile;
            _view.DiagnosticRoot = root;
            _view.Items = new List<CheckItem>();
            _view.S2FreeBytes = null;
            _view.S3EntryCount = null;
            _view.S3TotalBytes = null;
            _view.A3LatestUtc = null;
            foreach (var definition in DiagnosticCatalog.Items)
            {
                var pending = new CheckItem(definition.Id, definition.Name, definition.Group, definition.Key);
                pending.Basis = "等待本次只读探测完成";
                _view.Items.Add(pending);
            }
            _view.Verdict = VerdictEvaluator.Evaluate(_view.Items);
            _status.Text = BuildStatusText() + "　·　" + (full ? "全面诊断" : "默认诊断") + "进行中…";
            RefreshAll();
            string logPath = null;
            string logError = null;
            string dataRoot = System.IO.Path.GetDirectoryName(_log.DirectoryPath);
            try
            {
                DiagnosticsRun run = await Task.Run(() =>
                {
                    var result = DiagnosticsRunner.Run(
                        root, full, backupRoot, _processFacts, _moduleFacts, expectedProfile);
                    try { logPath = DiagnosticLog.Write(dataRoot, root, result); }
                    catch (Exception ex) { logError = ex.GetType().Name; }
                    return result;
                });
                if (IsDisposed || generation != _diagnosticGeneration) return;
                _view.Items = run.Items;
                _view.S2FreeBytes = run.S2FreeBytes;
                _view.S3EntryCount = run.S3EntryCount;
                _view.S3TotalBytes = run.S3TotalBytes;
                _view.A3LatestUtc = run.A3LatestUtc;
                _view.Verdict = VerdictEvaluator.Evaluate(run.Items);
                _view.LatestDiagnosticLog = logPath;
                _view.DiagnosticLogError = logError;
                _status.Text = BuildStatusText() + (logError == null ? "　·　诊断日志已记录" : "　·　诊断日志保存失败，请查看操作日志页");
                RefreshAll();
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _diagnosticGeneration) return;
                foreach (var item in _view.Items)
                {
                    item.Result = CheckResult.Unknown;
                    item.Basis = "诊断中断：" + ex.GetType().Name;
                }
                _view.S3EntryCount = null;
                _view.S3TotalBytes = null;
                _view.A3LatestUtc = null;
                _view.Verdict = VerdictEvaluator.Evaluate(_view.Items);
                _status.Text = "诊断未完成，请查看详情。";
                RefreshAll();
            }
        }

        private void RefreshAll()
        {
            _pages[_current].RefreshView();
            if (_current != 0) _pages[0].RefreshView();
            if (_current != 4) _pages[4].RefreshView();
        }

        /// <summary>profile 保存后只刷新依赖它的首页与日志页，避免覆盖设置页尚未保存的路径输入。</summary>
        private void RefreshHomeAndLog()
        {
            // 保存路径或期望配置后，旧诊断与旧 profile 的结论不能继续作为当前结果展示。
            // 同时使仍在后台运行的旧诊断结果失效。
            _diagnosticGeneration++;
            _view.Items = new List<CheckItem>();
            _view.Verdict = null;
            _view.DiagnosticRoot = null;
            _view.S2FreeBytes = null;
            _view.S3EntryCount = null;
            _view.S3TotalBytes = null;
            _view.A3LatestUtc = null;
            _view.LatestDiagnosticLog = null;
            if (_pages[0] != null) _pages[0].RefreshView();
            if (_pages[4] != null) _pages[4].RefreshView();
            _status.Text = BuildStatusText() + "　·　设置已更新，请重新诊断";
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _diagnosticGeneration++;
            base.OnFormClosed(e);
        }
    }
}
