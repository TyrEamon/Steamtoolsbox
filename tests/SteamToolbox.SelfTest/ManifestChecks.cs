using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using SteamToolbox.Core.Manifest;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 清单导入链路自检：解析 / 双后端重排 / 空壳判定 / 多源取数 / 缓存兜底 /
    /// 落盘备份与覆盖 / appinfo 存在性 / 后端识别。
    /// 全部在 %TEMP% 虚构目录里跑，HTTP 用假实现，不联网、不碰真实 Steam。
    /// </summary>
    internal static class ManifestChecks
    {
        private const string AppId = "646570";
        private const string DepotA = "646572";
        private const string DepotB = "646573";

        private const string SampleLua =
            "addappid(646570)\r\n" +
            "setManifestid(228983,\"8124929965194586177\")\r\n" +
            "addappid(646572,0,\"d46524b47e7a9384e6b575394a6e96940634c8db3f58e829182eb486ca60e425\")\r\n" +
            "setManifestid(646572,\"2910015420030023273\")\r\n" +
            "addappid(646573,0,\"7b0997618ad03031136f9caa6811f5d2c08ee7e0ac4b9c745675f12fd0354ee4\")\r\n" +
            "setManifestid(646573,\"5221386008033040636\")\r\n";

        private const string PlaceholderLua = "addappid(2868840)\r\n";

        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-manifest-import-" + Guid.NewGuid().ToString("N"));
            try
            {
                // 自检不启动真实浏览器：把「取正文」那一步换成桩，只验判定逻辑。
                Func<string, int, string, BrowserBody> savedFetch = LuaFetcher.BrowserFetch;
                LuaFetcher.BrowserFetch =
                    (path, waitMs, cookie) => new BrowserBody { Message = "自检不启动浏览器" };
                try
                {
                    RunCore((name, passed, detail) => check(name, passed, detail), root);
                }
                finally
                {
                    LuaFetcher.BrowserFetch = savedFetch;
                }
            }
            catch (Exception ex)
            {
                check("清单导入自检未处理异常", false, ex.GetType().Name);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
                catch (Exception)
                {
                    // 清理失败不影响结论。
                }
            }
        }

        private static void RunCore(Action<string, bool, string> check, string root)
        {
            Directory.CreateDirectory(root);

            // ---- 解析 ----
            LuaScript script;
            string message;
            bool parsed = LuaScript.TryParse(SampleLua, out script, out message);
            check("清单: 正常脚本能解析", parsed, message);
            check("清单: depot 数正确", parsed && script.DepotCount == 3, parsed ? script.DepotCount.ToString() : "-");
            check("清单: 清单数为 3", parsed && script.ManifestCount == 3, parsed ? script.ManifestCount.ToString() : "-");
            check("清单: 密钥数为 2", parsed && script.KeyCount == 2, parsed ? script.KeyCount.ToString() : "-");
            check("清单: 非空壳", parsed && !script.IsPlaceholder, "-");
            check("清单: 声明 appid 正确", parsed && script.DeclaredAppId == 646570, parsed ? script.DeclaredAppId.ToString() : "-");

            // ---- 双后端重排 ----
            string st = parsed ? script.Render(LuaBackend.SteamTools) : string.Empty;
            string ost = parsed ? script.Render(LuaBackend.OpenSteamTool) : string.Empty;
            check("清单: ST 用 addappid(d,0,key)", st.IndexOf("addappid(646572,0,\"", StringComparison.Ordinal) >= 0, Squash(st));
            check("清单: ST 用两参 setManifestid",
                st.IndexOf("setManifestid(646572,\"2910015420030023273\")", StringComparison.Ordinal) >= 0, Squash(st));
            check("清单: ST 不带三参尾巴", st.IndexOf(",0)", StringComparison.Ordinal) < 0, Squash(st));
            check("清单: OST 用 addappid(d,1,key)", ost.IndexOf("addappid(646572,1,\"", StringComparison.Ordinal) >= 0, Squash(ost));
            check("清单: OST 用三参 setManifestid",
                ost.IndexOf("setManifestid(646572,\"2910015420030023273\",0)", StringComparison.Ordinal) >= 0, Squash(ost));
            check("清单: 两种后端行数一致",
                parsed && st.Split('\n').Length == ost.Split('\n').Length, "-");

            // ---- 空壳与坏内容 ----
            LuaScript placeholder;
            check("清单: 只有 addappid 的脚本能解析", LuaScript.TryParse(PlaceholderLua, out placeholder, out message), message);
            check("清单: 空壳被识别", placeholder != null && placeholder.IsPlaceholder, "-");
            LuaScript bad;
            check("清单: 非 lua 文本被拒", !LuaScript.TryParse("hello world", out bad, out message), message);
            check("清单: 空文本被拒", !LuaScript.TryParse("   ", out bad, out message), message);
            check("清单: 坏密钥被拒",
                !LuaScript.TryParse("addappid(1,0,\"zzzz\")\r\nsetManifestid(1,\"5\")", out bad, out message), message);

            // ---- 取数与缓存 ----
            string cacheDir = Path.Combine(root, "cache");
            var http = new FakeHttp();
            string[] urls = LuaFetcher.DefaultUrls(646570);
            http.Fail.Add(urls[0]);
            http.Body[urls[1]] = SampleLua;
            LuaFetchResult fetched = LuaFetcher.Fetch(646570, cacheDir, http, string.Empty);
            check("清单: 首源失败后换备用源成功", fetched.Ok, fetched.Message);
            check("清单: 记录两个源都试过", fetched.Tried.Count == 2, fetched.Tried.Count.ToString());
            check("清单: 成功时写了缓存", File.Exists(LuaFetcher.CachePath(cacheDir, 646570)), cacheDir);

            var offline = new FakeHttp();
            offline.Fail.Add(urls[0]);
            offline.Fail.Add(urls[1]);
            LuaFetchResult cached = LuaFetcher.Fetch(646570, cacheDir, offline, string.Empty);
            check("清单: 断网时用缓存兜底", cached.Ok && cached.FromCache, cached.Message);

            var empty = new FakeHttp();
            empty.Body[urls[0]] = PlaceholderLua;
            empty.Fail.Add(urls[1]);
            LuaFetchResult shell = LuaFetcher.Fetch(2868840, Path.Combine(root, "cache2"), empty, string.Empty);
            check("清单: 空壳不算取到", !shell.Ok, shell.Message);

            var wrongId = new FakeHttp();
            wrongId.Body[urls[0]] = SampleLua;
            LuaFetchResult mismatch = LuaFetcher.Fetch(999001, Path.Combine(root, "cache3"), wrongId, string.Empty);
            check("清单: 串号脚本被拒", !mismatch.Ok, mismatch.Message);

            var custom = new FakeHttp();
            custom.Body["https://mirror.example/{appid}".Replace("{appid}", "646570")] = SampleLua;
            LuaFetchResult viaCustom = LuaFetcher.Fetch(
                646570, Path.Combine(root, "cache4"), custom, "https://mirror.example/{appid}");
            check("清单: 自定义模板优先", viaCustom.Ok && viaCustom.Source.IndexOf("mirror.example", StringComparison.Ordinal) >= 0,
                viaCustom.Message);

            // ---- 查各源 / 按源取 ----
            var scan = new FakeHttp();
            scan.Body[urls[0]] = PlaceholderLua;
            scan.Fail.Add(urls[1]);
            scan.FailMessage[urls[1]] = "HTTP 404";
            System.Collections.Generic.List<SourceProbe> probes = LuaFetcher.ProbeAll(646570, scan, string.Empty);
            check("清单: 查各源返回全部源（含听雨）", probes.Count == 3, probes.Count.ToString());
            check("清单: 空壳被标空壳", probes[0].State == SourceState.Placeholder && probes[0].StateText == "空壳", probes[0].Message);
            check("清单: 404 被标没有", probes[1].State == SourceState.Missing && probes[1].StateText == "没有", probes[1].Message);
            check("清单: 源名可读", probes[0].Name == "maniLuahub" && probes[1].Name == "cf-manifest-hub",
                probes[0].Name + "/" + probes[1].Name);

            var both = new FakeHttp();
            both.Body[urls[0]] = SampleLua;
            both.Body[urls[1]] = SampleLua;
            System.Collections.Generic.List<SourceProbe> bothProbes = LuaFetcher.ProbeAll(646570, both, string.Empty);
            check("清单: 两家都有时都标有",
                bothProbes[0].State == SourceState.Found && bothProbes[1].State == SourceState.Found, bothProbes[1].Message);
            check("清单: 查询阶段就带回正文", bothProbes[1].Text.IndexOf("setManifestid", StringComparison.Ordinal) >= 0,
                "没带回正文");

            var pick = new FakeHttp();
            pick.Body[urls[1]] = SampleLua;
            string pickDir = Path.Combine(root, "cache5");
            LuaFetchResult picked = LuaFetcher.FetchFrom(646570, urls[1], pickDir, pick);
            check("清单: 指定源能取到",
                picked.Ok && picked.Source.IndexOf("cf-manifest-hub", StringComparison.Ordinal) >= 0, picked.Message);
            check("清单: 按源取也写缓存", File.Exists(LuaFetcher.CachePath(pickDir, 646570)), pickDir);

            var noFallback = new FakeHttp();
            noFallback.Body[urls[1]] = SampleLua;
            LuaFetchResult stuck = LuaFetcher.FetchFrom(646570, urls[0], Path.Combine(root, "cache6"), noFallback);
            check("清单: 指定源失败不换源", !stuck.Ok && stuck.Tried.Count == 1, stuck.Message);
            check("清单: 源名映射",
                LuaFetcher.NameOf("https://hubcapmanifest.com/api/v1/manifest/1") == "Hubcap（含清单）", "映射错");

            // ---- 听雨（蛙云）：要 Steam 登录，靠用户贴的整串 Cookie ----
            string tingyu = LuaFetcher.TingyuUrl(646570);
            check("清单: 听雨地址", tingyu == "https://yun.liushuile.dpdns.org/api/lua/646570", tingyu);
            check("清单: 听雨源名", LuaFetcher.NameOf(tingyu) == "听雨（蛙云）", LuaFetcher.NameOf(tingyu));
            check("清单: Cookie 只发给听雨",
                LuaFetcher.CarriesCookie(tingyu, "sst_sess=x") && !LuaFetcher.CarriesCookie(urls[0], "sst_sess=x"),
                "判错了");

            var noCookie = new FakeHttp();
            System.Collections.Generic.List<SourceProbe> noCookieProbes = LuaFetcher.ProbeAll(646570, noCookie, string.Empty, null);
            SourceProbe tingyuNoCookie = noCookieProbes[2];
            check("清单: 没 Cookie 时听雨标要登录",
                tingyuNoCookie.State == SourceState.Failed && tingyuNoCookie.Message.IndexOf("要登录", StringComparison.Ordinal) >= 0,
                tingyuNoCookie.Message);
            check("清单: 没 Cookie 就不发听雨请求", noCookie.Tried.Count == 2 && noCookie.CookieCalls.Count == 0,
                noCookie.Tried.Count.ToString());

            var withCookie = new FakeHttp();
            withCookie.Body[tingyu] = SampleLua;
            System.Collections.Generic.List<SourceProbe> cookieProbes =
                LuaFetcher.ProbeAll(646570, withCookie, string.Empty, "sst_sess=abc; cf_clearance=def");
            check("清单: 带 Cookie 能查到听雨", cookieProbes[2].State == SourceState.Found, cookieProbes[2].Message);
            check("清单: Cookie 走的是带 Cookie 的通道",
                withCookie.CookieCalls.Count == 1 && withCookie.CookieCalls[0].EndsWith(tingyu, StringComparison.Ordinal),
                withCookie.CookieCalls.Count.ToString());

            LuaFetchResult tingyuTake = LuaFetcher.FetchFrom(646570, tingyu, Path.Combine(root, "cache7"), withCookie, "sst_sess=abc");
            check("清单: 听雨能按源取", tingyuTake.Ok && tingyuTake.Source == "听雨（蛙云）", tingyuTake.Message);

            var expired = new FakeHttp();
            expired.Fail.Add(tingyu);
            expired.FailMessage[tingyu] = "HTTP 401";
            SourceProbe expiredProbe = LuaFetcher.Probe(646570, tingyu, expired, "sst_sess=old");
            check("清单: 401 提示 Cookie 过期",
                expiredProbe.State == SourceState.Failed && expiredProbe.Message.IndexOf("过期", StringComparison.Ordinal) >= 0,
                expiredProbe.Message);

            var noLeak = new FakeHttp();
            noLeak.Body[urls[0]] = SampleLua;
            LuaFetcher.FetchFrom(646570, urls[0], Path.Combine(root, "cache8"), noLeak, "sst_sess=abc");
            check("清单: 别的源不走 Cookie 通道", noLeak.CookieCalls.Count == 0, noLeak.CookieCalls.Count.ToString());
            // ---- 落盘 ----
            string steam = Path.Combine(root, "steam");
            Directory.CreateDirectory(Path.Combine(steam, "config", "st-plug-in"));
            File.WriteAllText(Path.Combine(steam, "steam.exe"), string.Empty, new UTF8Encoding(false));
            string backups = Path.Combine(root, "backups");

            LuaInstallResult first = LuaInstaller.Install(steam, backups, 646570, SampleLua, LuaBackend.SteamTools, false);
            check("清单: 写入 ST 目录成功", first.Ok, first.Message);
            string written = Path.Combine(steam, "config", "st-plug-in", "646570.lua");
            check("清单: 文件在 st-plug-in 下", File.Exists(written), first.FullPath);
            string content = File.Exists(written) ? File.ReadAllText(written, Encoding.UTF8) : string.Empty;
            check("清单: 落盘内容是 ST 形态", content.IndexOf("addappid(646572,0,\"", StringComparison.Ordinal) >= 0, Squash(content));
            check("清单: 落盘无 BOM",
                File.Exists(written) && File.ReadAllBytes(written).Length > 0 && File.ReadAllBytes(written)[0] != 0xEF,
                "-");

            LuaInstallResult second = LuaInstaller.Install(steam, backups, 646570, SampleLua, LuaBackend.SteamTools, false);
            check("清单: 不覆盖时拒绝重写", !second.Ok, second.Message);

            LuaInstallResult third = LuaInstaller.Install(steam, backups, 646570, SampleLua, LuaBackend.SteamTools, true);
            check("清单: 覆盖时先备份", third.Ok && File.Exists(third.BackupPath), third.BackupPath);

            LuaInstallResult ostWrite = LuaInstaller.Install(steam, backups, 646570, SampleLua, LuaBackend.OpenSteamTool, false);
            check("清单: OST 写到 config\\lua", ostWrite.Ok &&
                File.Exists(Path.Combine(steam, "config", "lua", "646570.lua")), ostWrite.FullPath);

            LuaInstallResult noExe = LuaInstaller.Install(Path.Combine(root, "nope"), backups, 646570, SampleLua,
                LuaBackend.SteamTools, false);
            check("清单: 目录不对时拒绝写入", !noExe.Ok, noExe.Message);

            LuaInstallResult shellWrite = LuaInstaller.Install(steam, backups, 2868840, PlaceholderLua, LuaBackend.SteamTools, false);
            check("清单: 空壳不落盘", !shellWrite.Ok, shellWrite.Message);

            // ---- 备用目录名 ----
            string altSteam = Path.Combine(root, "alt-steam");
            Directory.CreateDirectory(Path.Combine(altSteam, "config", "stplug-in"));
            File.WriteAllText(Path.Combine(altSteam, "steam.exe"), string.Empty, new UTF8Encoding(false));
            LuaInstallResult alt = LuaInstaller.Install(altSteam, backups, 646570, SampleLua, LuaBackend.SteamTools, false);
            check("清单: 兼容 stplug-in 目录名",
                alt.Ok && File.Exists(Path.Combine(altSteam, "config", "stplug-in", "646570.lua")), alt.RelativePath);

            // ---- appinfo 存在性 ----
            string appInfoRoot = Path.Combine(root, "appinfo");
            Directory.CreateDirectory(Path.Combine(appInfoRoot, "appcache"));
            byte[] blob = new byte[64];
            WriteInt32(blob, 8, 646570);
            WriteInt32(blob, 32, 646570);
            File.WriteAllBytes(Path.Combine(appInfoRoot, "appcache", "appinfo.vdf"), blob);

            int occurrences;
            string infoMessage;
            AppInfoPresence present = AppInfoIndex.Probe(appInfoRoot, 646570, out occurrences, out infoMessage);
            check("清单: 档案命中判为存在", present == AppInfoPresence.Present, occurrences.ToString());

            byte[] single = new byte[64];
            WriteInt32(single, 8, 646570);
            File.WriteAllBytes(Path.Combine(appInfoRoot, "appcache", "appinfo.vdf"), single);
            AppInfoPresence missing = AppInfoIndex.Probe(appInfoRoot, 646570, out occurrences, out infoMessage);
            check("清单: 只命中一次判为缺失", missing == AppInfoPresence.Missing, occurrences.ToString());

            AppInfoPresence unknown = AppInfoIndex.Probe(Path.Combine(root, "empty-root"), 646570, out occurrences, out infoMessage);
            check("清单: 没有 vdf 时判为未知", unknown == AppInfoPresence.Unknown, infoMessage);

            // ---- 后端识别 ----
            check("清单: 干净目录识别不出后端", LuaInstaller.Detect(steam) == null, "-");

            string stRoot = Path.Combine(root, "st-root");
            Directory.CreateDirectory(stRoot);
            File.WriteAllText(Path.Combine(stRoot, "XInput1_4.dll"), string.Empty, new UTF8Encoding(false));
            check("清单: 有 XInput1_4 判为 ST", LuaInstaller.Detect(stRoot) == LuaBackend.SteamTools, "-");

            string ostRoot = Path.Combine(root, "ost-root");
            Directory.CreateDirectory(Path.Combine(ostRoot, "bin"));
            File.WriteAllText(Path.Combine(ostRoot, "bin", "dwmapi.dll"), string.Empty, new UTF8Encoding(false));
            check("清单: 有 bin\\dwmapi 判为 OST", LuaInstaller.Detect(ostRoot) == LuaBackend.OpenSteamTool, "-");

            RunHubcapChecks(check, root, steam, backups);
        }

        /// <summary>
        /// hubcap 清单包：ZIP 解包、串号/非 ZIP 拒绝、lua 与 manifest 一起落盘、同名清单跳过、
        /// 额度解析、Bearer 透传。全部离线（ZIP 在内存里现造）。
        /// </summary>
        private static void RunHubcapChecks(Action<string, bool, string> check, string root, string steam, string backups)
        {
            const string hubLua =
                "addappid(646570,1,\"3f2a0e8c9b4b0d1f6d8a3c5e7b9d1f3a4c6e8b0d2f4a6c8e0b2d4f6a8c0e2b4d\")\r\n" +
                "setManifestid(228983,\"8124929965194586177\",648216)\r\n" +
                "addappid(646572,1,\"d46524b47e7a9384e6b575394a6e96940634c8db3f58e829182eb486ca60e425\")\r\n" +
                "setManifestid(646572,\"2910015420030023273\",193442508)\r\n";

            var files = new Dictionary<string, byte[]>();
            files["646570.lua"] = Encoding.UTF8.GetBytes(hubLua);
            files["646572_2910015420030023273.manifest"] = new byte[] { 1, 2, 3, 4, 5 };
            files["646573_5221386008033040636.manifest"] = new byte[] { 6, 7, 8 };
            byte[] zip = BuildZip(files);

            HubcapPackage package;
            string message;
            check("hubcap: ZIP 能解开", HubcapPackage.TryOpen(646570, zip, out package, out message), message);
            check("hubcap: 读到 2 个清单", package != null && package.Manifests.Count == 2,
                package == null ? "-" : package.Manifests.Count.ToString());
            check("hubcap: lua 带三参清单号能解析",
                package != null && package.LuaText.IndexOf("\"2910015420030023273\",193442508", StringComparison.Ordinal) >= 0, "-");
            check("hubcap: 清单名解析出 depot",
                package != null && package.Manifests[0].DepotId == 646572,
                package == null ? "-" : package.Manifests[0].FileName);

            HubcapPackage bad;
            check("hubcap: 非 ZIP 被拒", !HubcapPackage.TryOpen(646570, Encoding.UTF8.GetBytes("not a zip"), out bad, out message), message);
            check("hubcap: 空包被拒", !HubcapPackage.TryOpen(646570, new byte[0], out bad, out message), message);

            var wrongIdZip = new Dictionary<string, byte[]>();
            wrongIdZip["646570.lua"] = Encoding.UTF8.GetBytes(SampleLua);
            wrongIdZip["646572_2910015420030023273.manifest"] = new byte[] { 9 };
            check("hubcap: 包里 lua 串号被拒",
                !HubcapPackage.TryOpen(999001, BuildZip(wrongIdZip), out bad, out message), message);

            // ---- 落盘：lua + manifest 一起 ----
            HubcapInstallResult wrote = HubcapInstaller.Install(steam, backups, 646570, package, LuaBackend.SteamTools, true);
            check("hubcap: 一起落盘成功", wrote.Ok, wrote.Message);
            check("hubcap: 写了 2 个清单", wrote.ManifestsWritten == 2, wrote.ManifestsWritten.ToString());
            check("hubcap: 清单进了 depotcache",
                File.Exists(Path.Combine(steam, HubcapInstaller.DepotCacheRelative, "646572_2910015420030023273.manifest")),
                wrote.LuaRelativePath);
            string hubWritten = Path.Combine(steam, "config", "st-plug-in", "646570.lua");
            string hubContent = File.Exists(hubWritten) ? File.ReadAllText(hubWritten, Encoding.UTF8) : string.Empty;
            check("hubcap: 落盘 lua 按后端转了 ST 形态",
                hubContent.IndexOf("addappid(646572,0,\"", StringComparison.Ordinal) >= 0
                && hubContent.IndexOf("setManifestid(646572,\"2910015420030023273\")", StringComparison.Ordinal) >= 0,
                Squash(hubContent));

            HubcapInstallResult again = HubcapInstaller.Install(steam, backups, 646570, package, LuaBackend.SteamTools, true);
            check("hubcap: 重复写时同名清单跳过", again.Ok && again.ManifestsWritten == 0 && again.ManifestsSkipped == 2,
                again.ManifestsSkipped.ToString());

            // ---- 取数 ----
            var zipHttp = new FakeZipHttp();
            zipHttp.Body[HubcapSource.PackageUrl(646570)] = zip;
            string hubCache = Path.Combine(root, "hubcap-cache");
            HubcapFetchResult hubFetch = HubcapSource.Fetch(646570, "test-key", hubCache, zipHttp);
            check("hubcap: 取包成功", hubFetch.Ok && hubFetch.Package != null, hubFetch.Message);
            check("hubcap: Bearer 透传给请求", zipHttp.LastBearer == "test-key", zipHttp.LastBearer);
            check("hubcap: 成功后写了本地缓存", File.Exists(HubcapSource.CachePath(hubCache, 646570)), hubCache);

            HubcapFetchResult noKey = HubcapSource.Fetch(646570, string.Empty, hubCache, new FakeZipHttp());
            check("hubcap: 没密钥直接拒", !noKey.Ok, noKey.Message);

            var deadZip = new FakeZipHttp();
            deadZip.Fail.Add(HubcapSource.PackageUrl(646570));
            HubcapFetchResult fromCache = HubcapSource.Fetch(646570, "test-key", hubCache, deadZip);
            check("hubcap: 在线失败退回本地缓存", fromCache.Ok && fromCache.FromCache, fromCache.Message);

            // ---- 额度 ----
            HubcapUsage usage;
            const string statsJson =
                "{\"user_id\":\"1\",\"daily_usage\":7,\"daily_limit\":25,\"api_key_expires_at\":\"2026-12-22T17:53:32\"}";
            check("hubcap: 额度能解析", HubcapSource.TryParseUsage(statsJson, out usage, out message), message);
            check("hubcap: 额度数值正确", usage != null && usage.Used == 7 && usage.Limit == 25,
                usage == null ? "-" : usage.Describe());
            check("hubcap: 额度到期时间带上", usage != null && usage.ExpiresAt.Length > 0, usage == null ? "-" : usage.ExpiresAt);
            check("hubcap: 到期时间显示收成分钟",
                HubcapUsage.FriendlyDate("2026-12-22T17:53:32.831902Z").Length == 16,
                HubcapUsage.FriendlyDate("2026-12-22T17:53:32.831902Z"));
            check("hubcap: 不认识的日期原样返回",
                HubcapUsage.FriendlyDate("not-a-date") == "not-a-date", "-");
            HubcapUsage none;
            check("hubcap: 没有额度字段时判失败", !HubcapSource.TryParseUsage("{\"status\":\"ok\"}", out none, out message), message);
            check("hubcap: 401 提示密钥问题",
                SystemProxyZipClient.DescribeStatus(401).IndexOf("密钥", StringComparison.Ordinal) >= 0, "-");
            check("hubcap: 429 提示额度", SystemProxyZipClient.DescribeStatus(429).IndexOf("额度", StringComparison.Ordinal) >= 0, "-");

            // ---- 404 记忆：明确没有的 appid 别再白花额度 ----
            var missHttp = new FakeZipHttp();
            string missingUrl = HubcapSource.PackageUrl(4001890);
            missHttp.Fail.Add(missingUrl);
            missHttp.FailMessage[missingUrl] = SystemProxyZipClient.DescribeStatus(404);
            HubcapFetchResult missing = HubcapSource.Fetch(4001890, "test-key", hubCache, missHttp);
            check("hubcap: 404 标成 NotFound", !missing.Ok && missing.NotFound, missing.Message);
            check("hubcap: 404 记进 miss 清单", HubcapSource.IsKnownMiss(hubCache, 4001890), HubcapSource.MissFile(hubCache));
            check("hubcap: miss 清单路径在 hubcap-cache 下",
                HubcapSource.MissFile(hubCache).EndsWith("miss.txt", StringComparison.OrdinalIgnoreCase),
                HubcapSource.MissFile(hubCache));
            check("hubcap: miss 记录不误伤别的 appid", !HubcapSource.IsKnownMiss(hubCache, 646570), "-");

            HubcapSource.RecordMiss(hubCache, 646570);
            check("hubcap: 手动记 miss 生效", HubcapSource.IsKnownMiss(hubCache, 646570), "-");
            var freshZip = new FakeZipHttp();
            freshZip.Body[HubcapSource.PackageUrl(646570)] = zip;
            HubcapFetchResult recovered = HubcapSource.Fetch(646570, "test-key", hubCache, freshZip);
            check("hubcap: 取到之后清掉 miss 记录",
                recovered.Ok && !HubcapSource.IsKnownMiss(hubCache, 646570), recovered.Message);
            check("hubcap: miss.txt 里只剩真 404 的 appid",
                File.ReadAllText(HubcapSource.MissFile(hubCache)).Trim() == "4001890",
                File.ReadAllText(HubcapSource.MissFile(hubCache)).Trim().Replace("\r", " ").Replace("\n", " "));

            // ---- 免费探针：/api/v1/status 实测不扣额度，先问再决定要不要花额度取包 ----
            check("hubcap: status 地址拼对",
                HubcapSource.StatusUrl(4001890) == "https://hubcapmanifest.com/api/v1/status/4001890",
                HubcapSource.StatusUrl(4001890));

            const string availableJson =
                "{\"app_id\":\"4001890\",\"game_name\":\"How to Fish\",\"status\":\"available\",\"manifest_file_exists\":true,"
                + "\"update_in_progress\":false,\"file_size\":50153,\"needs_update\":false}";
            HubcapStatus status;
            string statusMessage;
            check("hubcap: status 能解析",
                HubcapSource.TryParseStatus(4001890, availableJson, out status, out statusMessage), statusMessage);
            check("hubcap: status 判为有货", status != null && status.Available && !status.NotFound,
                status == null ? "-" : status.Status);
            check("hubcap: status 带游戏名", status != null && status.GameName == "How to Fish",
                status == null ? "-" : status.GameName);
            check("hubcap: status 带包大小", status != null && status.FileSize == 50153,
                status == null ? "-" : status.FileSize.ToString());
            check("hubcap: status 说明里带 KB", status != null && status.Describe().IndexOf("KB", StringComparison.Ordinal) >= 0,
                status == null ? "-" : status.Describe());

            const string absentJson = "{\"app_id\":\"999999999\",\"status\":\"not_found\",\"message\":\"Game not found in library\"}";
            HubcapStatus absent;
            check("hubcap: not_found 能解析",
                HubcapSource.TryParseStatus(999999999, absentJson, out absent, out statusMessage), statusMessage);
            check("hubcap: not_found 判为没有", absent != null && absent.NotFound && !absent.Available,
                absent == null ? "-" : absent.Status);
            check("hubcap: not_found 说明可读", absent != null && absent.Describe().IndexOf("没有", StringComparison.Ordinal) >= 0,
                absent == null ? "-" : absent.Describe());
            check("hubcap: status 缺字段时判失败",
                !HubcapSource.TryParseStatus(1, "{\"ok\":true}", out absent, out statusMessage), statusMessage);

            var statusHttp = new FakeHttp();
            statusHttp.Body[HubcapSource.StatusUrl(4001890)] = availableJson;
            HubcapStatus probed;
            check("hubcap: status 走 Bearer 取到",
                HubcapSource.TryReadStatus(4001890, "test-key", statusHttp, out probed, out statusMessage) && probed.Available,
                statusMessage);
            check("hubcap: 没密钥时不发 status 请求",
                !HubcapSource.TryReadStatus(4001890, "  ", statusHttp, out probed, out statusMessage), statusMessage);
        }

        private static byte[] BuildZip(Dictionary<string, byte[]> files)
        {
            using (var memory = new MemoryStream())
            {
                using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    foreach (var pair in files)
                    {
                        ZipArchiveEntry entry = archive.CreateEntry(pair.Key, CompressionLevel.Fastest);
                        using (Stream stream = entry.Open())
                        {
                            stream.Write(pair.Value, 0, pair.Value.Length);
                        }
                    }
                }
                return memory.ToArray();
            }
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static string Squash(string text)
        {
            if (string.IsNullOrEmpty(text)) return "-";
            string flat = text.Replace("\r", " ").Replace("\n", " ");
            return flat.Length <= 120 ? flat : flat.Substring(0, 120);
        }

        private sealed class FakeHttp : ILuaHttp
        {
            public readonly Dictionary<string, string> Body = new Dictionary<string, string>();
            public readonly List<string> Fail = new List<string>();
            public readonly Dictionary<string, string> FailMessage = new Dictionary<string, string>();
            public readonly List<string> Tried = new List<string>();
            public readonly List<string> CookieCalls = new List<string>();

            public bool TryGet(string url, out string body, out string message)
            {
                body = string.Empty;
                message = string.Empty;
                Tried.Add(url);
                if (Fail.Contains(url))
                {
                    message = FailMessage.ContainsKey(url) ? FailMessage[url] : "测试里指定的失败";
                    return false;
                }
                if (Body.TryGetValue(url, out body)) return true;
                message = "测试里没有配置这个地址";
                return false;
            }

            public bool TryGetWithBearer(string url, string bearer, out string body, out string message)
            {
                return TryGet(url, out body, out message);
            }

            /// <summary>带 Cookie 的通道单独记一笔，供断言“Cookie 只发给听雨”。</summary>
            public bool TryGetWithCookie(string url, string cookie, out string body, out string message)
            {
                CookieCalls.Add(url ?? string.Empty);
                return TryGet(url, out body, out message);
            }
        }

        private sealed class FakeZipHttp : IZipHttp
        {
            public readonly Dictionary<string, byte[]> Body = new Dictionary<string, byte[]>();
            public readonly List<string> Fail = new List<string>();
            public readonly Dictionary<string, string> FailMessage = new Dictionary<string, string>();
            public string LastBearer = string.Empty;

            public bool TryGetZip(string url, string bearer, out byte[] body, out string message)
            {
                body = null;
                message = string.Empty;
                LastBearer = bearer ?? string.Empty;
                if (Fail.Contains(url))
                {
                    message = FailMessage.ContainsKey(url) ? FailMessage[url] : "测试里指定的失败";
                    return false;
                }
                if (Body.TryGetValue(url, out body)) return true;
                message = "测试里没有配置这个地址";
                return false;
            }
        }
    }
}

