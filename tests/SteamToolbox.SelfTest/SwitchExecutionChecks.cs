using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Switching;
using SteamToolbox.Core.Write;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 受限切换执行器自检。全部在 %TEMP% 下唯一虚构目录中构造；
    /// 不使用真实 Steam 目录，不启动进程，不触碰仓库内运行数据。
    /// </summary>
    internal static class SwitchExecutionChecks
    {
        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-switch-exec-" + Guid.NewGuid().ToString("N"));
            try
            {
                RunCore((name, passed) => check(name, passed, null), root);
            }
            catch (Exception ex)
            {
                check("切换执行自检未处理异常", false, ex.GetType().Name);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        private static void RunCore(
            Action<string, bool> check,
            string root)
        {
            MainAndAltStRoundTrip(check, root);
            AlternatingK1TwentyTimes(check, root);
            Rejections(check, root);
            SnapshotFailure(check, root);
            PublicApiOnlyAllowsSimulation(check);
        }

        private static void AlternatingK1TwentyTimes(
            Action<string, bool> check,
            string root)
        {
            Scenario fixture = CreateScenario(
                Path.Combine(root, "twenty-k1-moves"), true, false);
            byte[] configBefore = File.ReadAllBytes(fixture.ConfigVdf);
            byte[] loginBefore = File.ReadAllBytes(fixture.LoginVdf);
            bool consistent = true;

            for (int i = 0; i < 20; i++)
            {
                bool moveToPark = i % 2 == 0;
                SwitchExecutionResult result = SwitchExecutionService.Execute(
                    moveToPark ? SwitchPreset.Main : SwitchPreset.AltSt,
                    fixture.SteamRoot,
                    fixture.DataRoot,
                    fixture.BackupRoot,
                    true);
                string present = moveToPark ? fixture.ParkDll : fixture.RootDll;
                string absent = moveToPark ? fixture.RootDll : fixture.ParkDll;
                if (result.Status != SwitchExecutionStatus.Committed
                    || string.IsNullOrEmpty(result.SnapshotId)
                    || !VerifySnapshot(fixture.BackupRoot, result.SnapshotId)
                    || !File.Exists(present)
                    || File.Exists(absent)
                    || !BytesEqual(File.ReadAllBytes(present), fixture.K1Bytes)
                    || !BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), configBefore)
                    || !BytesEqual(File.ReadAllBytes(fixture.LoginVdf), loginBefore))
                {
                    consistent = false;
                    break;
                }
            }

            check("切换执行：模拟 K1 往返 20 次无漂移且每次快照可校验",
                consistent && File.Exists(fixture.RootDll)
                && !File.Exists(fixture.ParkDll));
        }

        private static void MainAndAltStRoundTrip(
            Action<string, bool> check,
            string root)
        {
            Scenario fixture = CreateScenario(
                Path.Combine(root, "round-trip"), true, false);
            byte[] configBefore = File.ReadAllBytes(fixture.ConfigVdf);
            byte[] loginBefore = File.ReadAllBytes(fixture.LoginVdf);

            SwitchExecutionResult main = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                true);

            check("切换执行：大号成功提交 K1 移出",
                main.Status == SwitchExecutionStatus.Committed
                && main.Succeeded);
            check("切换执行：大号把根目录 DLL 移入暂存区",
                !File.Exists(fixture.RootDll)
                && File.Exists(fixture.ParkDll)
                && BytesEqual(File.ReadAllBytes(fixture.ParkDll), fixture.K1Bytes));
            check("切换执行：大号返回可 VerifyAt 的目录级快照",
                !string.IsNullOrEmpty(main.SnapshotId)
                && VerifySnapshot(fixture.BackupRoot, main.SnapshotId));
            check("切换执行：快照创建不改变 config 原文件",
                BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), configBefore)
                && BytesEqual(File.ReadAllBytes(fixture.LoginVdf), loginBefore));
            check("切换执行：事务目录含 plan/journal/checksums",
                main.TransactionDirectory != null
                && Directory.Exists(main.TransactionDirectory)
                && File.Exists(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.PlanFileName))
                && File.Exists(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.JournalFileName))
                && File.Exists(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.ChecksumsFileName)));

            string journalPath = Path.Combine(
                main.TransactionDirectory,
                SwitchExecutionService.JournalFileName);
            check("切换执行：journal 记录完整提交状态序列",
                HasText(journalPath, "\"state\":\"planned\"")
                && HasText(journalPath, "\"state\":\"snapshotting\"")
                && HasText(journalPath, "\"state\":\"applying\"")
                && HasText(journalPath, "\"state\":\"verifying\"")
                && HasText(journalPath, "\"state\":\"committed\""));
            check("切换执行：journal 状态顺序不可倒置",
                StatesInOrder(journalPath));
            check("切换执行：journal 记录移动前后哈希",
                HasText(journalPath, "\"sourceBeforeSha256\"")
                && HasText(journalPath, "\"targetAfterSha256\""));
            check("切换执行：K1 原字节独立保全",
                File.Exists(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.PreservedFileName))
                && BytesEqual(
                    File.ReadAllBytes(Path.Combine(
                        main.TransactionDirectory,
                        SwitchExecutionService.PreservedFileName)),
                    fixture.K1Bytes));
            check("切换执行：plan 保存具体路径而 oplog 不保存",
                HasText(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.PlanFileName),
                    "\"sourcePath\"")
                && HasText(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.PlanFileName),
                    "\"targetPath\"")
                && HasText(Path.Combine(
                    main.TransactionDirectory,
                    SwitchExecutionService.PlanFileName),
                    SwitchExecutionService.InjectorFileName)
                && !OplogContains(
                    Path.Combine(fixture.DataRoot, "logs", "oplog.jsonl"),
                    fixture.SteamRoot)
                && !OplogContains(
                    Path.Combine(fixture.DataRoot, "logs", "oplog.jsonl"),
                    fixture.DataRoot)
                && !OplogContains(
                    Path.Combine(fixture.DataRoot, "logs", "oplog.jsonl"),
                    fixture.BackupRoot));
            check("切换执行：checksums 可重算",
                ChecksumsMatch(
                    main.TransactionDirectory,
                    SwitchExecutionService.PlanFileName,
                    SwitchExecutionService.JournalFileName,
                    SwitchExecutionService.ChecksumsFileName));

            SwitchExecutionResult repeatMain = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                true);
            check("切换执行：重复大号因源缺失明确阻断且目标不变",
                repeatMain.Status == SwitchExecutionStatus.RejectedSourceMissing
                && !File.Exists(fixture.RootDll)
                && BytesEqual(File.ReadAllBytes(fixture.ParkDll), fixture.K1Bytes));

            SwitchExecutionResult altSt = SwitchExecutionService.Execute(
                SwitchPreset.AltSt,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                true);
            check("切换执行：小号-ST 成功把暂存 DLL 移回根目录",
                altSt.Status == SwitchExecutionStatus.Committed
                && File.Exists(fixture.RootDll)
                && !File.Exists(fixture.ParkDll)
                && BytesEqual(File.ReadAllBytes(fixture.RootDll), fixture.K1Bytes));
            check("切换执行：小号-ST 也生成可验证快照",
                !string.IsNullOrEmpty(altSt.SnapshotId)
                && VerifySnapshot(fixture.BackupRoot, altSt.SnapshotId));
            check("切换执行：小号-ST 不改变 config 原文件",
                BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), configBefore)
                && BytesEqual(File.ReadAllBytes(fixture.LoginVdf), loginBefore));

            SwitchExecutionResult repeatAltSt = SwitchExecutionService.Execute(
                SwitchPreset.AltSt,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                true);
            check("切换执行：重复小号-ST 因源缺失明确阻断",
                repeatAltSt.Status == SwitchExecutionStatus.RejectedSourceMissing
                && File.Exists(fixture.RootDll)
                && !File.Exists(fixture.ParkDll));
        }

        private static void Rejections(
            Action<string, bool> check,
            string root)
        {
            Scenario unmarked = CreateScenario(
                Path.Combine(root, "unmarked"), true, false);
            File.Delete(Path.Combine(
                unmarked.SteamRoot, SimulationRootGuard.MarkerFileName));
            SwitchExecutionResult unmarkedResult = SwitchExecutionService.Execute(
                SwitchPreset.Main, unmarked.SteamRoot,
                unmarked.DataRoot, unmarked.BackupRoot, true);
            check("切换执行：无模拟标记时拒绝且 K1 不移动",
                unmarkedResult.Status == SwitchExecutionStatus.RejectedSimulationRoot
                && File.Exists(unmarked.RootDll)
                && !File.Exists(unmarked.ParkDll));

            Scenario looksReal = CreateScenario(
                Path.Combine(root, "steam-exe-present"), true, false);
            File.WriteAllText(Path.Combine(looksReal.SteamRoot, "steam.exe"), "fictional");
            SwitchExecutionResult looksRealResult = SwitchExecutionService.Execute(
                SwitchPreset.Main, looksReal.SteamRoot,
                looksReal.DataRoot, looksReal.BackupRoot, true);
            check("切换执行：出现 steam.exe 时即使有标记也拒绝",
                looksRealResult.Status == SwitchExecutionStatus.RejectedSimulationRoot
                && File.Exists(looksReal.RootDll)
                && !File.Exists(looksReal.ParkDll));

            Scenario targetExists = CreateScenario(
                Path.Combine(root, "target-exists"), true, true);
            byte[] rootBefore = File.ReadAllBytes(targetExists.RootDll);
            byte[] parkBefore = File.ReadAllBytes(targetExists.ParkDll);
            SwitchExecutionResult blocked = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                targetExists.SteamRoot,
                targetExists.DataRoot,
                targetExists.BackupRoot,
                true);
            check("切换执行：目标已存在时拒绝且两侧文件不变",
                blocked.Status == SwitchExecutionStatus.RejectedTargetExists
                && BytesEqual(File.ReadAllBytes(targetExists.RootDll), rootBefore)
                && BytesEqual(File.ReadAllBytes(targetExists.ParkDll), parkBefore)
                && blocked.TransactionDirectory == null);

            Scenario sourceMissing = CreateScenario(
                Path.Combine(root, "source-missing"), false, false);
            SwitchExecutionResult missing = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                sourceMissing.SteamRoot,
                sourceMissing.DataRoot,
                sourceMissing.BackupRoot,
                true);
            check("切换执行：源缺失时拒绝且不创建目标",
                missing.Status == SwitchExecutionStatus.RejectedSourceMissing
                && !File.Exists(sourceMissing.RootDll)
                && !File.Exists(sourceMissing.ParkDll));

            Scenario locked = CreateScenario(
                Path.Combine(root, "locked"), true, false);
            SwitchExecutionResult inUse;
            using (var stream = new FileStream(
                locked.RootDll,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None))
            {
                inUse = SwitchExecutionService.Execute(
                    SwitchPreset.Main,
                    locked.SteamRoot,
                    locked.DataRoot,
                    locked.BackupRoot,
                    true);
            }
            check("切换执行：源被占用时拒绝且目标不变",
                inUse.Status == SwitchExecutionStatus.RejectedSourceInUse
                && BytesEqual(File.ReadAllBytes(locked.RootDll), locked.K1Bytes)
                && !File.Exists(locked.ParkDll));

            Scenario realMode = CreateScenario(
                Path.Combine(root, "real-mode"), true, false);
            SwitchExecutionResult real = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                realMode.SteamRoot,
                realMode.DataRoot,
                realMode.BackupRoot,
                false);
            check("切换执行：simulation=false 在写入前明确拒绝",
                real.Status == SwitchExecutionStatus.RejectedRealMode
                && real.TransactionDirectory == null
                && File.Exists(realMode.RootDll)
                && !File.Exists(realMode.ParkDll));

            Scenario ost = CreateScenario(
                Path.Combine(root, "alt-ost"), true, false);
            SwitchExecutionResult unsupported = SwitchExecutionService.Execute(
                SwitchPreset.AltOst,
                ost.SteamRoot,
                ost.DataRoot,
                ost.BackupRoot,
                true);
            check("切换执行：小号-OST 明确 Unsupported",
                unsupported.Status == SwitchExecutionStatus.UnsupportedPreset
                && File.Exists(ost.RootDll)
                && !File.Exists(ost.ParkDll));

            Scenario overlap = CreateScenario(
                Path.Combine(root, "overlap"), true, false);
            SwitchExecutionResult overlapResult = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                overlap.SteamRoot,
                Path.Combine(overlap.SteamRoot, "data"),
                overlap.BackupRoot,
                true);
            check("切换执行：数据根位于 Steam 根内时拒绝",
                overlapResult.Status == SwitchExecutionStatus.RejectedPathOverlap
                && File.Exists(overlap.RootDll)
                && !File.Exists(overlap.ParkDll));
        }

        private static void SnapshotFailure(
            Action<string, bool> check,
            string root)
        {
            Scenario fixture = CreateScenario(
                Path.Combine(root, "snapshot-failure"), true, false);
            byte[] configBefore = File.ReadAllBytes(fixture.ConfigVdf);
            byte[] loginBefore = File.ReadAllBytes(fixture.LoginVdf);
            // 让备份根成为普通文件，目录级快照无法安全创建。
            File.WriteAllText(fixture.BackupRoot, "not a directory");

            SwitchExecutionResult failed = SwitchExecutionService.Execute(
                SwitchPreset.Main,
                fixture.SteamRoot,
                fixture.DataRoot,
                fixture.BackupRoot,
                true);

            check("切换执行：快照失败时零移动",
                failed.Status == SwitchExecutionStatus.SnapshotFailed
                && File.Exists(fixture.RootDll)
                && !File.Exists(fixture.ParkDll)
                && BytesEqual(File.ReadAllBytes(fixture.RootDll), fixture.K1Bytes)
                && BytesEqual(File.ReadAllBytes(fixture.ConfigVdf), configBefore)
                && BytesEqual(File.ReadAllBytes(fixture.LoginVdf), loginBefore));
            check("切换执行：快照失败仍保留事务现场与原因",
                failed.TransactionDirectory != null
                && HasText(
                    Path.Combine(
                        failed.TransactionDirectory,
                        SwitchExecutionService.JournalFileName),
                    "\"state\":\"snapshot_failed\"")
                && HasText(
                    Path.Combine(fixture.DataRoot, "logs", "oplog.jsonl"),
                    "blocked_by_snapshot"));
        }

        private static void PublicApiOnlyAllowsSimulation(
            Action<string, bool> check)
        {
            int executeCount = 0;
            bool hasSimulationParameter = false;
            foreach (MethodInfo method in typeof(SwitchExecutionService)
                .GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name != "Execute") continue;
                executeCount++;
                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    if (parameter.ParameterType == typeof(bool)
                        && string.Equals(
                            parameter.Name,
                            "simulation",
                            StringComparison.Ordinal))
                    {
                        hasSimulationParameter = true;
                    }
                }
            }

            check("切换执行：公共入口只有一个且强制 simulation 参数",
                executeCount == 1 && hasSimulationParameter);
        }

        private static Scenario CreateScenario(
            string root,
            bool createRootDll,
            bool createParkedDll)
        {
            var fixture = new Scenario();
            fixture.SteamRoot = Path.Combine(root, "steam");
            fixture.ConfigDirectory = Path.Combine(
                fixture.SteamRoot, "config");
            fixture.ParkDirectory = Path.Combine(
                fixture.ConfigDirectory, "_st_parked");
            fixture.DataRoot = Path.Combine(root, "data");
            fixture.BackupRoot = Path.Combine(root, "backup");
            fixture.RootDll = Path.Combine(
                fixture.SteamRoot, "XInput1_4.dll");
            fixture.ParkDll = Path.Combine(
                fixture.ParkDirectory, "XInput1_4.dll");
            fixture.ConfigVdf = Path.Combine(
                fixture.ConfigDirectory, "config.vdf");
            fixture.LoginVdf = Path.Combine(
                fixture.ConfigDirectory, "loginusers.vdf");
            fixture.K1Bytes = Utf8("fictional K1 injector bytes\r\n");

            Directory.CreateDirectory(fixture.ConfigDirectory);
            File.WriteAllText(
                Path.Combine(fixture.SteamRoot, SimulationRootGuard.MarkerFileName),
                SimulationRootGuard.MarkerText);
            File.WriteAllBytes(
                fixture.ConfigVdf,
                Utf8("AppState { fictional = true; }\r\n"));
            File.WriteAllBytes(
                fixture.LoginVdf,
                Utf8("LoginUsers { fictional = true; }\r\n"));

            if (createParkedDll)
            {
                Directory.CreateDirectory(fixture.ParkDirectory);
                File.WriteAllBytes(
                    fixture.ParkDll,
                    Utf8("fictional parked K1 bytes\r\n"));
            }
            if (createRootDll)
            {
                File.WriteAllBytes(fixture.RootDll, fixture.K1Bytes);
            }
            return fixture;
        }

        private static bool VerifySnapshot(
            string backupRoot,
            string snapshotId)
        {
            try
            {
                ConfigDirectorySnapshotRef reference =
                    ConfigDirectorySnapshotStore.VerifyAt(
                        backupRoot, snapshotId);
                return reference != null
                    && string.Equals(
                        reference.SnapshotId,
                        snapshotId,
                        StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasText(string path, string text)
        {
            try
            {
                return File.Exists(path)
                    && File.ReadAllText(path, Encoding.UTF8)
                        .IndexOf(text, StringComparison.Ordinal) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool StatesInOrder(string path)
        {
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                int planned = text.IndexOf(
                    "\"state\":\"planned\"", StringComparison.Ordinal);
                int snapshotting = text.IndexOf(
                    "\"state\":\"snapshotting\"", StringComparison.Ordinal);
                int applying = text.IndexOf(
                    "\"state\":\"applying\"", StringComparison.Ordinal);
                int verifying = text.IndexOf(
                    "\"state\":\"verifying\"", StringComparison.Ordinal);
                int committed = text.IndexOf(
                    "\"state\":\"committed\"", StringComparison.Ordinal);
                return planned >= 0
                    && planned < snapshotting
                    && snapshotting < applying
                    && applying < verifying
                    && verifying < committed;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool OplogContains(string path, string text)
        {
            try
            {
                return File.Exists(path)
                    && File.ReadAllText(path, Encoding.UTF8)
                        .IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool ChecksumsMatch(
            string directory,
            string planName,
            string journalName,
            string checksumName)
        {
            try
            {
                string checksums = File.ReadAllText(
                    Path.Combine(directory, checksumName), Encoding.UTF8);
                return checksums.IndexOf(
                        planName + " " + ShaFile(
                            Path.Combine(directory, planName)),
                        StringComparison.Ordinal) >= 0
                    && checksums.IndexOf(
                        journalName + " " + ShaFile(
                            Path.Combine(directory, journalName)),
                        StringComparison.Ordinal) >= 0;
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
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return Hex(sha.ComputeHash(stream));
            }
        }

        private static string Hex(byte[] hash)
        {
            var text = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                text.Append(hash[i].ToString("x2"));
            return text.ToString();
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) return false;
            return true;
        }

        private static void DeleteTempRoot(string root)
        {
            try
            {
                string full = Path.GetFullPath(root);
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith(
                        "SteamToolbox-switch-exec-",
                        StringComparison.Ordinal))
                {
                    return;
                }
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception)
            {
            }
        }

        private sealed class Scenario
        {
            public string SteamRoot;
            public string ConfigDirectory;
            public string ParkDirectory;
            public string DataRoot;
            public string BackupRoot;
            public string RootDll;
            public string ParkDll;
            public string ConfigVdf;
            public string LoginVdf;
            public byte[] K1Bytes;
        }
    }
}
