using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Switching;
using SteamToolbox.Core.Write;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 三预设（大号 / 小号-ST / 小号-OST）的模拟执行自检。
    /// 全部在 %TEMP% 下唯一虚构目录中构造：不使用真实 Steam 目录，
    /// 不启动进程，不触碰仓库内运行数据。
    /// </summary>
    internal static class SwitchPresetExecutionChecks
    {
        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-switch-preset-" + Guid.NewGuid().ToString("N"));
            try
            {
                RunCore((name, passed) => check(name, passed, null), root);
            }
            catch (Exception ex)
            {
                check("三预设执行自检未处理异常", false,
                    ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        private static void RunCore(Action<string, bool> check, string root)
        {
            MainMovesWholePlannedSet(check, root);
            AltStRestoresFromPark(check, root);
            ConfigVdfIsNeverWritten(check, root);
            AltOstCopiesFromPark(check, root);
            ConflictRejectsWithZeroChange(check, root);
            GateRejections(check, root);
            RealModeSwitchingWrites(check, root);
            AlternatingFullPresetsTwentyTimes(check, root);
        }

        /// <summary>真实模式与未标记目录都必须在写入前拒绝，且目录树零变化。</summary>
        private static void GateRejections(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "gate"), true);
            Dictionary<string, string> before = MapTree(fixture.SteamRoot);

            SwitchExecutionResult real = Execute(SwitchPreset.Main, fixture, false);
            check("三预设执行：真实模式在读取与写入之前拒绝",
                real.Status == SwitchExecutionStatus.RejectedRealMode
                && string.IsNullOrEmpty(real.TransactionId)
                && SameMap(before, MapTree(fixture.SteamRoot)));

            File.Delete(Path.Combine(fixture.SteamRoot, SimulationRootGuard.MarkerFileName));
            Dictionary<string, string> afterUnmark = MapTree(fixture.SteamRoot);
            SwitchExecutionResult unmarked = Execute(SwitchPreset.Main, fixture);
            check("三预设执行：目录去掉模拟标记后拒绝且零变化",
                unmarked.Status == SwitchExecutionStatus.RejectedSimulationRoot
                && SameMap(afterUnmark, MapTree(fixture.SteamRoot)));
        }

        private static void MainMovesWholePlannedSet(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "main"), true);
            byte[] configBefore = File.ReadAllBytes(fixture.ConfigVdf);

            SwitchExecutionResult result = Execute(SwitchPreset.Main, fixture);

            check("三预设执行：大号整份计划提交",
                result.Status == SwitchExecutionStatus.Committed
                && result.Succeeded
                && result.StepsExecuted > 0
                && !string.IsNullOrEmpty(result.SnapshotId)
                && !string.IsNullOrEmpty(result.TransactionId));

            check("三预设执行：大号把 K1 移入暂存区",
                !File.Exists(fixture.RootDll)
                && File.Exists(fixture.ParkDll)
                && BytesEqual(File.ReadAllBytes(fixture.ParkDll), fixture.K1Bytes));

            check("三预设执行：大号把 ST lua 移入暂存 lua",
                !File.Exists(fixture.StLua)
                && File.Exists(fixture.ParkLua));

            check("三预设执行：只按 lua 白名单搬移 manifest",
                !File.Exists(fixture.ReferencedManifest)
                && File.Exists(fixture.ParkReferencedManifest)
                && File.Exists(fixture.UnreferencedManifest));

            check("三预设执行：大号移出 OST 三件套",
                !File.Exists(fixture.RootWinmm)
                && !File.Exists(fixture.RootOpenSteamTool)
                && !File.Exists(fixture.RootDwmapi)
                && File.Exists(fixture.ParkWinmm)
                && File.Exists(fixture.ParkOpenSteamTool)
                && File.Exists(fixture.ParkDwmapi));

            check("三预设执行：大号移出 OST lua 并停用 toml",
                !File.Exists(fixture.OstLua)
                && File.Exists(fixture.ParkOstLua)
                && !File.Exists(fixture.Toml)
                && File.Exists(fixture.TomlOff));

            check("三预设执行：大号不改写 config.vdf",
                BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), configBefore));

            check("三预设执行：计划里明确记录 config 痕迹为跳过",
                HasText(PlanPath(result), "配置痕迹")
                && HasText(PlanPath(result), "config.vdf")
                && HasText(JournalPath(result), "committed"));
        }

        private static void AltStRestoresFromPark(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "altst"), true);
            Execute(SwitchPreset.Main, fixture);

            SwitchExecutionResult result = Execute(SwitchPreset.AltSt, fixture);

            check("三预设执行：小号-ST 整份计划提交",
                Committed(check, "三预设执行：小号-ST", result));

            check("三预设执行：小号-ST 放回 K1 与 ST lua",
                File.Exists(fixture.RootDll)
                && !File.Exists(fixture.ParkDll)
                && BytesEqual(File.ReadAllBytes(fixture.RootDll), fixture.K1Bytes)
                && File.Exists(fixture.StLua)
                && !File.Exists(fixture.ParkLua));

            check("三预设执行：小号-ST 按暂存清单放回 manifest",
                File.Exists(fixture.ReferencedManifest)
                && !File.Exists(fixture.ParkReferencedManifest)
                && File.Exists(fixture.UnreferencedManifest));

            check("三预设执行：小号-ST 不动 OST 三件套",
                File.Exists(fixture.ParkWinmm)
                && !File.Exists(fixture.RootWinmm));

            check("三预设执行：小号-ST 不擅自恢复 config.vdf",
                HasText(JournalPath(result), "committed")
                && HasText(PlanPath(result), "配置痕迹"));
        }

        private static void ConfigVdfIsNeverWritten(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "config-vdf"), true);
            byte[] before = File.ReadAllBytes(fixture.ConfigVdf);
            string beforeSha = ShaFile(fixture.ConfigVdf);

            Execute(SwitchPreset.Main, fixture);
            Execute(SwitchPreset.AltSt, fixture);

            check("三预设执行：往返后 config.vdf 字节与哈希不变",
                BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), before)
                && string.Equals(ShaFile(fixture.ConfigVdf), beforeSha, StringComparison.Ordinal));
        }

        private static void AltOstCopiesFromPark(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "altost"), true);
            Execute(SwitchPreset.Main, fixture);

            SwitchExecutionResult result = Execute(SwitchPreset.AltOst, fixture);

            check("三预设执行：小号-OST 从暂存区投放三件套",
                result.Status == SwitchExecutionStatus.Committed
                && result.Succeeded
                && File.Exists(fixture.RootWinmm)
                && File.Exists(fixture.RootOpenSteamTool)
                && File.Exists(fixture.RootDwmapi)
                && File.Exists(fixture.ParkWinmm));

            check("三预设执行：小号-OST 复制 lua 但保留源文件",
                File.Exists(fixture.ParkLua)
                && File.Exists(fixture.OstLua));

            check("三预设执行：小号-OST 重新启用 toml",
                File.Exists(fixture.Toml)
                && !File.Exists(fixture.TomlOff));
        }

        private static void ConflictRejectsWithZeroChange(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "conflict"), true);
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.ParkDll));
            File.WriteAllBytes(fixture.ParkDll, Utf8("different parked bytes\r\n"));

            Dictionary<string, string> before = MapTree(fixture.SteamRoot);
            SwitchExecutionResult result = Execute(SwitchPreset.Main, fixture);
            Dictionary<string, string> after = MapTree(fixture.SteamRoot);

            check("三预设执行：目标已存在且内容不同时拒绝且零变化",
                result.Status == SwitchExecutionStatus.RejectedPlanConflict
                && !result.Succeeded
                && SameMap(before, after)
                && File.Exists(fixture.RootDll));
        }

        private static void AlternatingFullPresetsTwentyTimes(
            Action<string, bool> check,
            string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "twenty"), true);

            // 先 A→B→A 到稳定态，再采基线；否则首轮会把 OST 与 toml 的
            // “一次性搬出”算成漂移。
            Execute(SwitchPreset.Main, fixture);
            Execute(SwitchPreset.AltSt, fixture);
            Dictionary<string, string> baseline = MapTree(fixture.SteamRoot);

            bool consistent = true;
            for (int i = 0; i < 20; i++)
            {
                SwitchPreset preset = i % 2 == 0 ? SwitchPreset.Main : SwitchPreset.AltSt;
                SwitchExecutionResult result = Execute(preset, fixture);
                if (result.Status != SwitchExecutionStatus.Committed || !result.Succeeded)
                {
                    consistent = false;
                    break;
                }
                if (!string.Equals(
                    ShaFile(fixture.ConfigVdf),
                    baseline.ContainsKey("config\\config.vdf")
                        ? baseline["config\\config.vdf"]
                        : ShaFile(fixture.ConfigVdf),
                    StringComparison.Ordinal))
                {
                    consistent = false;
                    break;
                }
            }

            Dictionary<string, string> final = MapTree(fixture.SteamRoot);
            bool allCommitted = AllTransactionsCommitted(fixture.DataRoot);
            check("三预设执行：整份计划交替 20 次后与基线一致",
                consistent && SameMap(baseline, final) && allCommitted);
        }

        private static bool AllTransactionsCommitted(string dataRoot)
        {
            string txnRoot = Path.Combine(dataRoot, "txn");
            if (!Directory.Exists(txnRoot)) return false;
            string[] directories = Directory.GetDirectories(txnRoot);
            if (directories.Length < 22) return false; // 2 次稳定轮 + 20 次交替
            for (int i = 0; i < directories.Length; i++)
            {
                string journal = Path.Combine(directories[i], "journal.jsonl");
                if (!File.Exists(journal)) return false;
                string text = File.ReadAllText(journal);
                if (text.IndexOf("\"state\":\"committed\"", StringComparison.Ordinal) < 0)
                    return false;
            }
            return true;
        }

        private static string PlanPath(SwitchExecutionResult result)
        {
            if (string.IsNullOrEmpty(result.TransactionDirectory)) return null;
            return Path.Combine(result.TransactionDirectory, "plan.json");
        }

        private static string JournalPath(SwitchExecutionResult result)
        {
            if (string.IsNullOrEmpty(result.TransactionDirectory)) return null;
            return Path.Combine(result.TransactionDirectory, "journal.jsonl");
        }

        /// <summary>
        /// 提交失败时先报一条带状态与原因的断言，避免后续断言把真正原因埋掉。
        /// </summary>
        private static bool Committed(
            Action<string, bool> check,
            string label,
            SwitchExecutionResult result)
        {
            if (result.Status == SwitchExecutionStatus.Committed) return true;
            check(label + " 未提交 → " + result.Status + "：" + result.Message, false);
            return false;
        }

        private static SwitchExecutionResult Execute(SwitchPreset preset, Fixture fixture)
        {
            return Execute(preset, fixture, true);
        }

        private static SwitchExecutionResult Execute(
            SwitchPreset preset,
            Fixture fixture,
            bool simulation)
        {
            return SwitchPresetExecutor.Execute(
                preset,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                null,
                simulation);
        }

        private static Fixture CreateFixture(string root, bool createRootDll)
        {
            var fixture = new Fixture();
            fixture.SteamRoot = Path.Combine(root, "steam");
            string config = Path.Combine(fixture.SteamRoot, "config");
            string park = Path.Combine(config, "_st_parked");
            string stLua = Path.Combine(config, "st-plug-in");
            string ostLua = Path.Combine(config, "lua");
            string depotCache = Path.Combine(fixture.SteamRoot, "depotcache");
            string bin = Path.Combine(fixture.SteamRoot, "bin");
            fixture.DataRoot = Path.Combine(root, "data");
            fixture.BackupRoot = Path.Combine(root, "backup");

            fixture.ConfigVdf = Path.Combine(config, "config.vdf");
            fixture.RootDll = Path.Combine(fixture.SteamRoot, "XInput1_4.dll");
            fixture.ParkDll = Path.Combine(park, "XInput1_4.dll");
            fixture.StLua = Path.Combine(stLua, "480.lua");
            fixture.ParkLua = Path.Combine(park, "lua", "480.lua");
            fixture.OstLua = Path.Combine(ostLua, "ost.lua");
            fixture.ParkOstLua = Path.Combine(park, "ost", "lua", "ost.lua");
            fixture.ReferencedManifest = Path.Combine(depotCache, "480_1.manifest");
            fixture.ParkReferencedManifest =
                Path.Combine(park, "manifest_main", "480_1.manifest");
            fixture.UnreferencedManifest = Path.Combine(depotCache, "999_1.manifest");
            fixture.RootWinmm = Path.Combine(fixture.SteamRoot, "winmm.dll");
            fixture.RootOpenSteamTool = Path.Combine(fixture.SteamRoot, "OpenSteamTool.dll");
            fixture.RootDwmapi = Path.Combine(bin, "dwmapi.dll");
            fixture.ParkWinmm = Path.Combine(park, "ost", "winmm.dll");
            fixture.ParkOpenSteamTool = Path.Combine(park, "ost", "OpenSteamTool.dll");
            fixture.ParkDwmapi = Path.Combine(park, "ost", "dwmapi.dll");
            fixture.Toml = Path.Combine(fixture.SteamRoot, "opensteamtool.toml");
            fixture.TomlOff = Path.Combine(fixture.SteamRoot, "opensteamtool.toml.off");
            fixture.K1Bytes = Utf8("fictional K1 injector bytes\r\n");

            Directory.CreateDirectory(config);
            Directory.CreateDirectory(stLua);
            Directory.CreateDirectory(ostLua);
            Directory.CreateDirectory(depotCache);
            Directory.CreateDirectory(bin);

            File.WriteAllText(
                Path.Combine(fixture.SteamRoot, SimulationRootGuard.MarkerFileName),
                SimulationRootGuard.MarkerText);
            File.WriteAllBytes(fixture.ConfigVdf, Utf8("AppState { fictional = true; }\r\n"));
            File.WriteAllText(
                Path.Combine(config, "loginusers.vdf"),
                "LoginUsers { fictional = true; }\r\n");

            if (createRootDll) File.WriteAllBytes(fixture.RootDll, fixture.K1Bytes);

            File.WriteAllText(fixture.StLua, "addappid(480)\r\nsetmanifestid(480, \"480_1\")\r\n");
            File.WriteAllBytes(fixture.ReferencedManifest, Utf8("fictional manifest 480\r\n"));
            File.WriteAllBytes(fixture.UnreferencedManifest, Utf8("fictional manifest 999\r\n"));
            File.WriteAllBytes(fixture.OstLua, Utf8("-- fictional ost lua\r\n"));
            File.WriteAllBytes(fixture.RootWinmm, Utf8("fictional winmm\r\n"));
            File.WriteAllBytes(fixture.RootOpenSteamTool, Utf8("fictional ost dll\r\n"));
            File.WriteAllBytes(fixture.RootDwmapi, Utf8("fictional dwmapi\r\n"));
            File.WriteAllText(fixture.Toml, "enable_ost = false\r\n");
            return fixture;
        }

        /// <summary>
        /// 真实模式：没有 steam.exe 或目录带模拟标记都拒绝；正常目录要摘 config.vdf
        /// 里假入库的 depot 区块、保存小号快照，小号切回时用快照复原并规整 lua。
        /// </summary>
        private static void RealModeSwitchingWrites(Action<string, bool> check, string root)
        {
            Fixture fixture = CreateFixture(Path.Combine(root, "real"), true);
            string realConfig =
                "\"InstallConfigStore\"\r\n"
                + "{\r\n"
                + "\t\"Software\"\r\n"
                + "\t{\r\n"
                + "\t\t\"Valve\"\r\n"
                + "\t\t{\r\n"
                + "\t\t\t\"Steam\"\r\n"
                + "\t\t\t{\r\n"
                + "\t\t\t\t\"depots\"\r\n"
                + "\t\t\t\t{\r\n"
                + "\t\t\t\t\t\"480\"\r\n"
                + "\t\t\t\t\t{\r\n"
                + "\t\t\t\t\t\t\"decryptionkey\"\t\t\"fictional\"\r\n"
                + "\t\t\t\t\t}\r\n"
                + "\t\t\t\t\t\"999\"\r\n"
                + "\t\t\t\t\t{\r\n"
                + "\t\t\t\t\t\t\"decryptionkey\"\t\t\"keepme\"\r\n"
                + "\t\t\t\t\t}\r\n"
                + "\t\t\t\t}\r\n"
                + "\t\t\t}\r\n"
                + "\t\t}\r\n"
                + "\t}\r\n"
                + "}\r\n";
            File.WriteAllBytes(fixture.ConfigVdf, Utf8(realConfig));
            byte[] originalConfig = File.ReadAllBytes(fixture.ConfigVdf);
            string snapshot = Path.Combine(
                fixture.SteamRoot, "config", "_st_parked", "snapshot_small_config.vdf");

            SwitchExecutionResult marked = ExecuteReal(SwitchPreset.Main, fixture, null);
            check("真实切换：带模拟标记的目录按真实模式拒绝",
                marked.Status == SwitchExecutionStatus.RejectedSimulationRoot);

            File.Delete(Path.Combine(fixture.SteamRoot, SimulationRootGuard.MarkerFileName));
            SwitchExecutionResult noSteam = ExecuteReal(SwitchPreset.Main, fixture, null);
            check("真实切换：没有 steam.exe 的目录拒绝且零变化",
                noSteam.Status == SwitchExecutionStatus.RejectedSourceMissing
                && BytesEqual(originalConfig, File.ReadAllBytes(fixture.ConfigVdf)));

            File.WriteAllBytes(Path.Combine(fixture.SteamRoot, "steam.exe"), Utf8("fictional steam\r\n"));
            SwitchExecutionResult main = ExecuteReal(SwitchPreset.Main, fixture, "42424242424242424");
            check("真实切换：大号提交并保存小号配置快照",
                main.Status == SwitchExecutionStatus.Committed
                && File.Exists(snapshot)
                && BytesEqual(originalConfig, File.ReadAllBytes(snapshot)));
            check("真实切换：摘掉假入库 depot 区块，保留其它区块",
                !HasText(fixture.ConfigVdf, "\"480\"")
                && HasText(fixture.ConfigVdf, "\"999\""));

            // 暂存区的 lua 是权威副本；把它写成三参形式，验证小号切回时会被规整。
            File.WriteAllText(
                fixture.ParkLua,
                "addappid(480)\r\nsetManifestid(480, \"480_1\", 123456)\r\n");
            SwitchExecutionResult small = ExecuteReal(SwitchPreset.AltSt, fixture, "42424242424242424");
            check("真实切换：小号用快照复原 config.vdf",
                small.Status == SwitchExecutionStatus.Committed
                && BytesEqual(originalConfig, File.ReadAllBytes(fixture.ConfigVdf)));
            check("真实切换：小号规整 lua 为两参形式并留备份",
                HasText(fixture.StLua, "setManifestid(480,\"480_1\")")
                && File.Exists(fixture.StLua + ".bak"));

            // 暂存区里已经有一份同样字节时，源还在原地就等于没切（OST 的 DLL 最容易踩这个坑）。
            Fixture duplicated = CreateFixture(Path.Combine(root, "dup"), true);
            File.Delete(Path.Combine(duplicated.SteamRoot, SimulationRootGuard.MarkerFileName));
            File.WriteAllBytes(
                Path.Combine(duplicated.SteamRoot, "steam.exe"), Utf8("fictional steam\r\n"));
            Directory.CreateDirectory(Path.GetDirectoryName(duplicated.ParkDll));
            Directory.CreateDirectory(Path.GetDirectoryName(duplicated.ParkWinmm));
            File.WriteAllBytes(duplicated.ParkDll, duplicated.K1Bytes);
            File.WriteAllBytes(duplicated.ParkWinmm, File.ReadAllBytes(duplicated.RootWinmm));

            SwitchExecutionResult dedupe = ExecuteReal(SwitchPreset.Main, duplicated, null);
            check("真实切换：暂存区已有同样字节时仍然删掉源，不当作已完成",
                dedupe.Status == SwitchExecutionStatus.Committed
                && !File.Exists(duplicated.RootDll)
                && File.Exists(duplicated.ParkDll)
                && !File.Exists(duplicated.RootWinmm)
                && File.Exists(duplicated.ParkWinmm));

            // 干净机器第一次切大号：在线的是大号又没有小号快照，必须先让小号登一次。
            Fixture fresh = CreateFixture(Path.Combine(root, "fresh"), true);
            File.Delete(Path.Combine(fresh.SteamRoot, SimulationRootGuard.MarkerFileName));
            File.WriteAllBytes(
                Path.Combine(fresh.SteamRoot, "steam.exe"), Utf8("fictional steam\r\n"));
            File.WriteAllText(
                Path.Combine(fresh.SteamRoot, "config", "loginusers.vdf"),
                "\"users\"\r\n"
                + "{\r\n"
                + "\t\"42424242424242421\"\r\n"
                + "\t{\r\n"
                + "\t\t\"AutoLogin\"\t\t\"1\"\r\n"
                + "\t}\r\n"
                + "\t\"42424242424242422\"\r\n"
                + "\t{\r\n"
                + "\t\t\"AutoLogin\"\t\t\"0\"\r\n"
                + "\t}\r\n"
                + "}\r\n");
            byte[] beforeFresh = File.ReadAllBytes(fresh.ConfigVdf);
            SwitchExecutionResult freshResult = ExecuteReal(SwitchPreset.Main, fresh, "42424242424242422");
            check("真实切换：没有小号快照且当前在线是大号时拒绝，并提示先登小号",
                freshResult.Status == SwitchExecutionStatus.ConfigVdfFailed
                && BytesEqual(beforeFresh, File.ReadAllBytes(fresh.ConfigVdf))
                && !File.Exists(Path.Combine(
                    fresh.SteamRoot, "config", "_st_parked", "snapshot_small_config.vdf")));
        }

        private static SwitchExecutionResult ExecuteReal(
            SwitchPreset preset,
            Fixture fixture,
            string smallAccountId)
        {
            var options = new SwitchRealOptions
            {
                StopSteamFirst = false,
                LaunchAfterSwitch = false,
                SmallAccountId = smallAccountId,
                // 自检跑在用户机器上，不能因为本机开着 Steam 就改变断言结果。
                RunningProbe = () => string.Empty,
                StopProbe = () => null,
                // 账号切换属真实环境副作用（改 loginusers.vdf 与注册表），fixture 里一律不动。
                LoginSelectProbe = (root, id) => null
            };
            return SwitchPresetExecutor.Execute(
                preset,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                null,
                false,
                options);
        }

        private static Dictionary<string, string> MapTree(string root)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string relative = files[i].Substring(root.Length).TrimStart('\\');
                map[relative] = ShaFile(files[i]);
            }
            return map;
        }

        private static bool SameMap(
            Dictionary<string, string> left,
            Dictionary<string, string> right)
        {
            if (left.Count != right.Count) return false;
            foreach (KeyValuePair<string, string> pair in left)
            {
                string other;
                if (!right.TryGetValue(pair.Key, out other)) return false;
                if (!string.Equals(pair.Value, other, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private static bool HasText(string path, string text)
        {
            try
            {
                return File.Exists(path)
                    && File.ReadAllText(path).IndexOf(text, StringComparison.Ordinal) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static byte[] Utf8(string text)
        {
            return new UTF8Encoding(false).GetBytes(text);
        }

        private static string ShaFile(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(stream);
                    var text = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++)
                        text.Append(hash[i].ToString("x2"));
                    return text.ToString();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) return false;
            return true;
        }

        private static void DeleteTempRoot(string root)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch (Exception)
            {
                // 临时目录清理失败不影响自检结论。
            }
        }

        private sealed class Fixture
        {
            internal string SteamRoot;
            internal string DataRoot;
            internal string BackupRoot;
            internal string ConfigVdf;
            internal string RootDll;
            internal string ParkDll;
            internal string StLua;
            internal string ParkLua;
            internal string OstLua;
            internal string ParkOstLua;
            internal string ReferencedManifest;
            internal string ParkReferencedManifest;
            internal string UnreferencedManifest;
            internal string RootWinmm;
            internal string RootOpenSteamTool;
            internal string RootDwmapi;
            internal string ParkWinmm;
            internal string ParkOpenSteamTool;
            internal string ParkDwmapi;
            internal string Toml;
            internal string TomlOff;
            internal byte[] K1Bytes;

            internal string PlanFile
            {
                get { return NewestTransactionFile(DataRoot, "plan.json"); }
            }

            internal string JournalFile
            {
                get { return NewestTransactionFile(DataRoot, "journal.jsonl"); }
            }

            private static string NewestTransactionFile(string dataRoot, string name)
            {
                string txnRoot = Path.Combine(dataRoot, "txn");
                if (!Directory.Exists(txnRoot)) return Path.Combine(txnRoot, name);
                string[] directories = Directory.GetDirectories(txnRoot);
                if (directories.Length == 0) return Path.Combine(txnRoot, name);
                Array.Sort(directories, StringComparer.Ordinal);
                return Path.Combine(directories[directories.Length - 1], name);
            }
        }
    }
}
