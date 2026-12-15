using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Write;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 恢复事务核心自检。全部在 %TEMP% 下的唯一虚构目录中构造；
    /// 不使用真实 Steam 目录，不启动进程，不触碰仓库内运行数据。
    /// </summary>
    internal static class RestoreChecks
    {
        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-restore-" + Guid.NewGuid().ToString("N"));
            try
            {
                RunCore((name, passed) => check(name, passed, null), root);
            }
            catch (Exception ex)
            {
                check("恢复事务自检未处理异常", false, ex.GetType().Name);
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
            string steamRoot = Path.Combine(root, "steam");
            string configDirectory = Path.Combine(steamRoot, "config");
            string backupRoot = Path.Combine(root, "backup");
            string dataRoot = Path.Combine(root, "data");
            string configPath = Path.Combine(configDirectory, BackupStore.ConfigFileName);
            string loginPath = Path.Combine(configDirectory, BackupStore.LoginUsersFileName);

            Directory.CreateDirectory(configDirectory);
            File.WriteAllText(
                Path.Combine(steamRoot, SimulationRootGuard.MarkerFileName),
                SimulationRootGuard.MarkerText);

            byte[] configOriginal = Utf8(ValidConfig("original"));
            byte[] configPreRestore = Utf8(ValidConfig("pre-restore"));
            byte[] loginOriginal = Utf8(ValidLogin("login-original"));
            byte[] loginPreRestore = Utf8(ValidLogin("login-pre-restore"));

            File.WriteAllBytes(configPath, configOriginal);
            File.WriteAllBytes(loginPath, loginOriginal);

            BackupRef configRef = BackupStore.Take(
                steamRoot, backupRoot, BackupStore.ConfigFileName);
            BackupRef loginRef = BackupStore.Take(
                steamRoot, backupRoot, BackupStore.LoginUsersFileName);

            check("恢复自检：虚构 BackupRef 已签发",
                configRef != null && loginRef != null);

            File.WriteAllBytes(configPath, configPreRestore);

            byte[] configBeforeRejected = File.ReadAllBytes(configPath);
            byte[] loginBeforeRejected = File.ReadAllBytes(loginPath);
            bool dataRootExisted = Directory.Exists(dataRoot);
            int backupFileCount = CountFiles(backupRoot);

            RestoreResult realMode = RestoreService.Restore(
                configRef, steamRoot, dataRoot, false);
            check("恢复：simulation=false 在读取前拒绝且不改动目标/数据根/备份",
                realMode.Status == RestoreStatus.RejectedRealMode
                && !realMode.Succeeded
                && !realMode.SafeHalt
                && realMode.TransactionDirectory == null
                && BytesEqual(File.ReadAllBytes(configPath), configBeforeRejected)
                && BytesEqual(File.ReadAllBytes(loginPath), loginBeforeRejected)
                && Directory.Exists(dataRoot) == dataRootExisted
                && backupFileCount >= 0
                && CountFiles(backupRoot) == backupFileCount);

            RestoreResult nullRealMode = RestoreService.Restore(
                null, steamRoot, dataRoot, false);
            check("恢复：simulation=false 优先于空引用校验",
                nullRealMode.Status == RestoreStatus.RejectedRealMode);

            string markerPath = Path.Combine(
                steamRoot, SimulationRootGuard.MarkerFileName);
            File.Delete(markerPath);
            RestoreResult unmarked = RestoreService.Restore(
                configRef, steamRoot, dataRoot, true);
            check("恢复：模拟根无标记时拒绝且目标不变",
                unmarked.Status == RestoreStatus.RejectedSimulationRoot
                && BytesEqual(File.ReadAllBytes(configPath), configBeforeRejected));
            File.WriteAllText(markerPath, SimulationRootGuard.MarkerText);

            string fakeSteamExe = Path.Combine(steamRoot, "steam.exe");
            File.WriteAllText(fakeSteamExe, "fictional");
            RestoreResult looksReal = RestoreService.Restore(
                configRef, steamRoot, dataRoot, true);
            check("恢复：模拟根存在 steam.exe 时拒绝且目标不变",
                looksReal.Status == RestoreStatus.RejectedSimulationRoot
                && BytesEqual(File.ReadAllBytes(configPath), configBeforeRejected));
            File.Delete(fakeSteamExe);

            RestoreResult configResult = RestoreService.Restore(
                configRef, steamRoot, dataRoot, true);
            check("恢复：大号 config.vdf 成功且目标等于备份",
                configResult.Status == RestoreStatus.Restored
                && BytesEqual(File.ReadAllBytes(configPath), configOriginal));
            check("恢复：返回 pre-restore 快照且可 VerifyAt",
                !string.IsNullOrEmpty(configResult.PreRestoreSnapshotId)
                && VerifyAt(
                    backupRoot,
                    BackupStore.ConfigFileName,
                    configResult.PreRestoreSnapshotId,
                    configPreRestore));
            check("恢复：成功后 orig 原始内容留本地",
                !string.IsNullOrEmpty(configResult.OriginalPath)
                && File.Exists(configResult.OriginalPath)
                && BytesEqual(
                    File.ReadAllBytes(configResult.OriginalPath),
                    configPreRestore));

            File.WriteAllBytes(loginPath, loginPreRestore);
            RestoreResult loginResult = RestoreService.Restore(
                loginRef, steamRoot, dataRoot, true);
            check("恢复：loginusers.vdf 成功且目标等于备份",
                loginResult.Status == RestoreStatus.Restored
                && BytesEqual(File.ReadAllBytes(loginPath), loginOriginal));

            // 产品默认布局是 dataRoot/backups；它不能被误判为路径重叠。
            string defaultDataRoot = Path.Combine(root, "default-data");
            string defaultBackupRoot = Path.Combine(defaultDataRoot, "backups");
            BackupRef defaultRef = BackupStore.Take(
                steamRoot, defaultBackupRoot, BackupStore.ConfigFileName);
            File.WriteAllBytes(configPath, configPreRestore);
            RestoreResult defaultLayout = RestoreService.Restore(
                defaultRef, steamRoot, defaultDataRoot, true);
            check("恢复：默认数据根内的备份根可用",
                defaultLayout.Status == RestoreStatus.Restored
                && BytesEqual(File.ReadAllBytes(configPath), configOriginal));

            string blockedDataRoot = Path.Combine(root, "blocked-data");
            Directory.CreateDirectory(blockedDataRoot);
            File.WriteAllText(Path.Combine(blockedDataRoot, "txn"), "not-a-directory");
            RestoreResult txnFailed = RestoreService.Restore(
                loginRef, steamRoot, blockedDataRoot, true);
            check("恢复：事务目录不可写时拒绝且目标不变",
                txnFailed.Status == RestoreStatus.TxnRecordFailed
                && BytesEqual(File.ReadAllBytes(loginPath), loginOriginal));

            string configAfterRestore = Sha(configOriginal);
            RestoreResult locked = null;
            using (var targetLock = new FileStream(
                configPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = RestoreService.Restore(
                    configRef, steamRoot, dataRoot, true);
            }
            check("恢复：目标被占用时拒绝且目标不变",
                locked.Status == RestoreStatus.RejectedTargetInUse
                && BytesEqual(File.ReadAllBytes(configPath), configOriginal));

            RestoreResult overlap = RestoreService.Restore(
                configRef,
                steamRoot,
                Path.Combine(steamRoot, "data"),
                true);
            check("恢复：数据根位于 Steam 根内时拒绝且目标不变",
                overlap.Status == RestoreStatus.RejectedPathOverlap
                && Sha(File.ReadAllBytes(configPath)) == configAfterRestore);

            string movedConfig = configPath + ".moved";
            File.Move(configPath, movedConfig);
            RestoreResult missing = RestoreService.Restore(
                configRef, steamRoot, dataRoot, true);
            check("恢复：目标缺失时拒绝且不创建目标",
                missing.Status == RestoreStatus.RejectedTargetMissing
                && !File.Exists(configPath));
            File.Move(movedConfig, configPath);

            byte[] invalidVdf = Utf8("{ \"root\" \"value\"");
            File.WriteAllBytes(configPath, invalidVdf);
            BackupRef invalidRef = BackupStore.Take(
                steamRoot, backupRoot, BackupStore.ConfigFileName);
            File.WriteAllBytes(configPath, configOriginal);

            RestoreResult invalidResult = RestoreService.Restore(
                invalidRef, steamRoot, dataRoot, true);
            check("恢复：结果不是有效 VDF 时从 orig 回滚",
                invalidResult.Status == RestoreStatus.VerificationFailedRolledBack
                && BytesEqual(File.ReadAllBytes(configPath), configOriginal)
                && !File.Exists(invalidResult.OriginalPath));

            check("恢复：事务目录含 plan/journal/checksums",
                configResult.TransactionDirectory != null
                && Directory.Exists(configResult.TransactionDirectory)
                && File.Exists(Path.Combine(
                    configResult.TransactionDirectory,
                    RestoreService.PlanFileName))
                && File.Exists(Path.Combine(
                    configResult.TransactionDirectory,
                    RestoreService.JournalFileName))
                && File.Exists(Path.Combine(
                    configResult.TransactionDirectory,
                    RestoreService.ChecksumsFileName)));

            string journalPath = Path.Combine(
                configResult.TransactionDirectory, RestoreService.JournalFileName);
            check("恢复：journal 有 committed", HasText(journalPath, "\"state\":\"committed\""));
            check("恢复：journal 有 before 摘要", HasText(journalPath, "\"targetBeforeSha256\""));
            check("恢复：journal 有 after 摘要", HasText(journalPath, "\"targetAfterSha256\""));
            check("恢复：journal 有 staging 摘要", HasText(journalPath, "\"stagingSha256\""));

            check("恢复：checksums 可重算",
                ChecksumsMatch(
                    Path.Combine(
                        configResult.TransactionDirectory,
                        RestoreService.PlanFileName),
                    Path.Combine(
                        configResult.TransactionDirectory,
                        RestoreService.JournalFileName),
                    Path.Combine(
                        configResult.TransactionDirectory,
                        RestoreService.ChecksumsFileName)));

            string oplog = Path.Combine(dataRoot, "logs", "oplog.jsonl");
            string oplogText = File.Exists(oplog)
                ? File.ReadAllText(oplog, Encoding.UTF8)
                : string.Empty;
            check("恢复：普通 oplog 只写脱敏摘要",
                oplogText.IndexOf("restore", StringComparison.Ordinal) >= 0
                && oplogText.IndexOf("config.vdf", StringComparison.Ordinal) >= 0
                && oplogText.IndexOf(steamRoot, StringComparison.OrdinalIgnoreCase) < 0
                && oplogText.IndexOf(backupRoot, StringComparison.OrdinalIgnoreCase) < 0
                && oplogText.IndexOf(dataRoot, StringComparison.OrdinalIgnoreCase) < 0);

            Tamper(
                Path.Combine(
                    Path.Combine(backupRoot, BackupStore.ConfigFileName),
                    configRef.SnapshotId,
                    BackupStore.PayloadFileName));
            byte[] beforeTamperCheck = File.ReadAllBytes(configPath);
            RestoreResult tampered = RestoreService.Restore(
                configRef, steamRoot, dataRoot, true);
            check("恢复：payload 篡改被再次 Verify 拒绝且目标不变",
                tampered.Status == RestoreStatus.RejectedSource
                && BytesEqual(File.ReadAllBytes(configPath), beforeTamperCheck)
                && !tampered.SafeHalt);

            check("恢复：公共入口只接受 BackupRef 且强制 simulation 参数",
                OnlyBackupRefEntry());
        }

        private static bool VerifyAt(
            string backupRoot,
            string objectName,
            string snapshotId,
            byte[] expected)
        {
            try
            {
                BackupRef reference = BackupStore.VerifyAt(
                    backupRoot, objectName, snapshotId);
                return reference != null
                    && reference.PayloadBytes == expected.Length
                    && string.Equals(
                        reference.PayloadSha256,
                        Sha(expected),
                        StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool OnlyBackupRefEntry()
        {
            MethodInfo[] methods = typeof(RestoreService).GetMethods(
                BindingFlags.Public | BindingFlags.Static);
            bool found = false;
            foreach (MethodInfo method in methods)
            {
                if (method.Name != "Restore") continue;
                found = true;
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != 4
                    || parameters[0].ParameterType != typeof(BackupRef)
                    || parameters[1].ParameterType != typeof(string)
                    || parameters[2].ParameterType != typeof(string)
                    || parameters[3].ParameterType != typeof(bool)
                    || parameters[3].IsOptional
                    || !string.Equals(
                        parameters[3].Name,
                        "simulation",
                        StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return found;
        }

        private static int CountFiles(string root)
        {
            try
            {
                return Directory.Exists(root)
                    ? Directory.GetFiles(
                        root, "*", SearchOption.AllDirectories).Length
                    : 0;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static bool ChecksumsMatch(
            string planPath,
            string journalPath,
            string checksumsPath)
        {
            try
            {
                string text = File.ReadAllText(checksumsPath, Encoding.UTF8);
                return text.IndexOf(
                    RestoreService.PlanFileName + " " + ShaFile(planPath),
                    StringComparison.Ordinal) >= 0
                    && text.IndexOf(
                        RestoreService.JournalFileName + " " + ShaFile(journalPath),
                        StringComparison.Ordinal) >= 0;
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

        private static void Tamper(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            bytes[0] = (byte)(bytes[0] ^ 0xFF);
            File.WriteAllBytes(path, bytes);
        }

        private static string ValidConfig(string marker)
        {
            return "\"AppState\"\n{\n\t\"marker\" \"" + marker + "\"\n}\n";
        }

        private static string ValidLogin(string marker)
        {
            return "\"users\"\n{\n\t\"1001\"\n\t{\n\t\t\"AccountName\" \""
                + marker + "\"\n\t}\n}\n";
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

        private static string Sha(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return Hex(sha.ComputeHash(bytes));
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
                        "SteamToolbox-restore-",
                        StringComparison.Ordinal))
                {
                    return;
                }
                // 只递归删除本测试明确创建的唯一临时根；不触碰临时目录其他内容。
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception)
            {
            }
        }
    }
}
