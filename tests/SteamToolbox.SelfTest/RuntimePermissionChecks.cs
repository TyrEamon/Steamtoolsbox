using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using SteamToolbox.Core;
using SteamToolbox.Core.Diag;
using SteamToolbox.Core.Log;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// Windows CI 运行期权限/零写入检查。只在本次新建的 temp 测试树上设置 ACL，
    /// 不触碰真实 Steam、仓库 fixture 或任何既有路径的权限。
    /// </summary>
    internal static class RuntimePermissionChecks
    {
        private const FileSystemRights DirectoryDenyRights =
            FileSystemRights.Write
            | FileSystemRights.CreateFiles
            | FileSystemRights.CreateDirectories
            | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles;

        private const FileSystemRights FileDenyRights =
            FileSystemRights.Write | FileSystemRights.Delete;

        public static void Run()
        {
            string testRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxAcl-" + Guid.NewGuid().ToString("N"));
            string steam = Path.Combine(testRoot, "steam");
            string data = Path.Combine(testRoot, "data");
            CopyFixtureFiles(steam);
            Directory.CreateDirectory(data);

            SecurityIdentifier user;
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    user = identity.User;
                }
            }
            catch (SecurityException)
            {
                Program.Check("ACL 当前测试用户可用", false);
                return;
            }
            if (user == null)
            {
                Program.Check("ACL 当前测试用户 SID 可用", false);
                return;
            }

            try
            {
                ApplyZeroWriteAcl(steam, user);
            }
            catch (UnauthorizedAccessException)
            {
                FailAclSetup();
                return;
            }
            catch (SecurityException)
            {
                FailAclSetup();
                return;
            }
            catch (IOException)
            {
                FailAclSetup();
                return;
            }
            catch (InvalidOperationException)
            {
                FailAclSetup();
                return;
            }
            catch (NotSupportedException)
            {
                FailAclSetup();
                return;
            }
            catch (ArgumentException)
            {
                FailAclSetup();
                return;
            }

            Program.Check("ACL 对当前用户显式 Deny 写入/创建/删除",
                HasDirectoryDeny(steam, user));

            CheckItem s1Denied = LandingDirectoryProbe.ProbeS1(steam);
            Program.Check("ACL 显式拒绝写时 S1 为 Absent/Inferred 且依据不可写",
                s1Denied.Result == CheckResult.Absent
                && s1Denied.Evi == Evidence.Inferred
                && s1Denied.Basis.Contains("不可写")
                && s1Denied.Basis.IndexOf(steam, StringComparison.OrdinalIgnoreCase) < 0);

            bool writeDenied = false;
            string probe = Path.Combine(steam, "acl-write-probe.tmp");
            try
            {
                using (File.Create(probe))
                {
                }
            }
            catch (UnauthorizedAccessException)
            {
                writeDenied = true;
            }
            Program.Check("ACL 阻止在测试 steam 创建文件",
                writeDenied && !File.Exists(probe));

            SortedDictionary<string, Program.FixtureEntry> before =
                Program.CaptureFixtureTree(steam);
            DiagnosticsRun defaultRun = DiagnosticsRunner.Run(steam, false);
            DiagnosticsRun fullRun = DiagnosticsRunner.Run(steam, true);
            Program.Check("ACL 下 default/full Runner 均 22 项",
                defaultRun.Count == 22 && fullRun.Count == 22);

            string logDefault = DiagnosticLog.Write(data, steam, defaultRun);
            string logFull = DiagnosticLog.Write(data, steam, fullRun);
            string logsDir = Path.Combine(data, "logs");
            Program.Check("ACL 运行日志均在 data\\logs 下",
                IsUnder(logDefault, logsDir) && IsUnder(logFull, logsDir));
            Program.Check("ACL 运行日志未写入被测 steam",
                !IsUnder(logDefault, steam)
                && !IsUnder(logFull, steam)
                && !Directory.Exists(Path.Combine(steam, "logs")));

            SortedDictionary<string, Program.FixtureEntry> after =
                Program.CaptureFixtureTree(steam);
            string diff = Program.CompareFixtureSnapshots(before, after);
            Program.Check("ACL 下 Runner/日志前后 steam 快照不变", diff == null, diff);

            CheckReadDataDeny(testRoot, user);
        }

        private static void CheckReadDataDeny(string testRoot, SecurityIdentifier user)
        {
            string readSteam = Path.Combine(testRoot, "read-deny");
            CopyFixtureFiles(readSteam);
            string configPath = Path.Combine(readSteam, "config", "config.vdf");
            string loginPath = Path.Combine(readSteam, "config", "loginusers.vdf");

            SortedDictionary<string, Program.FixtureEntry> before =
                Program.CaptureFixtureTree(readSteam);
            CheckItem baseline = ConfigFileProbe.ProbeC1(readSteam);
            Program.Check("ReadData 测试基线 C1 为 Present",
                baseline.Result == CheckResult.Present);
            CheckItem c2Baseline = InjectionTraceProbe.ProbeC2(readSteam);
            Program.Check("ReadData 测试基线 C2 为 Absent",
                c2Baseline.Result == CheckResult.Absent
                && c2Baseline.Evi == Evidence.Verified);
            LastLoginProbeResult a3Baseline = ConfigFileProbe.ProbeA3(readSteam);
            Program.Check("ReadData 测试基线 A3 为 Present",
                a3Baseline.Item.Result == CheckResult.Present
                && a3Baseline.Item.Evi == Evidence.Verified);
            var denyRead = new FileSystemAccessRule(
                user, FileSystemRights.ReadData, AccessControlType.Deny);
            try
            {
                FileSecurity denied = File.GetAccessControl(configPath);
                denied.AddAccessRule(denyRead);
                File.SetAccessControl(configPath, denied);

                CheckItem c1;
                try
                {
                    c1 = ConfigFileProbe.ProbeC1(readSteam);
                }
                catch (UnauthorizedAccessException)
                {
                    Program.Check("C1 拒绝读取时不得抛异常", false);
                    return;
                }
                catch (IOException)
                {
                    Program.Check("C1 拒绝读取时不得抛异常", false);
                    return;
                }

                Program.Check("ReadData 拒绝后 C1 为 Unknown",
                    c1.Result == CheckResult.Unknown
                    && c1.Evi == Evidence.Unknown);
                Program.Check("C1 未泄露异常类型或绝对路径",
                    c1.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                    && c1.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0
                    && c1.Basis.IndexOf(configPath, StringComparison.OrdinalIgnoreCase) < 0);

                CheckItem c2;
                try
                {
                    c2 = InjectionTraceProbe.ProbeC2(readSteam);
                }
                catch (UnauthorizedAccessException)
                {
                    Program.Check("C2 拒绝读取时不得抛异常", false);
                    return;
                }
                catch (IOException)
                {
                    Program.Check("C2 拒绝读取时不得抛异常", false);
                    return;
                }

                Program.Check("ReadData 拒绝后 C2 为 Unknown",
                    c2.Result == CheckResult.Unknown
                    && c2.Evi == Evidence.Unknown);
                Program.Check("C2 未泄露异常类型或绝对路径",
                    c2.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                    && c2.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0
                    && c2.Basis.IndexOf(configPath, StringComparison.OrdinalIgnoreCase) < 0);

                var denyLoginRead = new FileSystemAccessRule(
                    user, FileSystemRights.ReadData, AccessControlType.Deny);
                try
                {
                    FileSecurity deniedLogin = File.GetAccessControl(loginPath);
                    deniedLogin.AddAccessRule(denyLoginRead);
                    File.SetAccessControl(loginPath, deniedLogin);

                    LastLoginProbeResult a3;
                    try
                    {
                        a3 = ConfigFileProbe.ProbeA3(readSteam);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        Program.Check("A3 拒绝读取时不得抛异常", false);
                        return;
                    }
                    catch (IOException)
                    {
                        Program.Check("A3 拒绝读取时不得抛异常", false);
                        return;
                    }

                    Program.Check("ReadData 拒绝后 A3 为 Unknown",
                        a3.Item.Result == CheckResult.Unknown
                        && a3.Item.Evi == Evidence.Unknown
                        && !a3.LatestUtc.HasValue);
                    Program.Check("A3 未泄露身份、异常类型或绝对路径",
                        a3.Item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                        && a3.Item.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0
                        && a3.Item.Basis.IndexOf(loginPath, StringComparison.OrdinalIgnoreCase) < 0
                        && a3.Item.Basis.IndexOf("fixture-", StringComparison.Ordinal) < 0
                        && a3.Item.Basis.IndexOf("1001", StringComparison.Ordinal) < 0
                        && a3.Item.Basis.IndexOf("1002", StringComparison.Ordinal) < 0);
                }
                finally
                {
                    FileSecurity restoredLogin = File.GetAccessControl(loginPath);
                    restoredLogin.RemoveAccessRuleSpecific(denyLoginRead);
                    File.SetAccessControl(loginPath, restoredLogin);
                }
            }
            finally
            {
                FileSecurity restored = File.GetAccessControl(configPath);
                restored.RemoveAccessRuleSpecific(denyRead);
                File.SetAccessControl(configPath, restored);
            }

            SortedDictionary<string, Program.FixtureEntry> after =
                Program.CaptureFixtureTree(readSteam);
            string diff = Program.CompareFixtureSnapshots(before, after);
            Program.Check("ReadData ACL 还原后文件快照不变", diff == null, diff);
        }

        private static void CopyFixtureFiles(string steam)
        {
            string source = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "fixtures", "steam-mock", "c1c4-valid");
            string config = Path.Combine(steam, "config");
            Directory.CreateDirectory(config);
            File.Copy(
                Path.Combine(source, "config", "config.vdf"),
                Path.Combine(config, "config.vdf"));
            File.Copy(
                Path.Combine(source, "config", "loginusers.vdf"),
                Path.Combine(config, "loginusers.vdf"));
        }

        private static void ApplyZeroWriteAcl(string steam, SecurityIdentifier user)
        {
            string[] entries = Directory.GetFileSystemEntries(
                steam, "*", SearchOption.AllDirectories);

            AddDirectoryDeny(steam, user);
            foreach (string path in entries)
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    AddDirectoryDeny(path, user);
                }
                else
                {
                    AddFileDeny(path, user);
                }
            }
        }

        private static void AddDirectoryDeny(string path, SecurityIdentifier user)
        {
            DirectorySecurity security = Directory.GetAccessControl(path);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
                DirectoryDenyRights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Deny));
            Directory.SetAccessControl(path, security);
        }

        private static bool HasDirectoryDeny(string path, SecurityIdentifier user)
        {
            DirectorySecurity security = Directory.GetAccessControl(path);
            FileSystemRights deniedRights = (FileSystemRights)0;
            foreach (AuthorizationRule rule in security.GetAccessRules(
                true, true, typeof(SecurityIdentifier)))
            {
                var fileRule = rule as FileSystemAccessRule;
                if (fileRule != null
                    && fileRule.AccessControlType == AccessControlType.Deny
                    && fileRule.IdentityReference.Equals(user))
                {
                    deniedRights |= fileRule.FileSystemRights;
                }
            }
            return (deniedRights & DirectoryDenyRights) == DirectoryDenyRights;
        }

        private static void AddFileDeny(string path, SecurityIdentifier user)
        {
            FileSecurity security = File.GetAccessControl(path);
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileDenyRights, AccessControlType.Deny));
            File.SetAccessControl(path, security);
        }

        private static bool IsUnder(string path, string directory)
        {
            string fullPath = Path.GetFullPath(path);
            string prefix = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void FailAclSetup()
        {
            Program.Check("ACL 设置失败：仅新建测试目录", false);
        }
    }
}
