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
        private readonly TextBox _hubKey = new TextBox { Width = 320, UseSystemPasswordChar = true };
        private readonly FlatButton _saveKey = new FlatButton { Text = "保存密钥", Width = 100 };
        private readonly Label _quota = Theme.Sub(string.Empty);

        private string _text = string.Empty;
        private int _fetchedAppId;
        private HubcapPackage _package;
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
            _saveKey.Click += delegate { SaveHubcapKey(); };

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

            var keyRow = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card, WrapContents = false };
            keyRow.Controls.Add(_hubKey);
            keyRow.Controls.Add(_saveKey);
            keyRow.Controls.Add(_quota);
            rows.Controls.Add(RowLabel("Hubcap 密钥"), 0, 1);
            rows.Controls.Add(keyRow, 1, 1);

            _quota.MaximumSize = new Size(420, 0);

            rows.Controls.Add(RowLabel("写入后端"), 0, 2);
            rows.Controls.Add(_backend, 1, 2);

            _backendHint.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 3);
            rows.Controls.Add(_backendHint, 1, 3);

            rows.Controls.Add(RowLabel("预览"), 0, 4);
            rows.Controls.Add(_preview, 1, 4);

            _info.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 5);
            rows.Controls.Add(_info, 1, 5);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 6);
            rows.Controls.Add(_overwrite, 1, 6);

            var buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            buttons.Controls.Add(_write);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 7);
            rows.Controls.Add(buttons, 1, 7);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 8);
            rows.Controls.Add(_warn, 1, 8);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 9);
            rows.Controls.Add(_result, 1, 9);

            stack.Controls.Add(rows);

            var tip = Theme.Sub(
                "取数顺序：填了 Hubcap 密钥就先取它的清单包（lua + 对应版本的 manifest），取不到再退回免费的公开源"
                + "（maniLuahub、cf-manifest-hub，只有 lua）。全部走系统代理，取过的会缓存在本机。"
                + "Hubcap 有每日额度限制，别拿它批量刷。工具不会替你拉游戏档案，也不改加载器状态——那些仍由首页的模式切换负责。");
            tip.MaximumSize = new Size(880, 0);
            stack.Controls.Add(tip);

            Controls.Add(stack);
            RefreshView();
        }

        public override void RefreshView()
        {
            if (_v.Settings != null)
            {
                string saved = _v.Settings.HubcapKey ?? string.Empty;
                if (!_hubKey.Focused) _hubKey.Text = saved;
            }
            RefreshBackendHint();
            Disarm();
        }

        private void SaveHubcapKey()
        {
            if (_v.Settings == null) return;
            _v.Settings.HubcapKey = _hubKey.Text.Trim();
            _v.Settings.Save();
            _result.ForeColor = Theme.Ok;
            _result.Text = _hubKey.Text.Trim().Length == 0
                ? "已清空密钥：只用免费的公开源（maniLuahub / cf-manifest-hub）。"
                : "密钥已存到本机设置文件（不会随程序或日志发出）。";
            RefreshQuota();
        }

        /// <summary>顺带看一眼今日额度；失败不打扰，只在标签上写一行。</summary>
        private void RefreshQuota()
        {
            if (_v.Settings == null) return;
            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();
            if (key.Length == 0)
            {
                _quota.Text = "没填密钥：只用免费源";
                _quota.ForeColor = Theme.TextSub;
                return;
            }

            _quota.Text = "正在查额度…";
            _quota.ForeColor = Theme.TextSub;
            var http = new SystemProxyHttp();
            Task.Run(delegate
            {
                HubcapUsage usage;
                string message;
                bool ok = HubcapSource.TryReadUsage(key, http, out usage, out message);
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        _quota.ForeColor = ok ? Theme.TextSub : Theme.Undetermined;
                        _quota.Text = ok ? usage.Describe() : "额度没查到：" + message;
                    });
                }
                catch (Exception)
                {
                    // 页面已释放时忽略回填。
                }
            });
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
            _package = null;
            _fetchedAppId = 0;

            string dataRoot = _v.Settings.DataRoot ?? string.Empty;
            string cacheDir = Path.Combine(dataRoot, "lua-cache");
            string hubCache = Path.Combine(dataRoot, "hubcap-cache");
            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();
            var http = new SystemProxyHttp();

            Task.Run(delegate
            {
                HubcapFetchResult hub = null;
                if (key.Length > 0)
                {
                    hub = HubcapSource.Fetch(appId, key, hubCache, new SystemProxyZipClient());
                }

                LuaFetchResult fetched = null;
                if (hub == null || !hub.Ok)
                {
                    fetched = LuaFetcher.Fetch(appId, cacheDir, http, string.Empty);
                }

                int occurrences;
                string appInfoMessage;
                AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
                try
                {
                    BeginInvoke((Action)delegate { OnFetched(hub, fetched, presence, occurrences, appInfoMessage); });
                }
                catch (Exception)
                {
                    // 页面已释放时忽略回填。
                }
            });
        }

        private void OnFetched(HubcapFetchResult hub, LuaFetchResult fetched, AppInfoPresence presence, int occurrences, string appInfoMessage)
        {
            _fetch.Enabled = true;

            string hubNote = hub == null
                ? "没填 Hubcap 密钥，只用免费源"
                : (hub.Ok ? (hub.FromCache ? "Hubcap：用了本地缓存" : "Hubcap：已取到清单包") : "Hubcap：" + hub.Message);

            if (hub != null && hub.Ok && hub.Package != null)
            {
                LuaScript hubScript;
                string hubParse;
                if (!LuaScript.TryParse(hub.Package.LuaText, out hubScript, out hubParse))
                {
                    _result.ForeColor = Theme.Bad;
                    _result.Text = "清单包里的 lua 解析失败：" + hubParse;
                    return;
                }

                _package = hub.Package;
                _text = hub.Package.LuaText;
                _fetchedAppId = hub.AppId;
                _preview.Text = NormalizeNewlines(hub.Package.LuaText);
                _result.ForeColor = presence == AppInfoPresence.Missing ? Theme.Undetermined : Theme.Ok;
                _result.Text = "取到了。" + hubScript.Summary() + "　" + hubNote;
                _info.Text = AppInfoLine(presence, occurrences, appInfoMessage) + "\r\n清单包：" + hub.Package.Summary();
                return;
            }

            if (fetched == null || !fetched.Ok)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "没取到：" + (fetched == null ? hubNote : fetched.Message);
                var tried = new System.Collections.Generic.List<string>();
                tried.Add(hubNote);
                if (fetched != null) tried.AddRange(fetched.Tried);
                _info.Text = tried.Count == 0 ? string.Empty : string.Join("　|　", tried.ToArray());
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

            _package = null;
            _text = fetched.Text;
            _fetchedAppId = fetched.AppId;
            _preview.Text = NormalizeNewlines(fetched.Text);

            _result.ForeColor = presence == AppInfoPresence.Missing ? Theme.Undetermined : Theme.Ok;
            _result.Text = "取到了。" + script.Summary() + "　" + fetched.Describe() + "　" + hubNote;
            _info.Text = AppInfoLine(presence, occurrences, appInfoMessage)
                         + "\r\n没有清单包，只写 lua：Steam 会用库里记录的清单，版本可能不是最新的。";
        }

        private static string AppInfoLine(AppInfoPresence presence, int occurrences, string message)
        {
            switch (presence)
            {
                case AppInfoPresence.Present:
                    return "本机已有该 appid 的档案痕迹（" + occurrences.ToString(CultureInfo.InvariantCulture) + " 处），写入后重启就能看到。";
                case AppInfoPresence.Missing:
                    return "本机还没这个 appid 的档案：" + message + "。要先让 Steam 拉一次档案，lua 才会生效。";
                default:
                    return "档案状态未知：" + message;
            }
        }

        private static string NormalizeNewlines(string text)
        {
            return text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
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
                string extra = _package == null
                    ? "没有清单包，只写 lua。\r\n"
                    : "另外把 " + _package.Manifests.Count.ToString(CultureInfo.InvariantCulture) + " 个清单文件放进 " +
                      HubcapInstaller.DepotCacheRelative + "（同名的跳过）。\r\n";
                _armed = true;
                _write.Text = "确认：现在就写";
                _warn.Text = "将要写：" + relative + "\r\n"
                             + extra
                             + "同名文件已存在时：" + (_overwrite.Checked ? "先备份到备份目录，再覆盖" : "直接停下，不覆盖 lua") + "\r\n"
                             + "不会动加载器、config.vdf、Steam 进程；写完需要你自己重启 Steam。"
                             + "再点一次这个按钮才会真的写。";
                return;
            }

            Disarm();
            _write.Enabled = false;
            _result.ForeColor = Theme.TextSub;
            _result.Text = "正在写入…";

            string backupRoot = _v.Settings.ResolvedBackupRoot;
            if (_package != null && _package.AppId == _fetchedAppId)
            {
                HubcapInstallResult hubInstalled = HubcapInstaller.Install(
                    root, backupRoot, _fetchedAppId, _package, backend.Value, _overwrite.Checked);
                _write.Enabled = true;
                _result.ForeColor = hubInstalled.Ok ? Theme.Ok : Theme.Bad;
                _result.Text = hubInstalled.Message + (hubInstalled.Steps.Count == 0
                    ? string.Empty
                    : "\r\n" + string.Join("\r\n", hubInstalled.Steps.ToArray()));
                return;
            }

            LuaInstallResult installed = LuaInstaller.Install(
                root,
                backupRoot,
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
