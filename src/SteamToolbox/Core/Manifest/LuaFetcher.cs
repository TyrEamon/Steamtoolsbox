using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.Win32;

namespace SteamToolbox.Core.Manifest
{
    /// <summary>
    /// 取文本的最小接缝。自检用假实现，真实运行用 <see cref="SystemProxyHttp"/>；
    /// 这样 CI（无网络）也能覆盖解析与决策逻辑。
    /// </summary>
    public interface ILuaHttp
    {
        bool TryGet(string url, out string body, out string message);

        /// <summary>带 Bearer 的取文本（hubcap 的额度接口要密钥）。</summary>
        bool TryGetWithBearer(string url, string bearer, out string body, out string message);

        /// <summary>
        /// 带 Cookie 的取文本。Cloudflare 的关口只认浏览器指纹，.NET 自己的 TLS/HTTP 栈会被
        /// 恒定拦成 403「Just a moment」，所以这条实现交给系统的 curl.exe 去取。
        /// </summary>
        bool TryGetWithCookie(string url, string cookie, out string body, out string message);
    }

    /// <summary>
    /// 走系统代理的 HTTP 取文本。干净机器上不假设有代理；代理开关与地址一律读
    /// HKCU\...\Internet Settings，不在代码里写任何本机端口。
    /// </summary>
    public sealed class SystemProxyHttp : ILuaHttp
    {
        private static bool _tlsReady;
        private readonly int _timeoutMs;

        public SystemProxyHttp() : this(15000)
        {
        }

        public SystemProxyHttp(int timeoutMs)
        {
            _timeoutMs = timeoutMs > 0 ? timeoutMs : 15000;
        }

        public bool TryGet(string url, out string body, out string message)
        {
            return TryGetCore(url, null, out body, out message);
        }

        public bool TryGetWithBearer(string url, string bearer, out string body, out string message)
        {
            return TryGetCore(url, bearer, out body, out message);
        }

        private bool TryGetCore(string url, string bearer, out string body, out string message)
        {
            body = string.Empty;
            message = string.Empty;
            try
            {
                EnsureTls();
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = _timeoutMs;
                request.ReadWriteTimeout = _timeoutMs;
                request.UserAgent = "SteamToolbox/1.0";
                request.Accept = "text/plain,*/*";
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.Proxy = ResolveProxy();
                if (!string.IsNullOrWhiteSpace(bearer))
                {
                    request.Headers["Authorization"] = "Bearer " + bearer.Trim();
                }

                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code != 200)
                    {
                        message = "HTTP " + code.ToString(CultureInfo.InvariantCulture);
                        return false;
                    }
                    using (var stream = response.GetResponseStream())
                    {
                        if (stream == null)
                        {
                            message = "响应没有内容";
                            return false;
                        }
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            body = reader.ReadToEnd();
                        }
                    }
                }
                return true;
            }
            catch (WebException ex)
            {
                var http = ex.Response as HttpWebResponse;
                message = http != null
                    ? "HTTP " + ((int)http.StatusCode).ToString(CultureInfo.InvariantCulture)
                    : "网络不可达（" + ex.Status.ToString() + "）";
                return false;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        private static void EnsureTls()
        {
            if (_tlsReady) return;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (Exception)
            {
                // 老系统没有 Tls12 枚举值时保持默认，不影响后续请求。
            }
            _tlsReady = true;
        }

        /// <summary>读当前用户的 IE/系统代理设置；没开代理就直连，返回 null 表示用系统默认。</summary>
        public static IWebProxy ResolveProxy()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
                {
                    if (key == null) return null;
                    object enabled = key.GetValue("ProxyEnable");
                    if (!(enabled is int) || (int)enabled == 0) return null;

                    string server = key.GetValue("ProxyServer") as string;
                    if (string.IsNullOrWhiteSpace(server)) return null;

                    var proxy = new WebProxy(server.Trim());
                    string bypass = key.GetValue("ProxyOverride") as string;
                    if (!string.IsNullOrWhiteSpace(bypass))
                    {
                        var list = new List<string>();
                        foreach (var part in bypass.Split(';'))
                        {
                            string p = part.Trim();
                            if (p.Length == 0) continue;
                            if (p == "<local>") continue;
                            list.Add(p);
                        }
                        if (list.Count > 0) proxy.BypassList = list.ToArray();
                    }
                    proxy.BypassProxyOnLocal = true;
                    return proxy;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool TryGetWithCookie(string url, string cookie, out string body, out string message)
        {
            return TryCurl(url, cookie, out body, out message);
        }

        /// <summary>curl.exe 的绝对路径；Win10 1803 之后系统自带，找不到返回 null。</summary>
        public static string FindCurl()
        {
            string sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
            if (File.Exists(sys)) return sys;
            string win = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "curl.exe");
            return File.Exists(win) ? win : null;
        }

        /// <summary>
        /// 借系统的 curl 取一次。Cloudflare 会把 .NET 自带的 TLS 指纹拦成 403，
        /// curl 走的是另一套握手，带同样的 UA/Cookie 就能过；所以这条路径单独走进程。
        /// </summary>
        private bool TryCurl(string url, string cookie, out string body, out string message)
        {
            body = string.Empty;
            message = string.Empty;
            string curl = FindCurl();
            if (curl == null)
            {
                message = "这台机器没有 curl.exe，取不了要过 Cloudflare 的源";
                return false;
            }

            string dir = Path.Combine(Path.GetTempPath(), "SteamToolbox-curl");
            string stem = Guid.NewGuid().ToString("N");
            string cfg = Path.Combine(dir, stem + ".cfg");
            string outFile = Path.Combine(dir, stem + ".out");
            try
            {
                Directory.CreateDirectory(dir);

                // Cookie 写进临时配置而不是命令行，免得口令出现在进程列表里。
                var cfgText = new StringBuilder();
                cfgText.AppendLine("silent");
                cfgText.AppendLine("show-error");
                string ua = string.IsNullOrWhiteSpace(LuaFetcher.TingyuUserAgent) ? "SteamToolbox/1.0" : LuaFetcher.TingyuUserAgent.Trim();
                cfgText.AppendLine("user-agent = \"" + ua.Replace("\"", string.Empty) + "\"");
                if (!string.IsNullOrWhiteSpace(cookie))
                {
                    cfgText.AppendLine("header = \"Cookie: " + cookie.Trim().Replace("\"", string.Empty) + "\"");
                }
                File.WriteAllText(cfg, cfgText.ToString(), new UTF8Encoding(false));

                var proxy = ResolveProxy() as WebProxy;
                var args = new StringBuilder();
                args.Append("--max-time ").Append((_timeoutMs / 1000).ToString(CultureInfo.InvariantCulture)).Append(' ');
                args.Append("--config \"").Append(cfg).Append("\" ");
                args.Append("-o \"").Append(outFile).Append("\" ");
                args.Append("-w \"%{http_code}\" ");
                if (proxy != null && proxy.Address != null)
                {
                    args.Append("-x \"").Append(proxy.Address.Authority).Append("\" ");
                }
                args.Append('"').Append(url).Append('"');

                var psi = new ProcessStartInfo(curl, args.ToString())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.ASCII
                };

                using (var proc = Process.Start(psi))
                {
                    string codeText = proc.StandardOutput.ReadToEnd().Trim();
                    string errText = proc.StandardError.ReadToEnd().Trim();
                    if (!proc.WaitForExit(_timeoutMs + 5000))
                    {
                        try { proc.Kill(); } catch (Exception) { }
                        message = "curl 超时";
                        return false;
                    }

                    int code;
                    if (!int.TryParse(codeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out code) || code == 0)
                    {
                        message = errText.Length > 0 ? "网络不可达（" + errText + "）" : "网络不可达";
                        return false;
                    }

                    if (code != 200)
                    {
                        message = "HTTP " + code.ToString(CultureInfo.InvariantCulture);
                        return false;
                    }

                    body = File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : string.Empty;
                    return true;
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(cfg)) File.Delete(cfg); } catch (Exception) { }
                try { if (File.Exists(outFile)) File.Delete(outFile); } catch (Exception) { }
            }
        }
    }

    public sealed class LuaFetchResult
    {
        public bool Ok;
        public int AppId;
        public string Source = string.Empty;
        public string Text = string.Empty;
        public string Message = string.Empty;
        public bool FromCache;
        public List<string> Tried = new List<string>();

        public string Describe()
        {
            if (!Ok) return Message;
            string head = "来源：" + Source + (FromCache ? "（缓存）" : string.Empty);
            return head;
        }
    }

    /// <summary>一个源对一个 appid 的结论。</summary>
    public enum SourceState
    {
        Found,
        Placeholder,
        Missing,
        Failed
    }

    /// <summary>
    /// 单源探测结果。查的时候就把正文一起取回来了，用户在列表里换源不用再发一次请求。
    /// </summary>
    public sealed class SourceProbe
    {
        public string Name = string.Empty;
        public string Host = string.Empty;
        public string Url = string.Empty;
        public SourceState State;
        public string Message = string.Empty;
        public string Text = string.Empty;

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case SourceState.Found:
                        return "有";
                    case SourceState.Placeholder:
                        return "空壳";
                    case SourceState.Missing:
                        return "没有";
                    default:
                        return "失败";
                }
            }
        }
    }

    /// <summary>
    /// 多源取 lua。顺序是：本地缓存（仅在全部在线源失败时才用）→ 明路源 → 备用镜像 → 自定义模板。
    /// 空壳（没有 setManifestid）不当作成功，继续试下一个源。
    /// </summary>
    public static class LuaFetcher
    {
        /// <summary>自定义源的 URL 模板，{appid} 会被替换。给自建镜像/内网源留的口子。</summary>
        public const string AppIdToken = "{appid}";

        /// <summary>听雨的蛙云清单：站上那份 lua 要 Steam 登录（Cookie），匿名只给 401。</summary>
        public const string TingyuHost = "yun.liushuile.dpdns.org";

        /// <summary>列表里那一行的名字，UI 和查询两边都用它对齐。</summary>
        public const string TingyuName = "听雨（蛙云）";

        /// <summary>
        /// 取听雨时用的 UA。Cloudflare 的凭证和浏览器的 UA 绑在一起，
        /// 所以登录窗口拿到什么 UA 就存什么，curl 照着发。
        /// </summary>
        public static string TingyuUserAgent = string.Empty;

        public static string TingyuUrl(int appId)
        {
            return "https://" + TingyuHost + "/api/lua/" + appId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>只有听雨的地址才带 Cookie，避免把登录态漏给别的源。</summary>
        public static bool CarriesCookie(string url, string cookie)
        {
            if (string.IsNullOrWhiteSpace(cookie)) return false;
            return HostOf(url).IndexOf("liushuile", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string[] DefaultUrls(int appId)
        {
            string id = appId.ToString(CultureInfo.InvariantCulture);
            return new[]
            {
                "https://maniluahub.com/api/files/" + id + "/lua",
                "https://cf-manifest-hub.pages.dev/api/lua/" + id
            };
        }

        public static LuaFetchResult Fetch(int appId, string cacheDirectory, ILuaHttp http, string extraTemplate)
        {
            var result = new LuaFetchResult { AppId = appId };

            if (appId <= 0)
            {
                result.Message = "appid 必须是大号的正整数";
                return result;
            }

            var urls = new List<string>(DefaultUrls(appId));
            if (!string.IsNullOrWhiteSpace(extraTemplate) &&
                extraTemplate.IndexOf(AppIdToken, StringComparison.Ordinal) >= 0)
            {
                urls.Insert(0, extraTemplate.Replace(AppIdToken, appId.ToString(CultureInfo.InvariantCulture)));
            }

            var failures = new List<string>();
            for (int i = 0; i < urls.Count; i++)
            {
                string url = urls[i];
                string body;
                string message;
                bool ok = http.TryGet(url, out body, out message);
                result.Tried.Add(HostOf(url) + (ok ? "：已取到" : "：" + message));
                if (!ok)
                {
                    failures.Add(HostOf(url) + " " + message);
                    continue;
                }

                if (!IsUsable(body, appId, out message))
                {
                    failures.Add(HostOf(url) + " " + message);
                    continue;
                }

                result.Ok = true;
                result.Text = body;
                result.Source = HostOf(url);
                SaveCache(cacheDirectory, appId, body);
                return result;
            }

            string cached;
            if (TryLoadCache(cacheDirectory, appId, out cached) && IsUsable(cached, appId, out _))
            {
                result.Ok = true;
                result.Text = cached;
                result.Source = "本地缓存";
                result.FromCache = true;
                result.Message = "在线源都失败，用了上次成功下载的副本";
                return result;
            }

            result.Message = failures.Count == 0
                ? "没有可用的源"
                : "所有源都没拿到可用脚本：" + string.Join("；", failures.ToArray());
            return result;
        }

        /// <summary>逐个源探一遍，给“查各源 → 选源取”用。只发查询请求，不改任何本地文件。</summary>
        public static List<SourceProbe> ProbeAll(int appId, ILuaHttp http, string extraTemplate)
        {
            return ProbeAll(appId, http, extraTemplate, null);
        }

        /// <summary>同上，外加听雨（贴了 Cookie 才真去取，没有就明确标“要登录”）。</summary>
        public static List<SourceProbe> ProbeAll(int appId, ILuaHttp http, string extraTemplate, string tingyuCookie)
        {
            var probes = new List<SourceProbe>();
            if (appId <= 0) return probes;

            var urls = new List<string>();
            if (!string.IsNullOrWhiteSpace(extraTemplate) &&
                extraTemplate.IndexOf(AppIdToken, StringComparison.Ordinal) >= 0)
            {
                urls.Add(extraTemplate.Replace(AppIdToken, appId.ToString(CultureInfo.InvariantCulture)));
            }
            foreach (string url in DefaultUrls(appId))
            {
                if (!urls.Contains(url)) urls.Add(url);
            }
            string tingyu = TingyuUrl(appId);
            if (!urls.Contains(tingyu)) urls.Add(tingyu);

            for (int i = 0; i < urls.Count; i++) probes.Add(Probe(appId, urls[i], http, tingyuCookie));
            return probes;
        }

        /// <summary>
        /// 听雨挡在 Cloudflare 后面，.NET 和 curl 都借不到浏览器的握手凭证，
        /// 所以最后一步是让本机浏览器自己去把这个 appid 的 lua 下回来。
        /// </summary>
        /// <summary>取正文的那一步（默认真开本机浏览器）；自检里换成桩，免得测试依赖本机环境。</summary>
        internal static Func<string, int, string, BrowserBody> BrowserFetch = DefaultBrowserFetch;

        private static BrowserBody DefaultBrowserFetch(string path, int waitMs, string cookie)
        {
            if (string.IsNullOrEmpty(BrowserSession.FindBrowser()))
            {
                return new BrowserBody { Message = "本机没装 Edge / Chrome，没法自动过验证" };
            }

            // 用真浏览器过 Cloudflare（headless 基本被挡），窗口一起来就藏掉，用户看不见。
            return BrowserSession.FetchDirect(path, waitMs, cookie, true)
                   ?? new BrowserBody { Message = "浏览器那一步没给出结果" };
        }

        public static bool TryTingyuBrowser(int appId, string cookie, out string body, out bool missing, out string message)
        {
            body = string.Empty;
            missing = false;
            message = string.Empty;

            string path = "/api/lua/" + appId.ToString(CultureInfo.InvariantCulture);
            // 先空手进：内置 profile 里那份登录态通常比用户手贴的更新，也不至于把它覆盖坏。
            // 过不去再拿手贴的这份去换一次。
            BrowserBody got = BrowserFetch(path, 12000, string.Empty);
            if ((!got.Ok || IsLoginWall(got.Body)) && !string.IsNullOrWhiteSpace(cookie))
            {
                got = BrowserFetch(path, 12000, cookie);
            }

            if (got == null)
            {
                message = "浏览器那一步没给出结果";
                return false;
            }

            if (!got.Ok)
            {
                message = got.Message;
                return false;
            }

            body = got.Body;            string trimmed = body.TrimStart();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                if (IsLoginWall(body))
                {
                    body = string.Empty;
                    message = string.IsNullOrWhiteSpace(cookie)
                        ? "要登录：点「登录」那个按钮，登一次就行"
                        : "登录态过期了：点「登录」那个按钮再开一次就行";
                    return false;
                }

                if (body.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase) >= 0
                    && body.IndexOf("appid", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    missing = true;
                    return true;
                }

                message = "听雨那边回了：" + body.Trim();
                body = string.Empty;
                return false;
            }

            return true;
        }

        private static bool IsLoginWall(string body)
        {
            return BrowserSession.IsLoginWall(body);
        }

        /// <summary>探一个源：404 记“没有”，能取到但没清单号记“空壳”，其余失败记“失败”。</summary>
        public static SourceProbe Probe(int appId, string url, ILuaHttp http)
        {
            return Probe(appId, url, http, null);
        }

        public static SourceProbe Probe(int appId, string url, ILuaHttp http, string cookie)
        {
            var probe = new SourceProbe
            {
                Url = url,
                Host = HostOf(url),
                Name = NameOf(url)
            };

            if (appId <= 0)
            {
                probe.State = SourceState.Failed;
                probe.Message = "appid 要填正整数";
                return probe;
            }

            bool isTingyu = NameOf(url).StartsWith("听雨", StringComparison.Ordinal);
            bool withCookie = CarriesCookie(url, cookie);
            if (isTingyu && !withCookie)
            {
                // 手上没 Cookie 也别急着报“要登录”：内置浏览器 profile 里可能还留着登录态。
                string browserBody;
                bool missing;
                string browserMessage;
                if (TryTingyuBrowser(appId, cookie, out browserBody, out missing, out browserMessage))
                {
                    return FromBody(probe, appId, browserBody, missing);
                }

                probe.State = SourceState.Failed;
                probe.Message = Cloudflare(browserMessage)
                    ? browserMessage
                    : "要登录：点「登录」那个按钮，登一次就行";
                return probe;
            }

            string body;
            string message;
            bool ok = withCookie
                ? http.TryGetWithCookie(url, cookie, out body, out message)
                : http.TryGet(url, out body, out message);
            if (!ok)
            {
                string browserMessage = null;
                if (isTingyu && (message == "HTTP 401" || message == "HTTP 403"))
                {
                    string browserBody;
                    bool missing;
                    if (TryTingyuBrowser(appId, cookie, out browserBody, out missing, out browserMessage))
                    {
                        return FromBody(probe, appId, browserBody, missing);
                    }
                }

                probe.State = message == "HTTP 404" ? SourceState.Missing : SourceState.Failed;
                if (Cloudflare(browserMessage)) probe.Message = browserMessage;
                else if (message == "HTTP 404") probe.Message = "源上没有这个游戏";
                else if (message == "HTTP 401") probe.Message = "登录态过期了：点「登录」按钮再开一次就行";
                else if (message == "HTTP 403") probe.Message = "被 Cloudflare 挡了，稍后再试";
                else probe.Message = message;
                return probe;
            }

            return FromBody(probe, appId, body, false);
        }

        /// <summary>浏览器那边回的是“过验证”而不是“没登录”时，按它的说法回。</summary>
        private static bool Cloudflare(string message)
        {
            return !string.IsNullOrEmpty(message)
                   && message.IndexOf("Cloudflare", StringComparison.Ordinal) >= 0;
        }

        /// <summary>拿到的正文统一在这里定性：没有 / 空壳 / 有清单。</summary>
        private static SourceProbe FromBody(SourceProbe probe, int appId, string body, bool missing)
        {
            if (missing)
            {
                probe.State = SourceState.Missing;
                probe.Message = "源上没有这个游戏";
                return probe;
            }

            string message;
            if (!IsUsable(body, appId, out message))
            {
                probe.State = SourceState.Placeholder;
                probe.Message = message;
                return probe;
            }

            probe.State = SourceState.Found;
            probe.Text = body;

            LuaScript script;
            string parseMessage;
            probe.Message = LuaScript.TryParse(body, out script, out parseMessage) ? script.Summary() : "能取到";
            return probe;
        }

        /// <summary>从指定源取（不自动换源）。用户选了哪个就只用哪个，失败就报失败。</summary>
        public static LuaFetchResult FetchFrom(int appId, string url, string cacheDirectory, ILuaHttp http)
        {
            return FetchFrom(appId, url, cacheDirectory, http, null);
        }

        public static LuaFetchResult FetchFrom(int appId, string url, string cacheDirectory, ILuaHttp http, string cookie)
        {
            var result = new LuaFetchResult { AppId = appId };
            if (appId <= 0)
            {
                result.Message = "appid 必须是大号的正整数";
                return result;
            }

            string body;
            string message;
            bool withCookie = CarriesCookie(url, cookie);
            bool ok = withCookie
                ? http.TryGetWithCookie(url, cookie, out body, out message)
                : http.TryGet(url, out body, out message);
            if (!ok && NameOf(url).StartsWith("听雨", StringComparison.Ordinal))
            {
                string browserBody;
                bool missing;
                string browserMessage;
                if (TryTingyuBrowser(appId, cookie, out browserBody, out missing, out browserMessage))
                {
                    if (missing)
                    {
                        result.Message = NameOf(url) + "：源上没有这个游戏";
                        result.Tried.Add(HostOf(url) + "：源上没有这个游戏");
                        return result;
                    }

                    body = browserBody;
                    ok = true;
                }
            }

            if (!ok)
            {
                result.Message = NameOf(url) + "：" + message;
                result.Tried.Add(HostOf(url) + "：" + message);
                return result;
            }

            if (!IsUsable(body, appId, out message))
            {
                result.Message = NameOf(url) + "：" + message;
                result.Tried.Add(HostOf(url) + "：" + message);
                return result;
            }

            result.Ok = true;
            result.Text = body;
            result.Source = NameOf(url);
            result.Tried.Add(HostOf(url) + "：已取到");
            SaveCache(cacheDirectory, appId, body);
            return result;
        }

        /// <summary>源的中文/短名，界面和日志里用它，不写整条 URL。</summary>
        public static string NameOf(string url)
        {
            string host = HostOf(url).ToLowerInvariant();
            if (host.IndexOf("maniluahub", StringComparison.Ordinal) >= 0) return "maniLuahub";
            if (host.IndexOf("cf-manifest-hub", StringComparison.Ordinal) >= 0) return "cf-manifest-hub";
            if (host.IndexOf("liushuile", StringComparison.Ordinal) >= 0) return "听雨（蛙云）";
            if (host.IndexOf("hubcapmanifest", StringComparison.Ordinal) >= 0) return "Hubcap（含清单）";
            return host;
        }

        /// <summary>可用 = 能解析 + 有清单号 + appid 对得上（源会把 appid 当路径，仍校验一次防串号）。</summary>
        public static bool IsUsable(string text, int appId, out string message)
        {
            message = string.Empty;
            LuaScript script;
            if (!LuaScript.TryParse(text, out script, out message)) return false;
            if (script.IsPlaceholder)
            {
                message = "空壳（没有清单号），源上没有这个游戏";
                return false;
            }
            if (script.DeclaredAppId > 0 && script.DeclaredAppId != appId)
            {
                message = "取回的脚本属于 " + script.DeclaredAppId.ToString(CultureInfo.InvariantCulture) + "，不是 " +
                          appId.ToString(CultureInfo.InvariantCulture);
                return false;
            }
            return true;
        }

        public static string CachePath(string cacheDirectory, int appId)
        {
            return Path.Combine(cacheDirectory, appId.ToString(CultureInfo.InvariantCulture) + ".lua");
        }

        private static void SaveCache(string cacheDirectory, int appId, string text)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory)) return;
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                File.WriteAllText(CachePath(cacheDirectory, appId), text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 缓存失败不影响本次结果。
            }
        }

        private static bool TryLoadCache(string cacheDirectory, int appId, out string text)
        {
            text = string.Empty;
            if (string.IsNullOrWhiteSpace(cacheDirectory)) return false;
            try
            {
                string path = CachePath(cacheDirectory, appId);
                if (!File.Exists(path)) return false;
                text = File.ReadAllText(path, Encoding.UTF8);
                return text.Trim().Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string HostOf(string url)
        {
            try
            {
                var uri = new Uri(url);
                return uri.Host;
            }
            catch (Exception)
            {
                return url;
            }
        }
    }
}
