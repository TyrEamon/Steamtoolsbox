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
        private readonly FlatButton _fetch = new FlatButton { Text = "拉取清单（免费）", Width = 180 };
        private readonly FlatButton _fetchHub = new FlatButton { Text = "Hubcap 取包", Width = 140 };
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
        private readonly Label _quota = Theme.Sub(string.Empty);

        private string _text = string.Empty;
        private int _fetchedAppId;
        private HubcapPackage _package;
        private int _hubArmedAppId;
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
            _fetchHub.Click += delegate { StartHubcapFetch(); };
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
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var appRow = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            appRow.Controls.Add(_appId);
            appRow.Controls.Add(_fetch);
            appRow.Controls.Add(_fetchHub);
            rows.Controls.Add(RowLabel("App ID"), 0, 0);
            rows.Controls.Add(appRow, 1, 0);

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
            rows.Controls.Add(RowLabel("Hubcap 密钥"), 0, 1);
            rows.Controls.Add(keyRow, 1, 1);

            _quota.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 2);
            rows.Controls.Add(_quota, 1, 2);

            rows.Controls.Add(RowLabel("写入后端"), 0, 3);
            rows.Controls.Add(_backend, 1, 3);

            _backendHint.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 4);
            rows.Controls.Add(_backendHint, 1, 4);

            rows.Controls.Add(RowLabel("预览"), 0, 5);
            rows.Controls.Add(_preview, 1, 5);

            _info.MaximumSize = new Size(760, 0);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 6);
            rows.Controls.Add(_info, 1, 6);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 7);
            rows.Controls.Add(_overwrite, 1, 7);

            var buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Card };
            buttons.Controls.Add(_write);
            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 8);
            rows.Controls.Add(buttons, 1, 8);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 9);
            rows.Controls.Add(_warn, 1, 9);

            rows.Controls.Add(new Label { AutoSize = true, Text = string.Empty }, 0, 10);
            rows.Controls.Add(_result, 1, 10);

            stack.Controls.Add(rows);

            var tip = Theme.Sub(
                "取数顺序：先点「拉取清单」走免费的公开源（maniLuahub、cf-manifest-hub，只有 lua，不花任何额度）。"
                + "点「拉取清单」时会顺手免费问一次 Hubcap 的 /api/v1/status（这个接口实测不计额度），直接告诉你源里有没有这个 appid。"
                + "要连对应版本的 manifest 一起要，再单独点「Hubcap 取包」——取包才花额度，且发请求前会先查 status，源里明确没有就一分不花。"
                + "明确没有过的 appid 会记进 hubcap-cache\\miss.txt，再点会先让你确认。"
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
        /// 只走免费源。取不到就往结果里写一句提示，绝不在后台偷偷动用 Hubcap 的额度。
        /// </summary>
        private void StartFetch()
        {
            string root;
            int appId;
            if (!TryReadSteamRoot(out root)) return;
            if (!TryReadAppId(out appId)) return;

            ResetFetchState(appId);
            _fetch.Enabled = false;
            _fetchHub.Enabled = false;

            string cacheDir = Path.Combine(_v.Settings.DataRoot ?? string.Empty, "lua-cache");
            var http = new SystemProxyHttp();
            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();

            Task.Run(delegate
            {
                LuaFetchResult fetched = LuaFetcher.Fetch(appId, cacheDir, http, string.Empty);

                // 顺手探一次 Hubcap（这个 status 接口不计额度），结果只用来提示，不影响免费源的结果。
                HubcapStatus status = null;
                string statusMessage = string.Empty;
                if (key.Length > 0)
                {
                    HubcapStatus probe;
                    if (HubcapSource.TryReadStatus(appId, key, http, out probe, out statusMessage)) status = probe;
                }

                int occurrences;
                string appInfoMessage;
                AppInfoPresence presence = AppInfoIndex.Probe(root, appId, out occurrences, out appInfoMessage);
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        OnFreeFetched(fetched, status, statusMessage, presence, occurrences, appInfoMessage, key.Length > 0);
                    });
                }
                catch (Exception)
                {
                    // 页面已释放时忽略回填。
                }
            });
        }

        /// <summary>
        /// Hubcap 取包：一次一个 appid，花 1 次额度。发请求前先免费问一次 status，源里没有就一分不花。
        /// </summary>
        private void StartHubcapFetch()
        {
            string root;
            int appId;
            if (!TryReadSteamRoot(out root)) return;
            if (!TryReadAppId(out appId)) return;

            string key = (_v.Settings.HubcapKey ?? string.Empty).Trim();
            if (key.Length == 0)
            {
                _result.ForeColor = Theme.Bad;
                _result.Text = "要用 Hubcap 得先填密钥：在下面那行填好再点「保存密钥」。只要 lua 的话点「拉取清单（免费）」就够。";
                return;
            }

            string hubCache = Path.Combine(_v.Settings.DataRoot ?? string.Empty, "hubcap-cache");
            if (HubcapSource.IsKnownMiss(hubCache, appId) && _hubArmedAppId != appId)
            {
                _hubArmedAppId = appId;
                _result.ForeColor = Theme.Undetermined;
                _result.Text = "上次查过：Hubcap 库里没有 " + appId.ToString(CultureInfo.InvariantCulture)
                               + "（记在 hubcap-cache\\miss.txt）。现在已经不会再自动占额度了；要强制重试就再点一次。";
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
                _result.Text = "免费源没取到：" + (fetched == null ? "没有结果" : fetched.Message);
                if (hasKey && (hubStatus == null || hubStatus.Available))
                {
                    _result.Text += "　→ 想试试 Hubcap 的话，点「Hubcap 取包」（花 1 次额度）。";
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
            _result.Text = "取到了（免费源）。" + script.Summary() + "　" + fetched.Describe();
            _info.Text = AppInfoLine(presence, occurrences, appInfoMessage)
                         + "\r\n只有 lua：Steam 会用库里记录的清单，版本可能不是最新的。"
                         + "\r\n" + hubLine;
        }

        /// <summary>把 status 探针的结果写成一句人话；没密钥/查不到时说明原因，不吓人。</summary>
        private static string HubcapLine(HubcapStatus status, string message, bool hasKey)
        {
            if (!hasKey) return "Hubcap：没填密钥，跳过（免费源不受影响）。";
            if (status == null) return "Hubcap 状态没查到：" + message;
            if (status.NotFound) return status.Describe() + "（取包按钮不会再花额度）。";
            return status.Describe() + "；要配套清单就点「Hubcap 取包」。";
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
