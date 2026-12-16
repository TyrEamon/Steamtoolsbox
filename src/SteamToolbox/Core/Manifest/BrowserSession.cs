using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Manifest
{
    /// <summary>开了真浏览器之后拿到的东西：Cookie 串、浏览器自己的 UA、以及一句人话的结果。</summary>
    public sealed class BrowserHarvest
    {
        public bool Ok;
        public string Cookie = string.Empty;
        public string UserAgent = string.Empty;
        public string PageTitle = string.Empty;
        public string Message = string.Empty;

        public string Describe()
        {
            if (!Ok) return Message;
            return "拿到登录态（" + Cookie.Length.ToString(CultureInfo.InvariantCulture) + " 字符）";
        }
    }

    /// <summary>浏览器替我们发一次请求拿到的正文。</summary>
    public sealed class BrowserBody
    {
        public bool Ok;
        public int Status;
        public string Body = string.Empty;
        public string Message = string.Empty;
    }

    /// <summary>
    /// 听雨要 Steam 登录，还挡在 Cloudflare 后面，.NET 的 HTTP 栈过不去，curl 能过但拿不到新凭证。
    /// 这里借本机装好的 Edge（或 Chrome）开一个独立 profile 的窗口，让它自己过验证、自己续期，
    /// 再通过 DevTools 协议把 Cookie 与 UA 读出来。不加任何运行时 DLL，还是单 exe。
    /// </summary>
    public static class BrowserSession
    {
        private const string SiteUrl = "https://yun.liushuile.dpdns.org/";

        private static readonly string[] WantCookies = { "sst_sess", "cf_clearance", "__cf_bm" };

        /// <summary>Cloudflare 的凭证和 UA 绑着，取 Cookie 和发请求都得用同一串。</summary>
        public const string DesktopUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
            + "Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";

        public static string ProfileDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamToolbox",
                    "browser");
            }
        }

        /// <summary>本机的 Edge / Chrome。Win10/11 上 Edge 一定有。</summary>
        public static string FindBrowser()
        {
            var roots = new List<string>();
            string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string x64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (x86.Length > 0) roots.Add(Path.Combine(x86, "Microsoft", "Edge", "Application", "msedge.exe"));
            if (x64.Length > 0) roots.Add(Path.Combine(x64, "Microsoft", "Edge", "Application", "msedge.exe"));
            if (x86.Length > 0) roots.Add(Path.Combine(x86, "Google", "Chrome", "Application", "chrome.exe"));
            if (x64.Length > 0) roots.Add(Path.Combine(x64, "Google", "Chrome", "Application", "chrome.exe"));
            if (local.Length > 0) roots.Add(Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"));
            foreach (string p in roots)
            {
                if (File.Exists(p)) return p;
            }

            return null;
        }

        /// <summary>
        /// 开浏览器把登录态取回来。visible=true 时给用户一个窗口自己登；
        /// seedCookie 不为空时先把这串塞进 profile（用户手贴的那份就能一直续下去）。
        /// </summary>
        public static BrowserHarvest Harvest(bool visible, int waitMs, string seedCookie)
        {
            var result = new BrowserHarvest();
            string exe = FindBrowser();
            if (exe == null)
            {
                result.Message = "没找到本机的 Edge / Chrome，只能手贴 Cookie";
                return result;
            }

            string dir = ProfileDirectory;
            Directory.CreateDirectory(dir);
            string portFile = Path.Combine(dir, "DevToolsActivePort");
            try { File.Delete(portFile); }
            catch (Exception) { }

            var args = new StringBuilder();
            args.Append(visible ? string.Empty : "--headless=new ");
            args.Append("--remote-debugging-port=0 ");
            args.Append("--user-data-dir=\"").Append(dir).Append("\" ");
            args.Append("--no-first-run --no-default-browser-check --disable-popup-blocking ");
            args.Append("--window-size=1120,820 ");
            args.Append(visible ? SiteUrl : "about:blank");

            Process proc = null;
            try
            {
                var psi = new ProcessStartInfo(exe, args.ToString())
                {
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                proc = Process.Start(psi);
                if (proc == null)
                {
                    result.Message = "浏览器没起来";
                    return result;
                }

                int port = WaitPort(portFile, visible ? 25000 : 20000);
                if (port <= 0)
                {
                    result.Message = "浏览器没开出调试口（可能 profile 被占用）";
                    return result;
                }

                string wsUrl = FindPageTarget(port);
                if (wsUrl == null)
                {
                    result.Message = "找不到可用的页面";
                    return result;
                }

                using (var cdp = new CdpClient(wsUrl))
                {
                    cdp.Call("Network.enable", null, 8000);
                    if (!visible)
                    {
                        // headless 的 UA 里带 HeadlessChrome，Cloudflare 一眼就挡；换成正常桌面 UA 再走。
                        cdp.Call("Network.setUserAgentOverride",
                            "{\"userAgent\":\"" + Escape(DesktopUserAgent) + "\"}", 8000);
                    }

                    if (!string.IsNullOrWhiteSpace(seedCookie))
                    {
                        SeedCookies(cdp, seedCookie);
                    }

                    if (visible)
                    {
                        // 用户自己登：每两秒看一次，登上了就收工。
                        int rounds = Math.Max(1, waitMs / 2000);
                        for (int i = 0; i < rounds; i++)
                        {
                            Thread.Sleep(2000);
                            if (ReadInto(cdp, result)) break;
                        }
                    }
                    else
                    {
                        cdp.Call("Page.navigate", "{\"url\":\"" + SiteUrl + "\"}", 15000);
                        Thread.Sleep(Math.Max(1200, waitMs));
                        ReadInto(cdp, result);
                    }

                    // 让它自己关，Cookie 才会写回 profile（下次就不用再登一次）。
                    Shutdown(cdp, proc);
                }

                if (!result.Ok)
                {
                    result.Message = Friendly(result.PageTitle);
                }

                return result;
            }
            catch (Exception ex)
            {
                result.Message = "开浏览器时出错：" + ex.Message;
                return result;
            }
            finally
            {
                Kill(proc);
                try { File.Delete(portFile); }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// 让浏览器自己发这个请求：Cloudflare 的凭证和 TLS 指纹都在它身上，不用把 Cookie 搬给 curl。
        /// path 形如 "/api/lua/646570"；visible=true 用真窗口（摆在屏幕外），托管验证只认真浏览器。
        /// </summary>
        public static BrowserBody FetchDirect(string path, int waitMs, string seedCookie, bool visible)
        {
            var result = new BrowserBody();
            string exe = FindBrowser();
            if (exe == null)
            {
                result.Message = "没找到本机的 Edge / Chrome";
                return result;
            }

            string dir = ProfileDirectory;
            string portFile = Path.Combine(dir, "DevToolsActivePort");
            Process proc = null;
            try
            {
                Directory.CreateDirectory(dir);
                try { File.Delete(portFile); }
                catch (Exception) { }

                proc = Process.Start(new ProcessStartInfo(exe,
                    (visible ? string.Empty : "--headless=new ") + "--remote-debugging-port=0 --user-data-dir=\"" + dir
                    + "\" --no-first-run --no-default-browser-check --disable-popup-blocking"
                    // 窗口挪到屏幕外会被当成被遮挡，Chromium 就把定时器降频，CF 的验证脚本跑不完。
                    + " --disable-background-timer-throttling --disable-renderer-backgrounding"
                    + " --disable-backgrounding-occluded-windows"
                    + (visible ? " --window-position=0,0" : string.Empty)
                    + " --window-size=900,700 about:blank")
                {
                    UseShellExecute = false,
                    CreateNoWindow = false
                });
                if (proc == null)
                {
                    result.Message = "浏览器没起来";
                    return result;
                }

                // 真窗口（不是 headless）过验证最稳，但不该让用户看见：起来就把窗口藏了。
                if (visible) HideWindow(proc);

                int port = WaitPort(portFile, 40000);
                if (port <= 0)
                {
                    result.Message = "浏览器没开出调试口（可能 profile 被占用）";
                    return result;
                }

                string wsUrl = FindPageTarget(port);
                if (wsUrl == null)
                {
                    result.Message = "找不到可用的页面";
                    return result;
                }

                using (var cdp = new CdpClient(wsUrl))
                {
                    cdp.Call("Network.enable", null, 8000);
                    if (!visible)
                    {
                        cdp.Call("Network.setUserAgentOverride",
                            "{\"userAgent\":\"" + Escape(DesktopUserAgent) + "\"}", 8000);
                    }

                    // 塞 Cookie 之前先记下 profile 里原来那份 sst_sess：万一塞进去的这份已经过期，
                    // 请求会被判成没登录，这时把旧的还回去，别把本来能用的登录态顶掉。
                    string before = CookieValue(
                        cdp.Call("Network.getCookies", "{\"urls\":[\"" + SiteUrl + "\"]}", 8000), "sst_sess");
                    if (!string.IsNullOrWhiteSpace(seedCookie)) SeedCookies(cdp, seedCookie);
                    CookieNote = Names(cdp.Call("Network.getCookies", "{\"urls\":[\"" + SiteUrl + "\"]}", 8000));
                    string url = SiteUrl.TrimEnd('/') + path;
                    // 接口回的是附件（Content-Disposition: attachment），顶层导航会被浏览器当成下载，
                    // 所以直接把下载目录指到我们自己的临时文件夹，下完再读文件。
                    string dl = Path.Combine(dir, "dl");
                    try { Directory.CreateDirectory(dl); } catch (Exception) { }
                    foreach (string old in SafeFiles(dl)) { try { File.Delete(old); } catch (Exception) { } }

                    cdp.Call("Page.setDownloadBehavior",
                        "{\"behavior\":\"allow\",\"downloadPath\":\"" + Escape(dl) + "\"}", 8000);
                    string nav = cdp.Call("Page.navigate", "{\"url\":" + Quote(url) + "}", 20000);

                    int budget = Math.Max(3000, waitMs);
                    string file = null;
                    string body = string.Empty;
                    string lastPage = string.Empty;
                    long lastSize = -1;
                    for (int spent = 0; spent < budget; spent += 500)
                    {
                        Thread.Sleep(500);

                        // lua 是附件，会落到下载目录；错误回应的 JSON，直接渲染在页面里。
                        string[] files = SafeFiles(dl);
                        if (files.Length > 0)
                        {
                            long size = 0;
                            try { size = new FileInfo(files[0]).Length; }
                            catch (Exception) { }
                            if (size > 0 && size == lastSize)
                            {
                                file = files[0];
                                break;
                            }

                            lastSize = size;
                        }

                        string page = JsonValue(cdp.Call("Runtime.evaluate",
                            "{\"expression\":\"document.body ? document.body.innerText.slice(0, 600) : ''\",\"returnByValue\":true}",
                            8000), "value");
                        if (!string.IsNullOrEmpty(page))
                        {
                            lastPage = page;
                            // Cloudflare 的“正在验证”过渡页会自己过关再跳回来，不能当正文收下。
                            if (!IsChallenge(page))
                            {
                                body = page;
                                break;
                            }
                        }
                    }

                    if (file != null)
                    {
                        try { body = File.ReadAllText(file); }
                        catch (Exception ex) { result.Message = "读到文件但打不开：" + ex.Message; }
                    }

                    result.Body = body ?? string.Empty;
                    result.Ok = result.Body.Length > 0;

                    // 塞进去的 Cookie 没用上（还是被判成没登录）就把 profile 里原来那份还回去。
                    if (result.Ok && !string.IsNullOrEmpty(before) && IsLoginWall(result.Body))
                    {
                        SeedCookie(cdp, "sst_sess", before);
                    }

                    result.Status = result.Ok ? 200 : 0;
                    result.Message = result.Ok
                        ? (result.Body.TrimStart().StartsWith("{", StringComparison.Ordinal) ? "服务端说没有这个 appid" : "ok")
                        : (IsChallenge(lastPage)
                            ? "Cloudflare 验证没过：先点一次「登录」，让它过掉再查"
                            : "没拿到正文：" + Clip(result.Body) + " nav=" + Clip(nav));

                    // 必须让它自己关：直接 Kill 掉，Cookie 还没落盘，下次开又是一张白纸。
                    Shutdown(cdp, proc);
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Message = "开浏览器时出错：" + ex.Message;
                return result;
            }
            finally
            {
                Kill(proc);
                try { File.Delete(portFile); }
                catch (Exception) { }
            }
        }

        /// <summary>浏览器一起来就藏窗口：查清单是后台动作，不该冒出个 Edge 窗口。</summary>
        private static void HideWindow(Process proc)
        {
            try
            {
                for (int i = 0; i < 50; i++)
                {
                    proc.Refresh();
                    if (proc.MainWindowHandle != IntPtr.Zero)
                    {
                        ShowWindow(proc.MainWindowHandle, 0);
                        return;
                    }

                    Thread.Sleep(100);
                }
            }
            catch (Exception)
            {
                // 藏不住就算了，不能因为窗口的事把取正文弄失败。
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private static string Quote(string text)
        {
            return "\"" + Escape(text) + "\"";
        }

        private static string[] SafeFiles(string dir)
        {
            try { return Directory.GetFiles(dir); }
            catch (Exception) { return new string[0]; }
        }

        private static string Clip(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(空)";
            return text.Length <= 300 ? text : text.Substring(0, 300);
        }

        private static string Friendly(string title)
        {
            if (string.IsNullOrEmpty(title)) return "没读到登录态：可能没登录，或 Cloudflare 还没过";
            if (title.IndexOf("Just a moment", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Cloudflare 验证还没过：窗口里等它转完再点一次";
            return "还没登录上（当前页面：" + title + "）";
        }

        private static bool ReadInto(CdpClient cdp, BrowserHarvest result)
        {
            string title = JsonValue(cdp.Call("Runtime.evaluate",
                "{\"expression\":\"document.title\",\"returnByValue\":true}", 8000), "value");
            string ua = JsonValue(cdp.Call("Runtime.evaluate",
                "{\"expression\":\"navigator.userAgent\",\"returnByValue\":true}", 8000), "value");
            string json = cdp.Call("Network.getCookies", "{\"urls\":[\"" + SiteUrl + "\"]}", 8000);
            result.PageTitle = title;

            // 同一个 Cookie 可能在不同路径/域下并存（老的 cf_clearance 和我们新领的），
            // 拼成 "a=1; a=2" 会被 Cloudflare 判废，所以按名字只留最后一条。
            var picked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> c in ListOf(json, "cookies"))
            {
                string name = Str(c, "name");
                if (Array.IndexOf(WantCookies, name) < 0) continue;
                picked[name] = Str(c, "value");
            }

            var sb = new StringBuilder();
            foreach (string name in WantCookies)
            {
                string value;
                if (!picked.TryGetValue(name, out value) || string.IsNullOrEmpty(value)) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(name).Append('=').Append(value);
            }

            if (!picked.ContainsKey("sst_sess") || sb.Length == 0) return false;
            result.Cookie = sb.ToString();
            result.UserAgent = ua ?? string.Empty;
            result.Ok = true;
            result.Message = result.Describe();
            return true;
        }

        /// <summary>最近一次进站时浏览器里有哪些 Cookie（名字@域），排障用。</summary>
        public static string CookieNote = string.Empty;

        /// <summary>温柔地关浏览器：走它自己的关闭流程，Cookie 才会写回 profile。</summary>
        private static void Shutdown(CdpClient cdp, Process proc)
        {
            try { cdp.Call("Browser.close", null, 4000); }
            catch (Exception) { }

            try
            {
                if (proc != null && !proc.HasExited && !proc.WaitForExit(5000)) proc.Kill();
            }
            catch (Exception) { }
        }

        private static string Names(string json)
        {
            var sb = new StringBuilder();
            foreach (Dictionary<string, object> c in ListOf(json, "cookies"))
            {
                sb.Append(Str(c, "name")).Append('@').Append(Str(c, "domain")).Append(' ');
            }

            return sb.Length == 0 ? "(空)" : sb.ToString();
        }

        private static void SeedCookies(CdpClient cdp, string cookie)
        {
            foreach (string part in cookie.Split(';'))
            {
                string p = part.Trim();
                int eq = p.IndexOf('=');
                if (eq <= 0) continue;
                SeedCookie(cdp, p.Substring(0, eq).Trim(), p.Substring(eq + 1).Trim());
            }
        }

        private static void SeedCookie(CdpClient cdp, string name, string value)
        {
            if (name.Length == 0) return;
            // Cloudflare 的凭证由浏览器自己过验证时签发，塞旧的进去只会和新的撞名判废。
            if (name.Equals("cf_clearance", StringComparison.OrdinalIgnoreCase)) return;
            // 必须带 expires：不带就是会话 Cookie，浏览器一关就没了，下次还得重新贴。
            long expires = (long)(DateTime.UtcNow.AddDays(180) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            string json = "{\"name\":\"" + Escape(name) + "\",\"value\":\"" + Escape(value)
                          + "\",\"domain\":\"" + Escape(SiteUrl.Replace("https://", string.Empty).TrimEnd('/')) + "\",\"path\":\"/\",\"secure\":true"
                          + ",\"expires\":" + expires.ToString(CultureInfo.InvariantCulture) + "}";
            cdp.Call("Network.setCookie", json, 6000);
        }

        /// <summary>从 Network.getCookies 的回复里取某个名字的 Cookie 值（最新的那份）。</summary>
        private static string CookieValue(string json, string name)
        {
            string found = string.Empty;
            foreach (Dictionary<string, object> c in ListOf(json, "cookies"))
            {
                if (!string.Equals(Str(c, "name"), name, StringComparison.OrdinalIgnoreCase)) continue;
                found = Str(c, "value");
            }

            return found;
        }

        /// <summary>接口的“没登录”回应：{"ok":false,"error":"…","login":true}。</summary>
        public static bool IsLoginWall(string body)
        {
            return !string.IsNullOrEmpty(body)
                   && body.IndexOf("\"login\":true", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Cloudflare 的“正在验证”过渡页：会自己过关再跳回来，不能当正文收下。</summary>
        public static bool IsChallenge(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            return body.IndexOf("Just a moment", StringComparison.OrdinalIgnoreCase) >= 0
                   || body.IndexOf("正在进行安全验证", StringComparison.Ordinal) >= 0
                   || body.IndexOf("正在验证您是否是真人", StringComparison.Ordinal) >= 0
                   || body.IndexOf("确认您是真人", StringComparison.Ordinal) >= 0
                   || body.IndexOf("Checking your browser", StringComparison.OrdinalIgnoreCase) >= 0
                   || body.IndexOf("Verify you are human", StringComparison.OrdinalIgnoreCase) >= 0
                   || body.IndexOf("cf-browser-verification", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int WaitPort(string portFile, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                if (File.Exists(portFile))
                {
                    try
                    {
                        string[] lines = File.ReadAllLines(portFile);
                        if (lines.Length > 0)
                        {
                            int port;
                            if (int.TryParse(lines[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
                                && port > 0)
                            {
                                return port;
                            }
                        }
                    }
                    catch (IOException)
                    {
                        // 还在写，下一拍再读。
                    }
                }

                Thread.Sleep(250);
                waited += 250;
            }

            return 0;
        }

        private static string FindPageTarget(int port)
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    string json = HttpGet("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/json/list");
                    foreach (Dictionary<string, object> t in ListOf(json, null))
                    {
                        if (Str(t, "type") != "page") continue;
                        string ws = Str(t, "webSocketDebuggerUrl");
                        if (!string.IsNullOrEmpty(ws)) return ws;
                    }
                }
                catch (Exception)
                {
                    // 端口刚开，下一拍再试。
                }

                Thread.Sleep(300);
            }

            return null;
        }

        private static string HttpGet(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = 5000;
            req.ReadWriteTimeout = 5000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static void Kill(Process proc)
        {
            if (proc == null) return;
            try
            {
                if (!proc.HasExited) proc.Kill();
            }
            catch (Exception)
            {
            }

            try { proc.Dispose(); }
            catch (Exception) { }
        }

        private static string Escape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static IEnumerable<Dictionary<string, object>> ListOf(string json, string key)
        {
            object node = new JavaScriptSerializer().DeserializeObject(json);
            if (key != null)
            {
                // CDP 的回复包在 result 里，往下钻几层找到那个数组。
                for (int depth = 0; depth < 5; depth++)
                {
                    var map = node as Dictionary<string, object>;
                    if (map == null) break;
                    if (map.ContainsKey(key))
                    {
                        node = map[key];
                        break;
                    }

                    if (!map.ContainsKey("result")) break;
                    node = map["result"];
                }
            }

            var list = node as object[];
            if (list == null) yield break;
            foreach (object item in list)
            {
                var d = item as Dictionary<string, object>;
                if (d != null) yield return d;
            }
        }

        /// <summary>从 {"result":{"result":{"value":"…"}}} 这种结构里取一个标量。</summary>
        private static string JsonValue(string json, string leaf)
        {
            object node = new JavaScriptSerializer().DeserializeObject(json);
            for (int depth = 0; depth < 6 && node is Dictionary<string, object>; depth++)
            {
                var map = (Dictionary<string, object>)node;
                if (map.ContainsKey(leaf))
                {
                    object v = map[leaf];
                    return v == null ? string.Empty : Convert.ToString(v, CultureInfo.InvariantCulture);
                }

                object next = null;
                if (map.ContainsKey("result")) next = map["result"];
                else if (map.ContainsKey("result_")) next = map["result_"];
                if (next == null && map.ContainsKey("value")) next = map["value"];
                if (next == null) break;
                node = next;
            }

            return string.Empty;
        }

        private static string Str(Dictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v) || v == null) return string.Empty;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        /// <summary>只够用就好的 DevTools 客户端：发一条、等这一条的回复。</summary>
        private sealed class CdpClient : IDisposable
        {
            private readonly ClientWebSocket _ws = new ClientWebSocket();
            private int _seq;

            public CdpClient(string wsUrl)
            {
                _ws.Options.Proxy = null;
                using (var cts = new CancellationTokenSource(8000))
                {
                    _ws.ConnectAsync(new Uri(wsUrl), cts.Token).GetAwaiter().GetResult();
                }
            }

            public string Call(string method, string paramsJson, int timeoutMs)
            {
                int id = ++_seq;
                string msg = "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\""
                             + method + "\"" + (paramsJson == null ? string.Empty : ",\"params\":" + paramsJson) + "}";
                byte[] bytes = Encoding.UTF8.GetBytes(msg);
                using (var cts = new CancellationTokenSource(timeoutMs))
                {
                    _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token)
                        .GetAwaiter().GetResult();
                }

                var acc = new StringBuilder();
                var buffer = new byte[8192];
                int guard = 0;
                while (guard++ < 400)
                {
                    acc.Length = 0;
                    do
                    {
                        var seg = new ArraySegment<byte>(buffer);
                        using (var cts = new CancellationTokenSource(timeoutMs))
                        {
                            WebSocketReceiveResult r = _ws.ReceiveAsync(seg, cts.Token).GetAwaiter().GetResult();
                            if (r.MessageType == WebSocketMessageType.Close) return string.Empty;
                            acc.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                            if (r.EndOfMessage) break;
                        }
                    }
                    while (true);

                    string text = acc.ToString();
                    if (text.IndexOf("\"id\":" + id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) >= 0)
                    {
                        return text;
                    }
                }

                return string.Empty;
            }

            public void Dispose()
            {
                try
                {
                    _ws.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
