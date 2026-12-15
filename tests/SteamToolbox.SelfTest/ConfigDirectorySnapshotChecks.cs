using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Backup;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// config 目录级快照自检。全部使用 %TEMP% 下唯一虚构目录；
    /// 不使用真实 Steam 目录，不启动进程，不触碰仓库内运行数据。
    /// </summary>
    internal static class ConfigDirectorySnapshotChecks
    {
        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-config-dir-" + Guid.NewGuid().ToString("N"));
            try
            {
                RunCore((name, passed) => check(name, passed, null), root);
            }
            catch (Exception ex)
            {
                check("目录快照自检未处理异常", false, ex.GetType().Name);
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
            Action<string, bool, string> checkWithDetail =
                delegate(string name, bool passed, string detail)
                {
                    string label = string.IsNullOrEmpty(detail)
                        ? name
                        : name + " [" + detail + "]";
                    check(label, passed);
                };

            string steamRoot = Path.Combine(root, "steam");
            string configRoot = Path.Combine(steamRoot, "config");
            string backupRoot = Path.Combine(root, "backup");
            string nested = Path.Combine(configRoot, "st-plug-in");
            Directory.CreateDirectory(nested);
            Directory.CreateDirectory(Path.Combine(configRoot, "empty-dir"));

            byte[] configBytes = Utf8("AppState { fictional = true; }\r\n");
            byte[] loginBytes = Utf8("LoginUsers { fictional = true; }\r\n");
            byte[] pluginBytes = Utf8("-- fictional plugin\r\nreturn 1\r\n");
            File.WriteAllBytes(
                Path.Combine(configRoot, BackupStore.ConfigFileName), configBytes);
            File.WriteAllBytes(
                Path.Combine(configRoot, BackupStore.LoginUsersFileName), loginBytes);
            File.WriteAllBytes(
                Path.Combine(nested, "plugin.lua"), pluginBytes);

            Dictionary<string, byte[]> before = CaptureTree(configRoot);

            ConfigDirectorySnapshotRef first = null;
            string takeError = null;
            try
            {
                first = ConfigDirectorySnapshotStore.Take(steamRoot, backupRoot);
            }
            catch (ConfigDirectorySnapshotException ex)
            {
                takeError = ex.Kind.ToString();
            }
            catch (Exception ex)
            {
                takeError = ex.GetType().Name;
            }
            checkWithDetail(
                "目录快照 Take 成功", first != null, takeError);

            if (first == null) return;

            checkWithDetail(
                "目录快照文件数正确",
                first.FileCount == before.Count,
                first.FileCount.ToString(CultureInfo.InvariantCulture));
            long expectedBytes = 0;
            foreach (byte[] bytes in before.Values)
                expectedBytes += bytes.LongLength;
            checkWithDetail(
                "目录快照总字节数正确",
                first.TotalBytes == expectedBytes,
                first.TotalBytes.ToString(CultureInfo.InvariantCulture));

            string snapshotDirectory = SnapshotDirectory(backupRoot, first);
            string filesRoot = Path.Combine(
                snapshotDirectory, ConfigDirectorySnapshotStore.FilesDirectoryName);
            string manifestPath = Path.Combine(
                snapshotDirectory,
                ConfigDirectorySnapshotStore.ManifestFileName);
            string checksumPath = Path.Combine(
                snapshotDirectory,
                ConfigDirectorySnapshotStore.ManifestChecksumFileName);

            bool verifyOk = false;
            try
            {
                ConfigDirectorySnapshotRef verified =
                    ConfigDirectorySnapshotStore.Verify(first);
                verifyOk = verified != null
                    && string.Equals(
                        verified.SnapshotId,
                        first.SnapshotId,
                        StringComparison.Ordinal)
                    && verified.FileCount == first.FileCount
                    && verified.TotalBytes == first.TotalBytes;
            }
            catch (Exception)
            {
            }
            check("目录快照 Verify 成功", verifyOk);

            bool verifyAtOk = false;
            try
            {
                ConfigDirectorySnapshotRef verified =
                    ConfigDirectorySnapshotStore.VerifyAt(
                        backupRoot, first.SnapshotId);
                verifyAtOk = verified != null
                    && string.Equals(
                        verified.SnapshotId,
                        first.SnapshotId,
                        StringComparison.Ordinal);
            }
            catch (Exception)
            {
            }
            check("目录快照 VerifyAt 成功", verifyAtOk);

            check(
                "目录快照 manifest 自身 checksum 正确",
                File.Exists(manifestPath)
                && File.Exists(checksumPath)
                && string.Equals(
                    File.ReadAllText(checksumPath, Encoding.UTF8)
                        .TrimEnd('\r', '\n'),
                    Sha256File(manifestPath),
                    StringComparison.Ordinal));

            string manifest = File.Exists(manifestPath)
                ? File.ReadAllText(manifestPath, Encoding.UTF8)
                : string.Empty;
            check(
                "目录快照 manifest schema 独立",
                manifest.IndexOf(
                    ConfigDirectorySnapshotStore.Schema,
                    StringComparison.Ordinal) >= 0
                && manifest.IndexOf(
                    "\"relativePath\"", StringComparison.Ordinal) >= 0);
            check(
                "目录快照 manifest 不含绝对路径",
                manifest.IndexOf(
                    steamRoot, StringComparison.OrdinalIgnoreCase) < 0
                && manifest.IndexOf(
                    backupRoot, StringComparison.OrdinalIgnoreCase) < 0
                && manifest.IndexOf(
                    @":\", StringComparison.Ordinal) < 0);
            check(
                "目录快照与单文件对象目录分离",
                Directory.Exists(Path.Combine(
                    backupRoot, ConfigDirectorySnapshotStore.SnapshotObjectName))
                && !Directory.Exists(Path.Combine(
                    backupRoot, BackupStore.ConfigFileName)));

            bool copiedBytesMatch = true;
            foreach (KeyValuePair<string, byte[]> pair in before)
            {
                string copied = Path.Combine(
                    filesRoot,
                    pair.Key.Replace(
                        '/', Path.DirectorySeparatorChar));
                if (!File.Exists(copied)
                    || !BytesEqual(File.ReadAllBytes(copied), pair.Value))
                {
                    copiedBytesMatch = false;
                    break;
                }
            }
            check("目录快照逐文件字节一致", copiedBytesMatch);
            check(
                "目录快照保留空目录",
                Directory.Exists(Path.Combine(filesRoot, "empty-dir")));
            check(
                "目录快照后源目录不变",
                TreeEqual(before, CaptureTree(configRoot)));

            string tampered = Path.Combine(
                filesRoot, BackupStore.LoginUsersFileName);
            byte[] tamperedBytes = File.ReadAllBytes(tampered);
            tamperedBytes[0] = (byte)(tamperedBytes[0] ^ 0xFF);
            File.WriteAllBytes(tampered, tamperedBytes);

            string verifyMessage;
            bool fileTamperRejected = VerifyFails(
                delegate { ConfigDirectorySnapshotStore.Verify(first); },
                ConfigDirectorySnapshotFailureKind.FileDamaged,
                out verifyMessage);
            check("目录快照文件篡改被拒绝", fileTamperRejected);
            check(
                "目录快照文件篡改提示不含绝对路径",
                fileTamperRejected
                && HasNoAbsolutePath(verifyMessage, backupRoot, steamRoot));

            string verifyAtMessage;
            bool atTamperRejected = VerifyFails(
                delegate
                {
                    ConfigDirectorySnapshotStore.VerifyAt(
                        backupRoot, first.SnapshotId);
                },
                ConfigDirectorySnapshotFailureKind.FileDamaged,
                out verifyAtMessage);
            check("目录快照 VerifyAt 同样拒绝篡改", atTamperRejected);
            check(
                "目录快照 VerifyAt 提示不含绝对路径",
                atTamperRejected
                && HasNoAbsolutePath(verifyAtMessage, backupRoot, steamRoot));
            check(
                "目录快照篡改不影响源目录",
                TreeEqual(before, CaptureTree(configRoot)));

            ConfigDirectorySnapshotRef second = null;
            try
            {
                second = ConfigDirectorySnapshotStore.Take(steamRoot, backupRoot);
            }
            catch (Exception)
            {
            }
            check("目录快照可生成第二个独立快照", second != null);
            if (second != null)
            {
                string secondManifest = Path.Combine(
                    SnapshotDirectory(backupRoot, second),
                    ConfigDirectorySnapshotStore.ManifestFileName);
                byte[] secondBytes = File.ReadAllBytes(secondManifest);
                byte[] truncated = new byte[secondBytes.Length / 2];
                Array.Copy(secondBytes, truncated, truncated.Length);
                File.WriteAllBytes(secondManifest, truncated);

                string manifestMessage;
                bool manifestTamperRejected = VerifyFails(
                    delegate { ConfigDirectorySnapshotStore.Verify(second); },
                    ConfigDirectorySnapshotFailureKind.ManifestChecksumMismatch,
                    ConfigDirectorySnapshotFailureKind.ManifestInvalid,
                    out manifestMessage);
                check("目录快照 manifest 篡改被拒绝", manifestTamperRejected);
                check(
                    "目录快照 manifest 篡改提示不含绝对路径",
                    manifestTamperRejected
                    && HasNoAbsolutePath(
                        manifestMessage, backupRoot, steamRoot));
            }

            string missingSteam = Path.Combine(root, "steam-missing");
            Directory.CreateDirectory(missingSteam);
            string missingBackup = Path.Combine(root, "backup-missing");
            string missingMessage;
            bool missingRejected = TakeFails(
                missingSteam,
                missingBackup,
                ConfigDirectorySnapshotFailureKind.SourceMissing,
                out missingMessage);
            check("目录快照缺 config 被拒绝", missingRejected);
            check(
                "目录快照缺 config 不创建备份根",
                !Directory.Exists(missingBackup));

            string overlapBackup = Path.Combine(steamRoot, "backup-inside");
            string overlapMessage;
            bool overlapRejected = TakeFails(
                steamRoot,
                overlapBackup,
                ConfigDirectorySnapshotFailureKind.PathOverlap,
                out overlapMessage);
            check("目录快照拒绝备份根与源重叠", overlapRejected);
            check(
                "目录快照重叠失败不写源目录",
                !Directory.Exists(overlapBackup)
                && TreeEqual(before, CaptureTree(configRoot)));

            string lockedBackup = Path.Combine(root, "backup-locked");
            bool lockRejected;
            using (new FileStream(
                Path.Combine(configRoot, BackupStore.ConfigFileName),
                FileMode.Open,
                FileAccess.Read,
                FileShare.None))
            {
                string lockMessage;
                lockRejected = TakeFails(
                    steamRoot,
                    lockedBackup,
                    ConfigDirectorySnapshotFailureKind.SourceUnreadable,
                    out lockMessage);
            }
            check("目录快照不可读源文件被拒绝", lockRejected);
            check(
                "目录快照读取失败不签发 manifest",
                !HasManifest(lockedBackup));
            check(
                "目录快照读取失败源目录不变",
                TreeEqual(before, CaptureTree(configRoot)));

            check(
                "目录快照引用没有公共构造函数",
                typeof(ConfigDirectorySnapshotRef).GetConstructors(
                    BindingFlags.Public | BindingFlags.Instance).Length == 0);
            check(
                "目录快照引用与单文件 BackupRef 类型分离",
                !typeof(BackupRef).IsAssignableFrom(
                    typeof(ConfigDirectorySnapshotRef)));
            MethodInfo verifyMethod = typeof(ConfigDirectorySnapshotStore)
                .GetMethod(
                    "Verify",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(ConfigDirectorySnapshotRef) },
                    null);
            check(
                "目录快照 Verify 只接受独立引用类型",
                verifyMethod != null);
        }

        private static bool TakeFails(
            string steamRoot,
            string backupRoot,
            ConfigDirectorySnapshotFailureKind expected,
            out string message)
        {
            message = null;
            try
            {
                ConfigDirectorySnapshotStore.Take(steamRoot, backupRoot);
                return false;
            }
            catch (ConfigDirectorySnapshotException ex)
            {
                message = ex.Message;
                return ex.Kind == expected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool VerifyFails(
            Action action,
            ConfigDirectorySnapshotFailureKind expected,
            out string message)
        {
            return VerifyFails(
                action,
                expected,
                ConfigDirectorySnapshotFailureKind.InvalidArgument,
                out message,
                false);
        }

        private static bool VerifyFails(
            Action action,
            ConfigDirectorySnapshotFailureKind expected,
            ConfigDirectorySnapshotFailureKind alternate,
            out string message)
        {
            return VerifyFails(action, expected, alternate, out message, true);
        }

        private static bool VerifyFails(
            Action action,
            ConfigDirectorySnapshotFailureKind expected,
            ConfigDirectorySnapshotFailureKind alternate,
            out string message,
            bool useAlternate)
        {
            message = null;
            try
            {
                action();
                return false;
            }
            catch (ConfigDirectorySnapshotException ex)
            {
                message = ex.Message;
                return ex.Kind == expected
                    || (useAlternate && ex.Kind == alternate);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string SnapshotDirectory(
            string backupRoot, ConfigDirectorySnapshotRef reference)
        {
            return Path.Combine(
                Path.Combine(
                    backupRoot,
                    ConfigDirectorySnapshotStore.SnapshotObjectName),
                reference.SnapshotId);
        }

        private static Dictionary<string, byte[]> CaptureTree(string root)
        {
            var result = new Dictionary<string, byte[]>(
                StringComparer.Ordinal);
            foreach (string path in Directory.GetFiles(
                root, "*", SearchOption.AllDirectories))
            {
                string relative = path.Substring(root.Length)
                    .TrimStart('\\', '/')
                    .Replace('\\', '/');
                result[relative] = File.ReadAllBytes(path);
            }
            return result;
        }

        private static bool TreeEqual(
            Dictionary<string, byte[]> left,
            Dictionary<string, byte[]> right)
        {
            if (left.Count != right.Count) return false;
            foreach (KeyValuePair<string, byte[]> pair in left)
            {
                byte[] other;
                if (!right.TryGetValue(pair.Key, out other)
                    || !BytesEqual(pair.Value, other))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool HasManifest(string backupRoot)
        {
            try
            {
                if (!Directory.Exists(backupRoot)) return false;
                return Directory.GetFiles(
                    backupRoot,
                    ConfigDirectorySnapshotStore.ManifestFileName,
                    SearchOption.AllDirectories).Length > 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static string Sha256File(string path)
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
            {
                text.Append(hash[i].ToString(
                    "x2", CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        private static byte[] Utf8(string text)
        {
            return new UTF8Encoding(false).GetBytes(text);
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

        private static bool HasNoAbsolutePath(
            string message, string left, string right)
        {
            if (string.IsNullOrEmpty(message)) return true;
            if (!string.IsNullOrEmpty(left)
                && message.IndexOf(
                    left, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            if (!string.IsNullOrEmpty(right)
                && message.IndexOf(
                    right, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            return message.IndexOf(@":\", StringComparison.Ordinal) < 0;
        }

        private static void DeleteTempRoot(string root)
        {
            try
            {
                string full = Path.GetFullPath(root);
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith(
                        "SteamToolbox-config-dir-",
                        StringComparison.Ordinal))
                {
                    return;
                }
                // 只递归删除本测试明确创建的唯一临时根。
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception)
            {
            }
        }
    }
}
