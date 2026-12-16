using System;
using System.Collections.Generic;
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
        private readonly FlatButton _fetch = new FlatButton { Text = "查各源", Width = 130 };
        private readonly FlatButton _fetchHub = new FlatButton { Text = "从选中源取", Width = 140 };
        private readonly ListView _sources = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Width = 760,
            Height = 132,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Font = Theme.Body
        };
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
        private readonly TextBox _hubKey = new TextBox { Width = 260, UseSystemPasswordChar = true };
        private readonly FlatButton _saveKey = new FlatButton { Text = "保存", Width = 96 };
        private readonly TextBox _tyAuth = new TextBox { Width = 260, UseSystemPasswordChar = true };
        private readonly FlatButton _saveTy = new FlatButton { Text = "保存", Width = 96 };
        private readonly FlatButton _loginTy = new FlatButton { Text = "登录", Width = 96 };
        private readonly Label _quota = Theme.Sub(string.Empty);

        private string _text = string.Empty;
        private int _fetchedAppId;
        private HubcapPackage _package;
        private int _hubArmedAppId;
        private bool _armed;

        private readonly List<SourceProbe> _probes = new List<SourceProbe>();
        private HubcapStatus _hubcapStatus;
        private int _hubcapAppId;
        private int _hubcapRow = -1;
        private string _hubcapStatusMessage = string.Empty;
        private bool _quietPick;

        public ManifestPage(SessionView view)
        {
            _v = view;

            _backend.Items.Add("自动识别");
            _backend.Items.Add("SteamTools  →  config\\st-plug-in");
            _backend.Items.Add("OpenSteamTool  →  config\\lua");
            _backend.SelectedIndex = 0;
            _backend.SelectedIndexChanged += delegate { RefreshBackendHint(); Disarm(); };

            _result.MaximumSize = new Size(760, 0);
            _fetch.Click += delegate { StartScan(); };
            _fetchHub.Click += delegate { StartTake(); };
            _sources.Columns.Add("源", 190, HorizontalAlignment.Left);
            _sources.Columns.Add("有没有", 70, HorizontalAlignment.Left);
            _sources.Columns.Add("说明", 480, HorizontalAlignment.Left);
            _sources.SelectedIndexChanged += delegate { OnSourcePicked(); };
            _write.Click += delegate { OnWrite(); };
            _overwrite.CheckedChanged += delegate { Disarm(); };
            _appId.TextChanged += delegate { Disarm(); };
            _saveKey.Click += delegate { SaveHubcapKey(); };
            _saveTy.Click += delegate { SaveTingyuCookie(); };
            _loginTy.Click += delegate { LoginTingyu(); };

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
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var appRow = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            appRow.Controls.Add(_appId);
            appRow.Controls.Add(_fetch);
            appRow.Controls.Add(_fetchHub);
            rows.Controls.Add(RowLabel("App ID"), 0, 0);
            rows.Controls.Add(appRow, 1, 0);

            var sourceRow = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Theme.Card
            };
            sourceRow.Controls.Add(_sources);
            rows.Controls.Add(RowLabel("源"), 0, 1);
            rows.Controls.Add(sourceRow, 1, 1);

            var keyRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                BackColor = Theme.Card,
                Margin = new Padding(0)
            };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 276f));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116f));
            _hubKey.Dock = DockStyle.Fill;
            keyRow.Controls.Add(_hubKey, 0, 0);
            keyRow.Controls.Add(_saveKey, 1, 0);
            rows.Controls.Add(RowLabel("Hubcap 密钥"), 0, 2);
            rows.Controls.Add(keyRow, 1, 2);

            var tyRow = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                BackColor = Theme.Card,
                Margin = new Padding(0)
            };
            tyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200f));
            tyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
            tyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
            _tyAuth.Dock = DockStyle.Fill;
            tyRow.Controls.Add(_tyAuth, 0, 0);
            tyRow.Controls.Add(_saveTy, 1, 0);
            tyRow.Controls.Add(_loginTy, 2, 0);
            rows.Controls.Add(RowLabel("听雨 Cookie"), 0, 3);
            rows.Controls.Add(tyRow, 1, 3);

            _quota.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 4);
            rows.Controls.Add(_quota, 1, 4);

            rows.Controls.Add(RowLabel("写入后端"), 0, 5);
            rows.Controls.Add(_backend, 1, 5);

            _backendHint.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 6);
            rows.Controls.Add(_backendHint, 1, 6);

            rows.Controls.Add(RowLabel("预览"), 0, 7);
            rows.Controls.Add(_preview, 1, 7);

            _info.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 8);
            rows.Controls.Add(_info, 1, 8);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 9);
            rows.Controls.Add(_overwrite, 1, 9);

            var buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            buttons.Controls.Add(_write);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 10);
            rows.Controls.Add(buttons, 1, 10);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 11);
            rows.Controls.Add(_warn, 1, 11);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 12);
            rows.Controls.Add(_result, 1, 12);

            stack.Controls.Add(rows);

            var tip = Theme.Sub(
                "流程：填 appid → 点「查各源」。免费的 maniLuahub、cf-manifest-hub 一次全问一遍；听雨的蛙云清单要 Steam 登录，"
                + "把开发者工具里那整串 Cookie（sst_sess=…; cf_clearance=…）贴到「听雨 Cookie」再存，列表里才会真去取。"
                + "填了密钥还会免费查一次 Hubcap 的 /api/v1/status"
                + "（这个接口实测不计额度）。列表里写清每家「有 / 空壳 / 没有 / 失败」，一次就能看出谁有。"
                + "点一行选中你要的源，再点「从选中源取」。选 lua 源时正文在查询阶段就到手了，不会再发请求、不花额度；"
                + "只有选 Hubcap 才是真取包，花 1 次额度（那家给的是带对应版清单的整包）。"
                + "明确没有过的 appid 记进 hubcap-cache\\miss.txt，再点会先让你确认。"
                + "全部走系统代理，取过的会缓存。工具不会替你拉游戏档案，也不改加载器状态——那些仍由首页的模式切换负责。");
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
                string cookie = _v.Settings.TingyuCookie ?? string.Empty;
                if (!_tyAuth.Focused) _tyAuth.Text = cookie;
                LuaFetcher.TingyuUserAgent = _v.Settings.TingyuUserAgent ?? string.Empty;
            }
            RefreshBackendHint();
            RefreshQuota();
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

        /// <summary>听雨的 lua 要 Steam 登录态：Cookie 只存本机、也只发给听雨的域名。</summary>
        private void SaveTingyuCookie()
        {
            if (_v.Settings == null) return;
            string raw = _tyAuth.Text.Trim();
            _v.Settings.TingyuCookie = raw;
            _v.Settings.Save();
            _result.ForeColor = Theme.Ok;
            if (raw.Length == 0)
            {
                _result.Text = "已清空听雨 Cookie：那一家在列表里会显示「要登录」。";
                Disarm();
                return;
            }

            if (raw.IndexOf("sst_sess=", StringComparison.Ordinal) < 0)
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "这段里没看到 sst_sess= ：要在开发者工具里整串复制 Cookie（含 cf_clearance），只截一段会被挡。";
                Disarm();
                return;
            }

            _result.Text = "听雨 Cookie 已存到本机设置文件（只发给听雨的域名）。顺手塞进内置浏览器里，以后它自己续 Cloudflare 凭证。";
            string seed = raw;
            Task.Run(delegate
            {
                BrowserHarvest got = BrowserSession.Harvest(false, 6000, seed);
                if (got == null || !got.Ok) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (_v.Settings == null) return;
                        _v.Settings.TingyuCookie = got.Cookie;
                        if (!string.IsNullOrEmpty(got.UserAgent)) _v.Settings.TingyuUserAgent = got.UserAgent;
                        _v.Settings.Save();
                        LuaFetcher.TingyuUserAgent = _v.Settings.TingyuUserAgent ?? string.Empty;
                    });
                }
                catch (Exception)
                {
                    // 页面已经关掉就算了
                }
            });
            Disarm();
        }

        /// <summary>
        /// 听雨要 Steam 登录 + 过 Cloudflare，只有真浏览器能过：开一个独立 profile 的 Edge 窗口让用户登一次，
        /// 通过 DevTools 把 Cookie 和 UA 读回来。之后这份 profile 一直留着，凭证要过期时它自己会续。
        /// </summary>
        private async void LoginTingyu()
        {
            if (_v.Settings == null) return;
            if (BrowserSession.FindBrowser() == null)
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "这台机器没找到 Edge / Chrome，就在浏览器里整串复制 Cookie 贴上面那行。";
                return;
            }

            string seed = (_v.Settings.TingyuCookie ?? string.Empty).Trim();
            _loginTy.Enabled = false;
            _result.ForeColor = Theme.TextSub;
            _result.Text = "开了一个浏览器窗口：在里面用 Steam 登进去（Cloudflare 它会自己过）。登好了这里会自动收工。";

            BrowserHarvest got = await Task.Run(() => BrowserSession.Harvest(true, 240000, seed));
            _loginTy.Enabled = true;

            if (got == null || !got.Ok)
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = got == null ? "浏览器那边没回话" : got.Message;
                return;
            }

            _v.Settings.TingyuCookie = got.Cookie;
            if (!string.IsNullOrEmpty(got.UserAgent)) _v.Settings.TingyuUserAgent = got.UserAgent;
            _v.Settings.Save();
            LuaFetcher.TingyuUserAgent = _v.Settings.TingyuUserAgent ?? string.Empty;
            _tyAuth.Text = got.Cookie;
            _result.ForeColor = Theme.Ok;
            _result.Text = "登录态拿到了（连 Cloudflare 凭证一起存进这个 profile）。以后过期它自己续，实在续不上再点一次「登录」。";
            Disarm();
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

        private bool TryReadAppId(out int appId)
        {
            appId = 0;
            if (int.TryParse(_appId.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out appId) && appId > 0)
            {
                return true;
            }

            _result.ForeColor = Theme.Bad;
            _result.Text = "App ID 要填正整数，例如 646570。";
            return false;
        }

        private bool TryReadSteamRoot(out string root)
        {
            root = _v.Settings == null ? string.Empty : _v.Settings.SteamRoot;
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root)) return true;

            _result.ForeColor = Theme.Bad;
            _result.Text = "还没设置 Steam 目录：先去设置页选一次。";
            return false;
        }

        private void ResetFetchState(int appId)
        {
            Disarm();
            _hubArmedAppId = 0;
            _result.ForeColor = Theme.TextSub;
            _result.Text = "正在取 " + appId.ToString(CultureInfo.InvariantCulture) + " 的清单…";
            _info.Text = string.Empty;
            _preview.Text = string.Empty;
            _text = string.Empty;
            _package = null;
            _fetchedAppId = 0;
        }

        /// <summary>
        /// 查各源：把每个源都问一遍——lua 源本来就是免费，Hubcap 用不计额度的 /api/v1/status。
        /// 结论摆进列表，由用户挑一个源再取，不再替用户自动选源。
        /// </summary>
        private void StartScan()
        {
            string root;
            int appId;
            if (!TryReadSteamRoot(out root)) return;
            if (!TryReadAppId(out appId)) return;

            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();
            string cookie = (_v.Settings.TingyuCookie ?? string.Empty).Trim();
            ResetFetchState(appId);
            _fetch.Enabled = false;
            _fetchHub.Enabled = false;

            _sources.Items.Clear();
            _probes.Clear();
            _hubcapStatus = null;
            _hubcapStatusMessage = string.Empty;
            _hubcapRow = -1;
            _preview.Text = string.Empty;
            _info.Text = string.Empty;
            _result.ForeColor = Theme.TextSub;
            _result.Text = key.Length > 0
                ? "正在问 3 个源…（都不花额度，Hubcap 只查 status）"
                : "正在问 2 个免费源…（不花额度）";

            Task.Run(delegate
            {
                var http = new SystemProxyHttp();
                List<SourceProbe> probes = LuaFetcher.ProbeAll(appId, http, string.Empty, cookie);
                string renewedCookie = string.Empty;
                string renewedUa = string.Empty;

                // 听雨的凭证会过期：手上有一份却撞上 401/403 时，让真浏览器顺手续一次再问一遍。
                SourceProbe tingyu = null;
                foreach (SourceProbe p in probes)
                {
                    if (p != null && p.Name == LuaFetcher.TingyuName) { tingyu = p; break; }
                }

                if (tingyu != null && tingyu.State == SourceState.Failed && cookie.Length > 0
                    && (tingyu.Message.IndexOf("过期", StringComparison.Ordinal) >= 0
                        || tingyu.Message.IndexOf("Cloudflare", StringComparison.Ordinal) >= 0))
                {
                    BrowserHarvest fresh = BrowserSession.Harvest(false, 7000, cookie);
                    if (fresh.Ok)
                    {
                        renewedCookie = fresh.Cookie;
                        renewedUa = fresh.UserAgent;
                        SourceProbe again = LuaFetcher.Probe(appId, LuaFetcher.TingyuUrl(appId), http, renewedCookie);
                        for (int i = 0; i < probes.Count; i++)
                        {
                            if (probes[i] != null && probes[i].Name == LuaFetcher.TingyuName) probes[i] = again;
                        }
                    }
                }

                HubcapStatus status = null;
                string statusMessage = string.Empty;
                if (key.Length > 0) HubcapSource.TryReadStatus(appId, key, http, out status, out statusMessage);

                int occurrences;
                string appInfoMessage;
                AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (renewedCookie.Length > 0)
                        {
                            _v.Settings.TingyuCookie = renewedCookie;
                            if (renewedUa.Length > 0) _v.Settings.TingyuUserAgent = renewedUa;
                            _v.Settings.Save();
                            LuaFetcher.TingyuUserAgent = renewedUa;
                            _tyAuth.Text = renewedCookie;
                        }

                        OnScanned(appId, probes, status, statusMessage, presence, occurrences, appInfoMessage, key.Length > 0);
                        if (renewedCookie.Length > 0)
                        {
                            _result.ForeColor = Theme.Ok;
                            _result.Text = "听雨的登录态顺手换新了。";
                        }
                    });
                }
                catch (Exception)
                {
                    // 页面已释放时忽略回填。
                }
            });
        }

        private void OnScanned(
            int appId,
            List<SourceProbe> probes,
            HubcapStatus status,
            string statusMessage,
            AppInfoPresence presence,
            int occurrences,
            string appInfoMessage,
            bool hasKey)
        {
            _fetch.Enabled = true;
            _fetchHub.Enabled = true;
            _hubcapStatus = status;
            _hubcapStatusMessage = statusMessage;

            int found = 0;
            int firstGood = -1;

            _sources.BeginUpdate();
            _sources.Items.Clear();
            _probes.Clear();
            for (int i = 0; i < probes.Count; i++)
            {
                SourceProbe probe = probes[i];
                _probes.Add(probe);

                var item = new ListViewItem(probe.Name);
                item.SubItems.Add(probe.StateText);
                item.SubItems.Add(probe.Message);
                item.Tag = probe;
                _sources.Items.Add(item);

                if (probe.State == SourceState.Found)
                {
                    found++;
                    if (firstGood < 0) firstGood = _sources.Items.Count - 1;
                }
            }

            _hubcapRow = -1;
            if (hasKey)
            {
                string state;
                string note;
                if (status == null)
                {
                    state = "失败";
                    note = "状态没查到：" + statusMessage + "（选它取包会花 1 次额度）";
                }
                else if (status.NotFound)
                {
                    state = "没有";
                    note = status.Describe();
                }
                else
                {
                    state = "有";
                    note = status.Describe() + "（选它才花 1 次额度，带清单）";
                    found++;
                }

                var item = new ListViewItem(LuaFetcher.NameOf(HubcapSource.BaseUrl));
                item.SubItems.Add(state);
                item.SubItems.Add(note);
                item.Tag = null;
                _sources.Items.Add(item);
                _hubcapRow = _sources.Items.Count - 1;
                _hubcapAppId = appId;
            }
            _sources.EndUpdate();

            if (firstGood >= 0)
            {
                // 默认只选中第一个 lua 源，绝不替用户选中 Hubcap 那行（免得误点花额度）；
                // 也不去抢焦点，否则会触发一次迟到的选中事件把上面的结论盖掉。
                _quietPick = true;
                for (int i = 0; i < _sources.Items.Count; i++) _sources.Items[i].Selected = i == firstGood;
                _quietPick = false;
            }

            if (found == 0)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = hasKey
                    ? "各源都没有这个 appid（Hubcap 也确认过）。要么游戏太新，要么真没人做过。"
                    : "免费源都没有这个 appid；填了 Hubcap 密钥还能多查一家（那家带清单）。";
                _info.Text = AppInfoLine(presence, occurrences, appInfoMessage);
                return;
            }

            _result.ForeColor = Theme.Ok;
            _result.Text = "查到 " + found.ToString(CultureInfo.InvariantCulture)
                           + " 个源有。在列表里点你要的那个，再点「从选中源取」。";
            _info.Text = AppInfoLine(presence, occurrences, appInfoMessage)
                         + "\r\nlua 源查询时就已经取回正文，选它不再发请求、不花额度；Hubcap 那行选它取包才花 1 次额度。";
        }

        /// <summary>列表里换一行就把提示跟着换，别让人对着旧结论点。</summary>
        private void OnSourcePicked()
        {
            if (_quietPick) return;
            if (_sources.SelectedIndices.Count == 0) return;
            int row = _sources.SelectedIndices[0];
            if (row >= _sources.Items.Count) return;

            var probe = _sources.Items[row].Tag as SourceProbe;
            if (probe == null)
            {
                HubcapStatus status = _hubcapStatus;
                if (status != null && status.NotFound)
                {
                    _result.ForeColor = Theme.TextSub;
                    _result.Text = "Hubcap 这行是「没有」，选它也不会发取包请求（不会花额度）。";
                }
                else
                {
                    _result.ForeColor = Theme.Undetermined;
                    _result.Text = "已选 Hubcap（带清单）。点「从选中源取」会花 1 次额度。";
                }
                return;
            }

            if (probe.State == SourceState.Found)
            {
                _result.ForeColor = Theme.TextSub;
                _result.Text = "已选 " + probe.Name + "，点「从选中源取」用它这份（正文已经在手上，不再发请求）。";
            }
            else
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = probe.Name + " 这行是「" + probe.StateText + "」：" + probe.Message + "；换个源。";
            }
        }

        /// <summary>
        /// 用列表里选中的那个源。lua 源直接落盘；Hubcap 走取包（花 1 次额度，先按 status 兜一次）。
        /// </summary>
        private void StartTake()
        {
            string root;
            int appId;
            if (!TryReadSteamRoot(out root)) return;
            if (!TryReadAppId(out appId)) return;

            if (_sources.Items.Count == 0)
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "先点「查各源」，看谁有这个 appid。";
                return;
            }
            if (_sources.SelectedIndices.Count == 0)
            {
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "在列表里点一行，再点「从选中源取」。";
                return;
            }

            SourceProbe probe = _sources.Items[_sources.SelectedIndices[0]].Tag as SourceProbe;
            if (probe == null)
            {
                StartHubcapFetch(appId);
                return;
            }

            if (probe.State != SourceState.Found)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = probe.Name + "：" + probe.Message + "；换个源。";
                return;
            }

            ResetFetchState(appId);
            var fetched = new LuaFetchResult { Ok = true, AppId = appId, Text = probe.Text, Source = probe.Name };
            int occurrences;
            string appInfoMessage;
            AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
            OnFreeFetched(fetched, _hubcapStatus, _hubcapStatusMessage, presence, occurrences, appInfoMessage,
                (_v.Settings.HubcapKey ?? string.Empty).Trim().Length > 0);
        }

        /// <summary>
        /// Hubcap 取包：一次一个 appid，花 1 次额度。发请求前先免费问一次 status，源里没有就一分不花。
        /// </summary>
        private void StartHubcapFetch(int appId)
        {
            string root;
            if (!TryReadSteamRoot(out root)) return;

            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();
            if (key.Length == 0)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "要用 Hubcap 得先填密钥：在上面那行填好再点「保存」。只要 lua 的话选免费源就够。";
                return;
            }

            string hubCache = Path.Combine(_v.Settings.DataRoot ?? string.Empty, "hubcap-cache");
            if (HubcapSource.IsKnownMiss(hubCache, appId) && _hubArmedAppId != appId)
            {
                _hubArmedAppId = appId;
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "上次查过：Hubcap 库里没有 " + appId.ToString(CultureInfo.InvariantCulture)
                               + "（记在 hubcap-cache\\miss.txt）。要强制重试就再点一次；否则换个源。";
                return;
            }

            ResetFetchState(appId);
            _fetch.Enabled = false;
            _fetchHub.Enabled = false;

            Task.Run(delegate
            {
                var http = new SystemProxyHttp();

                HubcapStatus probe;
                string probeMessage;
                if (HubcapSource.TryReadStatus(appId, key, http, out probe, out probeMessage) && probe.NotFound)
                {
                    HubcapSource.RecordMiss(hubCache, appId);
                    try
                    {
                        BeginInvoke((Action)delegate { OnHubcapSkipped(probe); });
                    }
                    catch (Exception)
                    {
                        // 同上。
                    }
                    return;
                }

                HubcapFetchResult hub = HubcapSource.Fetch(appId, key, hubCache, new SystemProxyZipClient());
                int occurrences;
                string appInfoMessage;
                AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
                try
                {
                    BeginInvoke((Action)delegate { OnHubcapFetched(hub, presence, occurrences, appInfoMessage); });
                }
                catch (Exception)
                {
                    // 同上。
                }
            });
        }

        private void OnHubcapSkipped(HubcapStatus status)
        {
            _fetch.Enabled = true;
            _fetchHub.Enabled = true;
            RefreshQuota();
            _result.ForeColor = Theme.Undetermined;
            _result.Text = "没花额度。" + status.Describe() + "。";
            _info.Text = "发取包请求前先查了 /api/v1/status（这个接口不计额度），源里明确没有就不发请求。";
        }

        private void OnFreeFetched(
            LuaFetchResult fetched,
            HubcapStatus hubStatus,
            string hubStatusMessage,
            AppInfoPresence presence,
            int occurrences,
            string appInfoMessage,
            bool hasKey)
        {
            _fetch.Enabled = true;
            _fetchHub.Enabled = true;

            string hubLine = HubcapLine(hubStatus, hubStatusMessage, hasKey);

            if (fetched == null || !fetched.Ok)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "这个源没给到：" + (fetched == null ? "没有结果" : fetched.Message);
                if (hasKey && (hubStatus == null || hubStatus.Available))
                {
                    _result.Text += "　→ 想试试 Hubcap 的话，在列表里选它那行再取（花 1 次额度）。";
                }
                _info.Text = fetched == null || fetched.Tried.Count == 0
                    ? hubLine
                    : string.Join("　|　", fetched.Tried.ToArray()) + "\r\n" + hubLine;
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
            _result.Text = "取到了（" + fetched.Source + "）。" + script.Summary()
                           + (fetched.FromCache ? "　" + fetched.Describe() : string.Empty);
            _info.Text = AppInfoLine(presence, occurrences, appInfoMessage)
                         + "\r\n只有 lua：Steam 会用库里记录的清单，版本可能不是最新的。"
                         + "\r\n" + hubLine;
        }

        /// <summary>把 status 探针的结果写成一句人话；没密钥/查不到时说明原因，不吓人。</summary>
        private static string HubcapLine(HubcapStatus status, string message, bool hasKey)
        {
            if (!hasKey) return "Hubcap：没填密钥，跳过（免费源不受影响）。";
            if (status == null) return "Hubcap 状态没查到：" + message;
            if (status.NotFound) return status.Describe() + "（选它也不会发取包请求）。";
            return status.Describe() + "；要配套清单就在列表里选它那行再取。";
        }

        private void OnHubcapFetched(HubcapFetchResult hub, AppInfoPresence presence, int occurrences, string appInfoMessage)
        {
            _fetch.Enabled = true;
            _fetchHub.Enabled = true;
            RefreshQuota();

            if (hub == null)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "Hubcap 没有返回结果。";
                return;
            }

            if (!hub.Ok)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "Hubcap 没取到：" + hub.Message
                               + (hub.NotFound ? "（已记下，别再为这个 appid 花额度）" : string.Empty);
                _info.Text = hub.Tried.Count == 0 ? string.Empty : string.Join("　|　", hub.Tried.ToArray());
                return;
            }

            LuaScript script;
            string parseMessage;
            if (!LuaScript.TryParse(hub.Package.LuaText, out script, out parseMessage))
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "清单包里的 lua 解析失败：" + parseMessage;
                return;
            }

            _package = hub.Package;
            _text = hub.Package.LuaText;
            _fetchedAppId = hub.AppId;
            _preview.Text = NormalizeNewlines(hub.Package.LuaText);
            _result.ForeColor = presence == AppInfoPresence.Missing ? Theme.Undetermined : Theme.Ok;
            _result.Text = "取到了（Hubcap）。" + script.Summary() + "　"
                           + (hub.FromCache ? "用了上次的本地缓存，这次没花额度" : "这次花了 1 次额度");
            _info.Text = AppInfoLine(presence, occurrences, appInfoMessage) + "\r\n清单包：" + hub.Package.Summary();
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


