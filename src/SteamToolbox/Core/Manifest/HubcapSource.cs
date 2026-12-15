using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core.Manifest
{
    /// <summary>取二进制的小接缝（hubcap 的清单包是 ZIP），自检用假实现。</summary>
    public interface IZipHttp
    {
        bool TryGetZip(string url, string bearer, out byte[] body, out string message);
    }

    /// <summary>
    /// 带 Bearer 的 HTTPS 取二进制，代理走系统设置（与文本取数同一套判定）。
    /// </summary>
    public sealed class SystemProxyZipClient : IZipHttp
    {
        private readonly int _timeoutMs;

        public SystemProxyZipClient() : this(60000)
        {
        }

        public SystemProxyZipClient(int timeoutMs)
        {
            _timeoutMs = timeoutMs > 0 ? timeoutMs : 60000;
        }

        public bool TryGetZip(string url, string bearer, out byte[] body, out string message)
        {
            body = null;
            message = string.Empty;

            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = _timeoutMs;
                request.ReadWriteTimeout = _timeoutMs;
                request.UserAgent = "SteamToolbox/1.0";
                request.Accept = "application/zip,application/octet-stream,*/*";
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.Proxy = SystemProxyHttp.ResolveProxy();
                if (!string.IsNullOrWhiteSpace(bearer))
                {
                    request.Headers["Authorization"] = "Bearer " + bearer.Trim();
                }

                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    if (stream == null)
                    {
                        message = "响应没有内容";
                        return false;
                    }
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        body = memory.ToArray();
                    }
                }

                if (body.Length == 0)
                {
                    message = "响应是空的";
                    return false;
                }
                return true;
            }
            catch (WebException ex)
            {
                var http = ex.Response as HttpWebResponse;
                if (http == null)
                {
                    message = "网络不可达（" + ex.Status.ToString() + "）";
                    return false;
                }
                int code = (int)http.StatusCode;
                message = DescribeStatus(code);
                return false;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        public static string DescribeStatus(int code)
        {
            switch (code)
            {
                case 401:
                case 403:
                    return "HTTP " + code + "：密钥无效或已过期";
                case 404:
                    return "HTTP 404：这个 appid 在源的库里没有";
                case 429:
                    return "HTTP 429：今日额度用完或请求过快，稍后再试";
                default:
                    return "HTTP " + code.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public sealed class HubcapFetchResult
    {
        public bool Ok;
        public int AppId;
        public HubcapPackage Package;
        public bool FromCache;
        public string Message = string.Empty;
        public readonly List<string> Tried = new List<string>();
    }

    /// <summary>额度信息，来自 GET /api/v1/user/stats。</summary>
    public sealed class HubcapUsage
    {
        public bool HasValues;
        public int Used;
        public int Limit;
        public string ExpiresAt = string.Empty;

        public string Describe()
        {
            if (!HasValues) return string.Empty;
            string text = "今日已用 " + Used.ToString(CultureInfo.InvariantCulture) +
                          " / " + Limit.ToString(CultureInfo.InvariantCulture);
            if (ExpiresAt.Length > 0) text += "　密钥到期 " + ExpiresAt;
            return text;
        }
    }

    /// <summary>
    /// Hubcap Manifest 的接入点。只做两件事：按 appid 取清单包（ZIP），以及读额度。
    /// 官方要求不要批量抓取，所以这里只在用户点一下时取一个包，并落本地缓存。
    /// </summary>
    public static class HubcapSource
    {
        public const string BaseUrl = "https://hubcapmanifest.com";

        public static string PackageUrl(int appId)
        {
            return BaseUrl + "/api/v1/manifest/" + appId.ToString(CultureInfo.InvariantCulture);
        }

        public static string StatsUrl
        {
            get { return BaseUrl + "/api/v1/user/stats"; }
        }

        public static string CachePath(string cacheDirectory, int appId)
        {
            return Path.Combine(cacheDirectory, appId.ToString(CultureInfo.InvariantCulture) + ".zip");
        }

        public static HubcapFetchResult Fetch(int appId, string apiKey, string cacheDirectory, IZipHttp http)
        {
            var result = new HubcapFetchResult { AppId = appId };

            if (appId <= 0)
            {
                result.Message = "appid 要填正整数";
                return result;
            }
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                result.Message = "还没有填 Hubcap 密钥";
                return result;
            }

            string url = PackageUrl(appId);
            byte[] body;
            string message;
            if (http.TryGetZip(url, apiKey, out body, out message))
            {
                HubcapPackage package;
                string openMessage;
                if (HubcapPackage.TryOpen(appId, body, out package, out openMessage))
                {
                    result.Ok = true;
                    result.Package = package;
                    SaveCache(cacheDirectory, appId, body);
                    return result;
                }
                result.Tried.Add("返回的内容不是有效清单包：" + openMessage);
            }
            else
            {
                result.Tried.Add(message);
            }

            byte[] cached;
            if (TryLoadCache(cacheDirectory, appId, out cached))
            {
                HubcapPackage package;
                string openMessage;
                if (HubcapPackage.TryOpen(appId, cached, out package, out openMessage))
                {
                    result.Ok = true;
                    result.Package = package;
                    result.FromCache = true;
                    result.Message = "在线取失败，用了上次的本地缓存";
                    return result;
                }
            }

            result.Message = result.Tried.Count == 0 ? "取不到清单包" : result.Tried[0];
            return result;
        }

        /// <summary>额度是“顺带看一眼”，取不到不影响主流程，所以失败只回 message。</summary>
        public static bool TryReadUsage(string apiKey, ILuaHttp http, out HubcapUsage usage, out string message)
        {
            usage = new HubcapUsage();
            message = string.Empty;

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                message = "还没有填 Hubcap 密钥";
                return false;
            }

            string json;
            string httpMessage;
            if (!http.TryGetWithBearer(StatsUrl, apiKey, out json, out httpMessage))
            {
                message = httpMessage;
                return false;
            }

            return TryParseUsage(json, out usage, out message);
        }

        public static bool TryParseUsage(string json, out HubcapUsage usage, out string message)
        {
            usage = new HubcapUsage();
            message = string.Empty;
            if (string.IsNullOrWhiteSpace(json))
            {
                message = "额度响应是空的";
                return false;
            }

            Match used = Regex.Match(json, "\"daily_usage\"\\s*:\\s*(\\d+)");
            Match limit = Regex.Match(json, "\"daily_limit\"\\s*:\\s*(\\d+)");
            Match expires = Regex.Match(json, "\"api_key_expires_at\"\\s*:\\s*\"([^\"]*)\"");

            if (!used.Success || !limit.Success)
            {
                message = "额度响应里没有 daily_usage / daily_limit";
                return false;
            }

            usage.HasValues = true;
            usage.Used = int.Parse(used.Groups[1].Value, CultureInfo.InvariantCulture);
            usage.Limit = int.Parse(limit.Groups[1].Value, CultureInfo.InvariantCulture);
            if (expires.Success) usage.ExpiresAt = expires.Groups[1].Value;
            return true;
        }

        private static void SaveCache(string cacheDirectory, int appId, byte[] bytes)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory)) return;
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                File.WriteAllBytes(CachePath(cacheDirectory, appId), bytes);
            }
            catch (Exception)
            {
                // 缓存失败不影响本次结果。
            }
        }

        private static bool TryLoadCache(string cacheDirectory, int appId, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrWhiteSpace(cacheDirectory)) return false;
            try
            {
                string path = CachePath(cacheDirectory, appId);
                if (!File.Exists(path)) return false;
                bytes = File.ReadAllBytes(path);
                return bytes.Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
