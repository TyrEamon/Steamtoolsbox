using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using SteamToolbox.Core.Backup;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// BackupStore 自检：只使用仓库虚构 fixture 和系统临时备份根。
    /// 清理只删除本类明确创建的快照文件、空目录和临时重解析点，不递归删除。
    /// </summary>
    internal static class BackupStoreChecks
    {
        public static void Run()
        {
            string fixtures = FixtureRoot();
            string steamRoot = Path.Combine(fixtures, "c1c4-valid");
            string missingSteamRoot = Path.Combine(fixtures, "s3-backups");
            string backupRoot = NewTempName("SteamToolboxBackup-");
            string missingBackupRoot = NewTempName("SteamToolboxMissing-");
            string unreadableBackupRoot = NewTempName("SteamToolboxUnreadable-");
            string reparseBackupRoot = NewTempName("SteamToolboxReparse-");
            string reportRoot = NewTempName("SteamToolboxReport-");

            var refs = new List<BackupRef>();
            string reparseRoot = null;
            string reparseSteam = null;
            string reparseTarget = null;
            string junction = null;

            try
            {
                CheckNoPublicConstructor();
                CheckReportCannotBecomeReference(reportRoot);

                string configSource = Path.Combine(
                    steamRoot, "config", BackupStore.ConfigFileName);
                string loginSource = Path.Combine(
                    steamRoot, "config", BackupStore.LoginUsersFileName);
                byte[] configBytes = File.ReadAllBytes(configSource);
                byte[] loginBytes = File.ReadAllBytes(loginSource);
                string configSha = Sha256(configBytes);

                SortedDictionary<string, Program.FixtureEntry> before =
                    Program.CaptureFixtureTree(steamRoot);

                BackupRef configRef = BackupStore.Take(
                    steamRoot, backupRoot, BackupStore.ConfigFileName);
                refs.Add(configRef);
                BackupRef loginRef = BackupStore.Take(
                    steamRoot, backupRoot, BackupStore.LoginUsersFileName);
                refs.Add(loginRef);

                SortedDictionary<string, Program.FixtureEntry> after =
                    Program.CaptureFixtureTree(steamRoot);
                Program.Check(
                    "BackupStore 快照前后 fixture 不变",
                    Program.CompareFixtureSnapshots(before, after) == null);

                CheckPositive(
                    "config.vdf",
                    steamRoot,
                    backupRoot,
                    configRef,
                    configBytes,
                    configSha);
                CheckPositive(
                    "loginusers.vdf",
                    steamRoot,
                    backupRoot,
                    loginRef,
                    loginBytes,
                    Sha256(loginBytes));
                CheckSnapshotListing(
                    backupRoot,
                    missingBackupRoot,
                    configRef,
                    loginRef);
                CheckUnreadableBackupRoot();

                CheckPayloadTamper(configRef, backupRoot);
                CheckManifestTruncation(loginRef, backupRoot);

                string message;
                bool rejected = TakeFailsWith(
                    missingSteamRoot,
                    missingBackupRoot,
                    BackupStore.ConfigFileName,
                    BackupFailureKind.SourceMissing,
                    out message);
                Program.Check("源文件缺失被拒绝", rejected);
                Program.Check(
                    "源文件缺失失败信息不含绝对路径",
                    rejected && HasNoAbsolutePath(message, missingSteamRoot, missingBackupRoot));
                Program.Check(
                    "源文件缺失不产生备份目录",
                    !Directory.Exists(missingBackupRoot));

                rejected = false;
                message = null;
                using (var lockStream = new FileStream(
                    configSource,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.None))
                {
                    rejected = TakeFailsWith(
                        steamRoot,
                        unreadableBackupRoot,
                        BackupStore.ConfigFileName,
                        BackupFailureKind.SourceUnreadable,
                        out message);
                }
                Program.Check("锁定的源文件不可读被拒绝", rejected);
                Program.Check(
                    "源文件不可读失败信息不含绝对路径",
                    rejected && HasNoAbsolutePath(
                        message, steamRoot, unreadableBackupRoot));
                Program.Check(
                    "源文件不可读不产生备份目录",
                    !Directory.Exists(unreadableBackupRoot));

                rejected = TakeFailsWith(
                    steamRoot,
                    Path.Combine(steamRoot, "config"),
                    BackupStore.ConfigFileName,
                    BackupFailureKind.PathOverlap,
                    out message);
                Program.Check("Steam 根与备份根重叠被拒绝", rejected);

                rejected = TakeFailsWith(
                    "relative-steam-root",
                    backupRoot,
                    BackupStore.ConfigFileName,
                    BackupFailureKind.InvalidArgument,
                    out message);
                Program.Check("相对 Steam 根被拒绝", rejected);

                rejected = TakeFailsWith(
                    steamRoot,
                    "relative-backup-root",
                    BackupStore.ConfigFileName,
                    BackupFailureKind.InvalidArgument,
                    out message);
                Program.Check("相对备份根被拒绝", rejected);

                rejected = TakeFailsWith(
                    steamRoot,
                    backupRoot,
                    "..\\config.vdf",
                    BackupFailureKind.InvalidObject,
                    out message);
                Program.Check("非法对象名被拒绝", rejected);

                CreateReparseSource(
                    fixtures,
                    out reparseRoot,
                    out reparseSteam,
                    out reparseTarget,
                    out junction);

                if (junction != null)
                {
                    rejected = TakeFailsWith(
                        reparseSteam,
                        reparseBackupRoot,
                        BackupStore.ConfigFileName,
                        BackupFailureKind.ReparsePoint,
                        out message);
                    Program.Check("源路径重解析点被拒绝", rejected);
                    Program.Check(
                        "源路径重解析点不产生备份目录",
                        !Directory.Exists(reparseBackupRoot));
                }
                else
                {
                    Program.Check("临时源重解析点创建", false);
                }
            }
            catch (Exception ex)
            {
                Program.Check(
                    "BackupStore 自检未处理异常",
                    false,
                    ex.GetType().Name);
            }
            finally
            {
                CleanupSnapshots(backupRoot, refs);
                TryDeleteEmptyDirectory(missingBackupRoot);
                TryDeleteEmptyDirectory(unreadableBackupRoot);
                TryDeleteEmptyDirectory(reparseBackupRoot);
                TryDeleteFile(Path.Combine(reportRoot, "report.md"));
                TryDeleteEmptyDirectory(reportRoot);

                TryRemoveJunction(junction);
                if (reparseTarget != null)
                {
                    TryDeleteFile(Path.Combine(
                        reparseTarget, BackupStore.ConfigFileName));
                    TryDeleteEmptyDirectory(reparseTarget);
                }
                TryDeleteEmptyDirectory(reparseSteam);
                TryDeleteEmptyDirectory(reparseRoot);
            }
        }

        private static void CheckNoPublicConstructor()
        {
            ConstructorInfo[] constructors = typeof(BackupRef).GetConstructors(
                BindingFlags.Public | BindingFlags.Instance);
            Program.Check(
                "BackupRef 不能由任意路径公开构造",
                constructors.Length == 0);
        }

        private static void CheckReportCannotBecomeReference(string reportRoot)
        {
            Directory.CreateDirectory(reportRoot);
            File.WriteAllText(
                Path.Combine(reportRoot, "report.md"),
                "# fictional report\n",
                Encoding.UTF8);

            bool rejected = false;
            try
            {
                BackupStore.VerifyAt(
                    reportRoot,
                    BackupStore.ConfigFileName,
                    "20200101T000000000Z-aaaaaaaaaaaa");
            }
            catch (BackupException)
            {
                rejected = true;
            }
            catch (Exception)
            {
            }

            Program.Check("Markdown 报告不能被验证为备份", rejected);
            TryDeleteFile(Path.Combine(reportRoot, "report.md"));
            TryDeleteEmptyDirectory(reportRoot);
        }

        private static void CheckSnapshotListing(
            string backupRoot,
            string missingBackupRoot,
            BackupRef configRef,
            BackupRef loginRef)
        {
            if (configRef == null || loginRef == null) return;

            IList<string> configIds = BackupStore.ListSnapshots(
                backupRoot, BackupStore.ConfigFileName);
            IList<string> loginIds = BackupStore.ListSnapshots(
                backupRoot, BackupStore.LoginUsersFileName);
            Program.Check(
                "快照列表只含当前对象的 config.vdf",
                configIds.Contains(configRef.SnapshotId)
                && !configIds.Contains(loginRef.SnapshotId));
            Program.Check(
                "快照列表只含当前对象的 loginusers.vdf",
                loginIds.Contains(loginRef.SnapshotId)
                && !loginIds.Contains(configRef.SnapshotId));

            SnapshotListResult configListing = BackupStore.ListSnapshotsDetailed(
                backupRoot, BackupStore.ConfigFileName);
            Program.Check(
                "详细列举返回存在的备份根和有效 ID",
                configListing.RootState == BackupRootState.Present
                && configListing.SnapshotIds.Contains(configRef.SnapshotId)
                && !configListing.SnapshotIds.Contains(loginRef.SnapshotId));
            Program.Check(
                "正常快照不产生跳过候选",
                configListing.SkippedCandidates == 0);

            SnapshotListResult missingListing = BackupStore.ListSnapshotsDetailed(
                missingBackupRoot, BackupStore.ConfigFileName);
            Program.Check(
                "缺失备份根返回 Missing 状态",
                missingListing.RootState == BackupRootState.Missing
                && missingListing.SnapshotIds.Count == 0
                && missingListing.SkippedCandidates == 0);
            Program.Check(
                "缺失备份根仍返回空快照列表",
                BackupStore.ListSnapshots(
                    missingBackupRoot, BackupStore.ConfigFileName).Count == 0);

            string bogus = Path.Combine(
                backupRoot,
                BackupStore.ConfigFileName,
                "20200101T000000000Z-notaproduct");
            try
            {
                Directory.CreateDirectory(bogus);
                File.WriteAllText(
                    Path.Combine(bogus, "report.md"),
                    "# not a snapshot");
                IList<string> ids = BackupStore.ListSnapshots(
                    backupRoot, BackupStore.ConfigFileName);
                SnapshotListResult bogusListing = BackupStore.ListSnapshotsDetailed(
                    backupRoot, BackupStore.ConfigFileName);
                Program.Check(
                    "任意 Markdown 目录不列入快照",
                    !ids.Contains(Path.GetFileName(bogus)));
                Program.Check(
                    "普通 Markdown 目录不计入损坏候选",
                    bogusListing.SkippedCandidates == 0
                    && !bogusListing.SnapshotIds.Contains(Path.GetFileName(bogus)));
            }
            catch (Exception ex)
            {
                Program.Check(
                    "非备份目录列举自检未处理异常",
                    false,
                    ex.GetType().Name);
            }
            finally
            {
                TryDeleteFile(Path.Combine(bogus, "report.md"));
                TryDeleteEmptyDirectory(bogus);
            }

            bool invalidObjectRejected = false;
            try
            {
                BackupStore.ListSnapshots(backupRoot, "report.md");
            }
            catch (BackupException ex)
            {
                invalidObjectRejected = ex.Kind == BackupFailureKind.InvalidObject;
            }
            catch (Exception)
            {
            }
            Program.Check("快照列表拒绝不受支持对象", invalidObjectRejected);
        }

        private static void CheckUnreadableBackupRoot()
        {
            string root = NewTempName("SteamToolboxUnreadableList-");
            Directory.CreateDirectory(root);

            SecurityIdentifier user = CurrentUserSid();
            if (user == null)
            {
                TryDeleteEmptyDirectory(root);
                Program.Check("备份根不可读自检用户可用", false);
                return;
            }

            var deny = new FileSystemAccessRule(
                user,
                FileSystemRights.ListDirectory,
                AccessControlType.Deny);
            try
            {
                DirectorySecurity security = Directory.GetAccessControl(root);
                security.AddAccessRule(deny);
                Directory.SetAccessControl(root, security);

                SnapshotListResult result = BackupStore.ListSnapshotsDetailed(
                    root, BackupStore.ConfigFileName);
                Program.Check(
                    "不可读备份根返回 Unreadable 状态",
                    result.RootState == BackupRootState.Unreadable
                    && result.SnapshotIds.Count == 0
                    && result.SkippedCandidates == 0);

                bool legacyRejected = false;
                try
                {
                    BackupStore.ListSnapshots(root, BackupStore.ConfigFileName);
                }
                catch (BackupException ex)
                {
                    legacyRejected = ex.Kind == BackupFailureKind.InvalidPath;
                }
                catch (Exception)
                {
                }
                Program.Check("旧列举接口对不可读根仍明确拒绝", legacyRejected);
            }
            catch (Exception ex)
            {
                Program.Check(
                    "备份根不可读状态自检未处理异常",
                    false,
                    ex.GetType().Name);
            }
            finally
            {
                try
                {
                    DirectorySecurity restored = Directory.GetAccessControl(root);
                    restored.RemoveAccessRuleSpecific(deny);
                    Directory.SetAccessControl(root, restored);
                }
                catch (Exception)
                {
                }
                TryDeleteEmptyDirectory(root);
            }
        }

        private static SecurityIdentifier CurrentUserSid()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return identity == null ? null : identity.User;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void CheckPositive(
            string label,
            string steamRoot,
            string backupRoot,
            BackupRef reference,
            byte[] sourceBytes,
            string sourceSha)
        {
            if (reference == null)
            {
                Program.Check("BackupStore " + label + " 返回引用", false);
                return;
            }

            Program.Check(
                "BackupStore " + label + " 返回对象名",
                string.Equals(
                    reference.ObjectName,
                    label,
                    StringComparison.Ordinal));
            Program.Check(
                "BackupStore " + label + " 返回字节数",
                reference.PayloadBytes == sourceBytes.Length);
            Program.Check(
                "BackupStore " + label + " 返回 SHA256",
                string.Equals(
                    reference.PayloadSha256,
                    sourceSha,
                    StringComparison.Ordinal));
            Program.Check(
                "BackupStore " + label + " 快照 ID 含 UTC 和随机后缀",
                reference.SnapshotId.Length > 20
                && reference.SnapshotId.IndexOf("Z-", StringComparison.Ordinal) >= 0);

            string directory = SnapshotDirectory(backupRoot, reference);
            Program.Check(
                "BackupStore " + label + " 目标布局正确",
                Directory.Exists(directory));

            string payloadPath = Path.Combine(
                directory, BackupStore.PayloadFileName);
            string manifestPath = Path.Combine(
                directory, BackupStore.ManifestFileName);
            string checksumPath = Path.Combine(
                directory, BackupStore.ManifestChecksumFileName);

            Program.Check(
                "BackupStore " + label + " payload 完整等于源",
                File.Exists(payloadPath)
                && BytesEqual(sourceBytes, File.ReadAllBytes(payloadPath)));
            Program.Check(
                "BackupStore " + label + " manifest 和 checksum 存在",
                File.Exists(manifestPath) && File.Exists(checksumPath));

            if (File.Exists(manifestPath))
            {
                string manifest = File.ReadAllText(
                    manifestPath, Encoding.UTF8);
                Program.Check(
                    "BackupStore " + label + " manifest 字段完整",
                    manifest.IndexOf(
                        "\"objectName\":\"" + label + "\"",
                        StringComparison.Ordinal) >= 0
                    && manifest.IndexOf(
                        "\"originalBytes\":"
                        + sourceBytes.Length.ToString(CultureInfo.InvariantCulture),
                        StringComparison.Ordinal) >= 0
                    && manifest.IndexOf(
                        "\"sha256\":\"" + sourceSha + "\"",
                        StringComparison.Ordinal) >= 0
                    && manifest.IndexOf(
                        "\"snapshotId\":\"" + reference.SnapshotId + "\"",
                        StringComparison.Ordinal) >= 0
                    && manifest.IndexOf(
                        "\"payloadFile\":\"payload\"",
                        StringComparison.Ordinal) >= 0);
                Program.Check(
                    "BackupStore " + label + " manifest 不含绝对路径",
                    manifest.IndexOf(
                        steamRoot, StringComparison.OrdinalIgnoreCase) < 0
                    && manifest.IndexOf(
                        backupRoot, StringComparison.OrdinalIgnoreCase) < 0
                    && manifest.IndexOf(@":\", StringComparison.Ordinal) < 0);
            }

            if (File.Exists(checksumPath) && File.Exists(manifestPath))
            {
                string checksum = File.ReadAllText(
                    checksumPath, Encoding.UTF8).TrimEnd('\r', '\n');
                Program.Check(
                    "BackupStore " + label + " manifest checksum 正确",
                    string.Equals(
                        checksum,
                        Sha256File(manifestPath),
                        StringComparison.Ordinal));
            }

            bool verified = false;
            try
            {
                BackupRef verifiedRef = BackupStore.Verify(reference);
                verified = verifiedRef != null
                    && string.Equals(
                        verifiedRef.SnapshotId,
                        reference.SnapshotId,
                        StringComparison.Ordinal);
            }
            catch (Exception)
            {
            }
            Program.Check("BackupStore " + label + " Verify 成功", verified);

            bool verifiedAt = false;
            try
            {
                BackupRef verifiedRef = BackupStore.VerifyAt(
                    backupRoot, reference.ObjectName, reference.SnapshotId);
                verifiedAt = verifiedRef != null
                    && string.Equals(
                        verifiedRef.ObjectName,
                        reference.ObjectName,
                        StringComparison.Ordinal);
            }
            catch (Exception)
            {
            }
            Program.Check("BackupStore " + label + " VerifyAt 成功", verifiedAt);
        }

        private static void CheckPayloadTamper(BackupRef reference, string backupRoot)
        {
            if (reference == null) return;

            string directory = SnapshotDirectory(backupRoot, reference);
            string payloadPath = Path.Combine(
                directory, BackupStore.PayloadFileName);
            string manifestPath = Path.Combine(
                directory, BackupStore.ManifestFileName);
            string checksumPath = Path.Combine(
                directory, BackupStore.ManifestChecksumFileName);

            try
            {
                byte[] payload = File.ReadAllBytes(payloadPath);
                payload[0] = (byte)(payload[0] ^ 0xFF);
                File.WriteAllBytes(payloadPath, payload);

                bool rejected = VerifyFails(reference, out string message);
                Program.Check("1 字节 payload 篡改被拒绝", rejected);
                Program.Check(
                    "payload 篡改提示备份已损坏",
                    rejected
                    && !string.IsNullOrEmpty(message)
                    && message.IndexOf(
                        "备份已损坏", StringComparison.Ordinal) >= 0);
                Program.Check(
                    "payload 篡改失败信息不含绝对路径",
                    rejected && HasNoAbsolutePath(
                        message, backupRoot, string.Empty));
                Program.Check(
                    "payload 篡改保留失败现场",
                    File.Exists(payloadPath)
                    && File.Exists(manifestPath)
                    && File.Exists(checksumPath));

                IList<string> legacyIds = BackupStore.ListSnapshots(
                    backupRoot, reference.ObjectName);
                SnapshotListResult listing = BackupStore.ListSnapshotsDetailed(
                    backupRoot, reference.ObjectName);
                Program.Check(
                    "损坏 payload 仍作为本产品格式快照列出",
                    legacyIds.Contains(reference.SnapshotId)
                    && listing.RootState == BackupRootState.Present
                    && listing.SnapshotIds.Contains(reference.SnapshotId));
                Program.Check(
                    "损坏 payload 不计入 manifest 候选跳过数",
                    listing.SkippedCandidates == 0);
            }
            catch (Exception ex)
            {
                Program.Check(
                    "payload 篡改自检未处理异常",
                    false,
                    ex.GetType().Name);
            }
        }

        private static void CheckManifestTruncation(
            BackupRef reference, string backupRoot)
        {
            if (reference == null) return;

            string directory = SnapshotDirectory(backupRoot, reference);
            string manifestPath = Path.Combine(
                directory, BackupStore.ManifestFileName);
            string checksumPath = Path.Combine(
                directory, BackupStore.ManifestChecksumFileName);

            try
            {
                byte[] manifest = File.ReadAllBytes(manifestPath);
                byte[] truncated = new byte[manifest.Length / 2];
                Array.Copy(manifest, truncated, truncated.Length);
                File.WriteAllBytes(manifestPath, truncated);

                bool rejected = VerifyFails(reference, out string message);
                Program.Check("manifest 截断被拒绝", rejected);
                Program.Check(
                    "manifest 截断失败信息不含绝对路径",
                    rejected && HasNoAbsolutePath(
                        message, backupRoot, string.Empty));
                Program.Check(
                    "manifest 截断不自动修复",
                    File.Exists(manifestPath) && File.Exists(checksumPath));

                IList<string> legacyIds = BackupStore.ListSnapshots(
                    backupRoot, reference.ObjectName);
                SnapshotListResult listing = BackupStore.ListSnapshotsDetailed(
                    backupRoot, reference.ObjectName);
                Program.Check(
                    "manifest 截断的快照不列入可选列表",
                    !legacyIds.Contains(reference.SnapshotId)
                    && !listing.SnapshotIds.Contains(reference.SnapshotId));
                Program.Check(
                    "manifest 截断计入被跳过的候选数",
                    listing.RootState == BackupRootState.Present
                    && listing.SkippedCandidates == 1
                    && listing.SnapshotIds.Count == 0);
            }
            catch (Exception ex)
            {
                Program.Check(
                    "manifest 截断自检未处理异常",
                    false,
                    ex.GetType().Name);
            }
        }

        private static bool TakeFailsWith(
            string steamRoot,
            string backupRoot,
            string objectName,
            BackupFailureKind expected,
            out string message)
        {
            message = null;
            try
            {
                BackupStore.Take(steamRoot, backupRoot, objectName);
                return false;
            }
            catch (BackupException ex)
            {
                message = ex.Message;
                return ex.Kind == expected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool VerifyFails(BackupRef reference, out string message)
        {
            message = null;
            try
            {
                BackupStore.Verify(reference);
                return false;
            }
            catch (BackupException ex)
            {
                message = ex.Message;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void CreateReparseSource(
            string fixtures,
            out string reparseRoot,
            out string reparseSteam,
            out string reparseTarget,
            out string junction)
        {
            reparseRoot = NewTempName("SteamToolboxReparseSource-");
            reparseSteam = Path.Combine(reparseRoot, "steam");
            reparseTarget = Path.Combine(reparseRoot, "target-config");
            junction = Path.Combine(reparseSteam, "config");

            Directory.CreateDirectory(reparseSteam);
            Directory.CreateDirectory(reparseTarget);
            File.Copy(
                Path.Combine(
                    fixtures,
                    "c1c4-valid",
                    "config",
                    BackupStore.ConfigFileName),
                Path.Combine(reparseTarget, BackupStore.ConfigFileName),
                false);

            bool created = RunHidden(
                "mklink /J \"" + junction + "\" \"" + reparseTarget + "\"");
            if (!created && !Directory.Exists(junction))
            {
                junction = null;
            }
        }

        private static bool RunHidden(string command)
        {
            try
            {
                var info = new ProcessStartInfo("cmd.exe", "/c " + command);
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;

                using (Process process = Process.Start(info))
                {
                    if (process == null) return false;
                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(10000))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (Exception)
                        {
                        }
                        return false;
                    }
                    return process.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string FixtureRoot()
        {
            return Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "fixtures",
                "steam-mock");
        }

        private static string NewTempName(string prefix)
        {
            return Path.Combine(
                Path.GetTempPath(),
                prefix + Guid.NewGuid().ToString("N"));
        }

        private static string SnapshotDirectory(
            string backupRoot, BackupRef reference)
        {
            return Path.Combine(
                Path.Combine(backupRoot, reference.ObjectName),
                reference.SnapshotId);
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i]) return false;
            }
            return true;
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static bool HasNoAbsolutePath(string message, string left, string right)
        {
            if (string.IsNullOrEmpty(message)) return true;
            if (!string.IsNullOrEmpty(left)
                && message.IndexOf(left, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            if (!string.IsNullOrEmpty(right)
                && message.IndexOf(right, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            return message.IndexOf(@":\", StringComparison.Ordinal) < 0;
        }

        private static void CleanupSnapshots(
            string backupRoot, IList<BackupRef> references)
        {
            foreach (BackupRef reference in references)
            {
                string directory = SnapshotDirectory(backupRoot, reference);
                TryDeleteFile(Path.Combine(
                    directory, BackupStore.PayloadFileName));
                TryDeleteFile(Path.Combine(
                    directory, BackupStore.ManifestFileName));
                TryDeleteFile(Path.Combine(
                    directory, BackupStore.ManifestChecksumFileName));
                TryDeleteEmptyDirectory(directory);
            }

            TryDeleteEmptyDirectory(Path.Combine(
                backupRoot, BackupStore.ConfigFileName));
            TryDeleteEmptyDirectory(Path.Combine(
                backupRoot, BackupStore.LoginUsersFileName));
            TryDeleteEmptyDirectory(backupRoot);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
            }
        }

        private static void TryDeleteEmptyDirectory(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                if (Directory.Exists(path)
                    && Directory.GetFileSystemEntries(path).Length == 0)
                {
                    Directory.Delete(path, false);
                }
            }
            catch (Exception)
            {
            }
        }

        private static void TryRemoveJunction(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (!Directory.Exists(path)) return;
                // rmdir 不带 /s，只移除 junction 本身，不进入目标目录。
                if (RunHidden("rmdir \"" + path + "\"")) return;
                // 兜底也只删除链接目录本身；目标在临时目录内且随后按明确文件清理。
                Directory.Delete(path, false);
            }
            catch (Exception)
            {
            }
        }
    }
}
