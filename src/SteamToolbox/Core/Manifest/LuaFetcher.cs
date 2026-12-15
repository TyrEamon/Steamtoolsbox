using System;
using System.Collections.Generic;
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

    /// <summary>
    /// 多源取 lua。顺序是：本地缓存（仅在全部在线源失败时才用）→ 明路源 → 备用镜像 → 自定义模板。
    /// 空壳（没有 setManifestid）不当作成功，继续试下一个源。
    /// </summary>
    public static class LuaFetcher
    {
        /// <summary>自定义源的 URL 模板，{appid} 会被替换。给自建镜像/内网源留的口子。</summary>
        public const string AppIdToken = "{appid}";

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
