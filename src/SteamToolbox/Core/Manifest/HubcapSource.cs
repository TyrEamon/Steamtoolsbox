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

        /// <summary>源明确回 404：这个 appid 它库里没有。记进 miss 清单，免得再花额度。</summary>
        public bool NotFound;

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
            if (ExpiresAt.Length > 0) text += "　密钥到期 " + FriendlyDate(ExpiresAt);
            return text;
        }

        /// <summary>源给的到期时间是带微秒的 ISO 串，显示时收成“yyyy-MM-dd HH:mm（本地）”。</summary>
        public static string FriendlyDate(string iso)
        {
            DateTime parsed;
            if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
            {
                return iso;
            }
            return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// GET /api/v1/status/&lt;appid&gt; 的结果。实测这个接口不计额度（连查三次 daily_usage 都不动），
    /// 所以先用它判断源里有没有，再决定要不要花额度取包。
    /// </summary>
    public sealed class HubcapStatus
    {
        public int AppId;
        public string GameName = string.Empty;
        public string Status = string.Empty;
        public bool ManifestFileExists;
        public long FileSize;
        public bool NeedsUpdate;

        public bool Available
        {
            get { return Status == "available"; }
        }

        public bool NotFound
        {
            get { return Status == "not_found"; }
        }

        public string Describe()
        {
            if (NotFound) return "Hubcap 库里没有这个 appid";
            string text = Available ? "Hubcap 有" : "Hubcap 状态 " + Status;
            if (GameName.Length > 0) text += "：" + GameName;
            if (FileSize > 0) text += "，清单包 " + (FileSize / 1024).ToString(CultureInfo.InvariantCulture) + " KB";
            if (Available && !ManifestFileExists) text += "，但源里清单文件缺失";
            if (NeedsUpdate) text += "，源标了待更新";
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

        public static string StatusUrl(int appId)
        {
            return BaseUrl + "/api/v1/status/" + appId.ToString(CultureInfo.InvariantCulture);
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
                    ClearMiss(cacheDirectory, appId);
                    return result;
                }
                result.Tried.Add("返回的内容不是有效清单包：" + openMessage);
            }
            else
            {
                result.Tried.Add(message);
                if (message.StartsWith("HTTP 404", StringComparison.Ordinal))
                {
                    result.NotFound = true;
                    RecordMiss(cacheDirectory, appId);
                }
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

        /// <summary>free 探针：/api/v1/status/&lt;appid&gt; 不计额度，用来判断要不要真的花额度取包。</summary>
        public static bool TryReadStatus(int appId, string apiKey, ILuaHttp http, out HubcapStatus status, out string message)
        {
            status = null;
            message = string.Empty;

            if (appId <= 0)
            {
                message = "appid 要填正整数";
                return false;
            }
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                message = "还没有填 Hubcap 密钥";
                return false;
            }

            string json;
            string httpMessage;
            if (!http.TryGetWithBearer(StatusUrl(appId), apiKey, out json, out httpMessage))
            {
                message = httpMessage;
                return false;
            }

            return TryParseStatus(appId, json, out status, out message);
        }

        public static bool TryParseStatus(int appId, string json, out HubcapStatus status, out string message)
        {
            status = null;
            message = string.Empty;
            if (string.IsNullOrWhiteSpace(json))
            {
                message = "状态响应是空的";
                return false;
            }

            Match state = Regex.Match(json, "\"status\"\\s*:\\s*\"([^\"]*)\"");
            if (!state.Success)
            {
                message = "状态响应里没有 status 字段";
                return false;
            }

            var parsed = new HubcapStatus { AppId = appId, Status = state.Groups[1].Value };

            Match name = Regex.Match(json, "\"game_name\"\\s*:\\s*\"([^\"]*)\"");
            if (name.Success) parsed.GameName = name.Groups[1].Value;

            Match exists = Regex.Match(json, "\"manifest_file_exists\"\\s*:\\s*(true|false)");
            if (exists.Success) parsed.ManifestFileExists = exists.Groups[1].Value == "true";

            Match size = Regex.Match(json, "\"file_size\"\\s*:\\s*(\\d+)");
            if (size.Success) long.TryParse(size.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed.FileSize);

            Match update = Regex.Match(json, "\"needs_update\"\\s*:\\s*(true|false)");
            if (update.Success) parsed.NeedsUpdate = update.Groups[1].Value == "true";

            status = parsed;
            return true;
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

        /// <summary>源没有的 appid 记在这里，一行一个；下次点取包前先看它，别白扣额度。</summary>
        public static string MissFile(string cacheDirectory)
        {
            return Path.Combine(cacheDirectory, "miss.txt");
        }

        public static bool IsKnownMiss(string cacheDirectory, int appId)
        {
            return ReadMiss(cacheDirectory).Contains(appId);
        }

        public static void RecordMiss(string cacheDirectory, int appId)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) || appId <= 0) return;
            try
            {
                HashSet<int> known = ReadMiss(cacheDirectory);
                if (known.Contains(appId)) return;
                Directory.CreateDirectory(cacheDirectory);
                File.AppendAllText(
                    MissFile(cacheDirectory),
                    appId.ToString(CultureInfo.InvariantCulture) + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch (Exception)
            {
                // 记不下来不影响本次结果。
            }
        }

        public static void ClearMiss(string cacheDirectory, int appId)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) || appId <= 0) return;
            try
            {
                HashSet<int> known = ReadMiss(cacheDirectory);
                if (!known.Remove(appId)) return;
                var lines = new List<string>();
                foreach (int id in known) lines.Add(id.ToString(CultureInfo.InvariantCulture));
                File.WriteAllLines(MissFile(cacheDirectory), lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception)
            {
                // 同上。
            }
        }

        private static HashSet<int> ReadMiss(string cacheDirectory)
        {
            var known = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(cacheDirectory)) return known;
            try
            {
                string path = MissFile(cacheDirectory);
                if (!File.Exists(path)) return known;
                foreach (string line in File.ReadAllLines(path))
                {
                    int id;
                    if (int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0)
                    {
                        known.Add(id);
                    }
                }
            }
            catch (Exception)
            {
                // 读不到就当没有。
            }
            return known;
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
