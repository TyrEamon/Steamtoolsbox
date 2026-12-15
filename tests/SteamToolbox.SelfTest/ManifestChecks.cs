using System;
using System.Collections.Generic;
using System.IO;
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
                RunCore((name, passed, detail) => check(name, passed, detail), root);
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

            public bool TryGet(string url, out string body, out string message)
            {
                body = string.Empty;
                message = string.Empty;
                if (Fail.Contains(url))
                {
                    message = "测试里指定的失败";
                    return false;
                }
                if (Body.TryGetValue(url, out body)) return true;
                message = "测试里没有配置这个地址";
                return false;
            }
        }
    }
}
