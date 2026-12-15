using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Manifest;

namespace SteamToolbox.UI.Pages
{
    /// <summary>
    /// 清单导入：输 appid → 从公开源取 lua → 按当前后端重排 → 写入 Steam 目录。
    /// 只写一个 lua 文件（可选先备份），不碰加载器、config.vdf 与进程。
    /// </summary>
    public sealed class ManifestPage : PageBase
    {
        private readonly SessionView _v;

        private readonly TextBox _appId = new TextBox { Width = 150 };
        private readonly FlatButton _fetch = new FlatButton { Text = "拉取清单", Width = 110 };
        private readonly ComboBox _backend = new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label _backendHint = Theme.Sub(string.Empty);
        private readonly TextBox _preview = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Height = 240,
            Width = 820,
            Font = Theme.Mono,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        private readonly Label _info = Theme.Sub(string.Empty);
        private readonly CheckBox _overwrite = new CheckBox { Text = "允许覆盖同名 lua（旧文件先备份）", AutoSize = true };
        private readonly FlatButton _write = new FlatButton { Text = "写入 Steam", Width = 150 };
        private readonly Label _warn = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(820, 0),
            ForeColor = Theme.Bad,
            Font = Theme.Body,
            Text = string.Empty
        };
        private readonly Label _result = Theme.Sub(string.Empty);

        private string _text = string.Empty;
        private int _fetchedAppId;
        private bool _armed;

        public ManifestPage(SessionView view)
        {
            _v = view;

            _backend.Items.Add("自动识别");
            _backend.Items.Add("SteamTools  →  config\\st-plug-in");
            _backend.Items.Add("OpenSteamTool  →  config\\lua");
            _backend.SelectedIndex = 0;
            _backend.SelectedIndexChanged += delegate { RefreshBackendHint(); Disarm(); };

            _result.MaximumSize = new Size(760, 0);
            _fetch.Click += delegate { StartFetch(); };
            _write.Click += delegate { OnWrite(); };
            _overwrite.CheckedChanged += delegate { Disarm(); };
            _appId.TextChanged += delegate { Disarm(); };

            var stack = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Theme.Bg
            };
            stack.Controls.Add(Theme.Title("清单导入"));
            stack.Controls.Add(Theme.Sub(
                "输 appid 从公开清单源取 lua，工具按当前后端（ST / OST）自动转成对应写法再写进 Steam 目录。"
                + "写完要重启 Steam 才生效；本机没拉过这个游戏的档案时，lua 写了也不会出现在库里。"));

            var rows = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                Width = 880,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12)
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var appRow = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            appRow.Controls.Add(_appId);
            appRow.Controls.Add(_fetch);
            rows.Controls.Add(RowLabel("App ID"), 0, 0);
            rows.Controls.Add(appRow, 1, 0);

            rows.Controls.Add(RowLabel("写入后端"), 0, 1);
            rows.Controls.Add(_backend, 1, 1);

            _backendHint.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 2);
            rows.Controls.Add(_backendHint, 1, 2);

            rows.Controls.Add(RowLabel("预览"), 0, 3);
            rows.Controls.Add(_preview, 1, 3);

            _info.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 4);
            rows.Controls.Add(_info, 1, 4);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 5);
            rows.Controls.Add(_overwrite, 1, 5);

            var buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            buttons.Controls.Add(_write);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 6);
            rows.Controls.Add(buttons, 1, 6);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 7);
            rows.Controls.Add(_warn, 1, 7);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 8);
            rows.Controls.Add(_result, 1, 8);

            stack.Controls.Add(rows);

            var tip = Theme.Sub(
                "说明：只从公开源取 lua（maniLuahub、cf-manifest-hub），走系统代理；取不到时用上次的本地缓存。"
                + "工具不会替你拉游戏档案，也不改加载器状态——那些仍然由首页的模式切换负责。");
            tip.MaximumSize = new Size(880, 0);
            stack.Controls.Add(tip);

            Controls.Add(stack);
            RefreshView();
        }

        public override void RefreshView()
        {
            RefreshBackendHint();
            Disarm();
        }

        private static Label RowLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = Theme.Body,
                ForeColor = Theme.TextSub,
                Margin = new Padding(0, 6, 8, 6)
            };
        }

        private void RefreshBackendHint()
        {
            string root = _v.Settings == null ? string.Empty : _v.Settings.SteamRoot;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                _backendHint.Text = "还没设置 Steam 目录：先去设置页选一次。";
                _backendHint.ForeColor = Theme.Bad;
                return;
            }

            LuaBackend? detected = LuaInstaller.Detect(root);
            string detectedText = detected == null
                ? "没检测到 ST / OST 加载器（当前是干净大号态）。写成哪套都可以，但要先启用对应工具才会生效。"
                : "当前检测到：" + (detected.Value == LuaBackend.OpenSteamTool ? "OpenSteamTool（config\\lua）" : "SteamTools（config\\st-plug-in）");

            _backendHint.Text = detectedText + "　Steam 目录：" + root;
            _backendHint.ForeColor = detected == null ? Theme.Undetermined : Theme.TextSub;
        }

        private LuaBackend? ResolveBackend(out string message)
        {
            message = string.Empty;
            string root = _v.Settings == null ? string.Empty : _v.Settings.SteamRoot;

            switch (_backend.SelectedIndex)
            {
                case 1:
                    return LuaBackend.SteamTools;
                case 2:
                    return LuaBackend.OpenSteamTool;
                default:
                    LuaBackend? detected = LuaInstaller.Detect(root);
                    if (detected == null)
                    {
                        message = "自动识别看不出当前是哪套后端（目录里没有加载器）。先在上面的下拉里手动选一个。";
                    }
                    return detected;
            }
        }

        private void Disarm()
        {
            _armed = false;
            _write.Text = "写入 Steam";
            _warn.Text = string.Empty;
        }

        private void StartFetch()
        {
            string root = _v.Settings == null ? string.Empty : _v.Settings.SteamRoot;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "还没设置 Steam 目录：先去设置页选一次。";
                return;
            }

            int appId;
            if (!int.TryParse(_appId.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out appId) || appId <= 0)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "App ID 要填正整数，例如 646570。";
                return;
            }

            Disarm();
            _fetch.Enabled = false;
            _result.ForeColor = Theme.TextSub;
            _result.Text = "正在取 " + appId.ToString(CultureInfo.InvariantCulture) + " 的清单…";
            _info.Text = string.Empty;
            _preview.Text = string.Empty;
            _text = string.Empty;
            _fetchedAppId = 0;

            string cacheDir = Path.Combine(_v.Settings.DataRoot ?? string.Empty, "lua-cache");
            var http = new SystemProxyHttp();

            Task.Run(delegate
            {
                LuaFetchResult fetched = LuaFetcher.Fetch(appId, cacheDir, http, string.Empty);
                int occurrences;
                string appInfoMessage;
                AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
                try
                {
                    BeginInvoke((Action)delegate { OnFetched(fetched, presence, occurrences, appInfoMessage); });
                }
                catch (Exception)
                {
                    // 页面已释放时忽略回填。
                }
            });
        }

        private void OnFetched(LuaFetchResult fetched, AppInfoPresence presence, int occurrences, string appInfoMessage)
        {
            _fetch.Enabled = true;

            if (!fetched.Ok)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "没取到：" + fetched.Message;
                _info.Text = fetched.Tried.Count == 0 ? string.Empty : string.Join("　|　", fetched.Tried.ToArray());
                return;
            }

            LuaScript script;
            string parseMessage;
            if (!LuaScript.TryParse(fetched.Text, out script, out parseMessage))
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "取回了内容但解析失败：" + parseMessage;
                return;
            }

            _text = fetched.Text;
            _fetchedAppId = fetched.AppId;
            _preview.Text = fetched.Text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");

            string appInfoLine;
            switch (presence)
            {
                case AppInfoPresence.Present:
                    appInfoLine = "本机已有该 appid 的档案痕迹（" + occurrences.ToString(CultureInfo.InvariantCulture) + " 处），写入后重启就能看到。";
                    break;
                case AppInfoPresence.Missing:
                    appInfoLine = "本机还没这个 appid 的档案：" + appInfoMessage + "。要先让 Steam 拉一次档案，lua 才会生效。";
                    break;
                default:
                    appInfoLine = "档案状态未知：" + appInfoMessage;
                    break;
            }

            _result.ForeColor = presence == AppInfoPresence.Missing ? Theme.Undetermined : Theme.Ok;
            _result.Text = "取到了。" + script.Summary() + "　" + fetched.Describe();
            _info.Text = appInfoLine;
        }

        private void OnWrite()
        {
            if (_text.Length == 0 || _fetchedAppId <= 0)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "先拉一份清单再写。";
                return;
            }

            string message;
            LuaBackend? backend = ResolveBackend(out message);
            if (backend == null)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = message;
                return;
            }

            string root = _v.Settings.SteamRoot;

            if (!_armed)
            {
                string relative = Path.Combine(LuaInstaller.ResolveRelative(root, backend.Value),
                    _fetchedAppId.ToString(CultureInfo.InvariantCulture) + ".lua");
                _armed = true;
                _write.Text = "确认：现在就写";
                _warn.Text = "将要写 1 个文件：" + relative + "\r\n"
                             + "同名文件已存在时：" + (_overwrite.Checked ? "先备份到备份目录，再覆盖" : "直接停下，不覆盖") + "\r\n"
                             + "不会动加载器、config.vdf、Steam 进程；写完需要你自己重启 Steam。"
                             + "再点一次这个按钮才会真的写。";
                return;
            }

            Disarm();
            _write.Enabled = false;
            _result.ForeColor = Theme.TextSub;
            _result.Text = "正在写入…";

            LuaInstallResult installed = LuaInstaller.Install(
                root,
                _v.Settings.ResolvedBackupRoot,
                _fetchedAppId,
                _text,
                backend.Value,
                _overwrite.Checked);

            _write.Enabled = true;
            _result.ForeColor = installed.Ok ? Theme.Ok : Theme.Bad;
            _result.Text = installed.Message + (installed.Steps.Count == 0
                ? string.Empty
                : "\r\n" + string.Join("\r\n", installed.Steps.ToArray()));
        }
    }
}
