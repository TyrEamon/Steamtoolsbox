using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// S1 落点目录存在性与可写性推断。只读 File.GetAttributes + DACL，不创建测试文件、
    /// 不修改 ACL、不写盘；证据最高只能到 Inferred，真实可写性留给写前 Preflight。
    /// </summary>
    public static class LandingDirectoryProbe
    {
        public const string S1ItemId = "S1";
        public const string S1ItemName = "落点目录存在性与可写性";

        private const string Group = "落盘安全";

        private const FileSystemRights RequiredWriteRights =
            FileSystemRights.Write
            | FileSystemRights.CreateFiles
            | FileSystemRights.CreateDirectories;

        // .NET Framework 4.8 的 WellKnownSidType 没有 OwnerRightsSid，用固定 SID 文本。
        private static readonly SecurityIdentifier OwnerRightsSid =
            new SecurityIdentifier("S-1-3-4");

        public static CheckItem ProbeS1(string steamRoot)
        {
            CheckItem item = NewItem();

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Unknown(item, "路径为空");
            }

            RootFact root = InspectRoot(steamRoot);
            if (root.State == RootState.Missing)
            {
                return Absent(item, "目录不存在");
            }
            if (root.State == RootState.File)
            {
                return Absent(item, "同名文件不是目录");
            }
            if (root.State == RootState.Reparse)
            {
                return Unknown(item, "重解析点，未做可写性推断");
            }
            if (root.State == RootState.Unavailable)
            {
                return Unknown(item, root.Reason);
            }

            if ((root.Attributes & FileAttributes.ReadOnly) != 0)
            {
                return Absent(item, "目录存在；只读属性，推断不可写");
            }

            IdentityFact identity = GetCurrentIdentity();
            if (identity == null)
            {
                return Unknown(item, "无法读取当前身份，未做可写性推断");
            }

            AclDecision decision = EvaluateWriteAccess(steamRoot, identity);
            if (decision == AclDecision.Unknown)
            {
                return Unknown(item, "ACL 无法读取，未做可写性推断");
            }
            if (decision == AclDecision.Denied)
            {
                return Absent(item, "目录存在；ACL 显式拒绝写权限，推断不可写");
            }
            if (decision == AclDecision.NotGranted)
            {
                return Absent(item, "目录存在；ACL 未授予写权限，推断不可写");
            }
            return Present(item, "目录存在；ACL 推断可写");
        }

        private static CheckItem NewItem()
        {
            var item = new CheckItem(S1ItemId, S1ItemName, Group, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;
            item.Result = CheckResult.Pending;
            return item;
        }

        private static CheckItem Present(CheckItem item, string basis)
        {
            item.Result = CheckResult.Present;
            item.Evi = Evidence.Inferred;
            item.Basis = basis;
            return item;
        }

        private static CheckItem Absent(CheckItem item, string basis)
        {
            item.Result = CheckResult.Absent;
            item.Evi = Evidence.Inferred;
            item.Basis = basis;
            return item;
        }

        private static CheckItem Unknown(CheckItem item, string reason)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = "无法判定：" + reason;
            return item;
        }

        private static RootFact InspectRoot(string path)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return Missing();
            }
            catch (DirectoryNotFoundException)
            {
                return Missing();
            }
            catch (UnauthorizedAccessException)
            {
                return Unavailable("无权限读取目录属性");
            }
            catch (SecurityException)
            {
                return Unavailable("无权限读取目录属性");
            }
            catch (PathTooLongException)
            {
                return Unavailable("目录属性路径过长");
            }
            catch (IOException)
            {
                return Unavailable("读取目录属性失败");
            }
            catch (NotSupportedException)
            {
                return Unavailable("目录属性操作不受支持");
            }
            catch (ArgumentException)
            {
                return Unavailable("目录路径无效");
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new RootFact { State = RootState.Reparse };
            }
            if ((attributes & FileAttributes.Directory) == 0)
            {
                return new RootFact { State = RootState.File };
            }
            return new RootFact { State = RootState.Directory, Attributes = attributes };
        }

        private static RootFact Missing()
        {
            return new RootFact { State = RootState.Missing };
        }

        private static RootFact Unavailable(string reason)
        {
            return new RootFact { State = RootState.Unavailable, Reason = reason };
        }

        private static IdentityFact GetCurrentIdentity()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null || identity.User == null)
                    {
                        return null;
                    }

                    var allGroups = new List<SecurityIdentifier>();
                    var allowGroups = new List<SecurityIdentifier>();
                    var principal = new WindowsPrincipal(identity);
                    if (identity.Groups != null)
                    {
                        foreach (IdentityReference reference in identity.Groups)
                        {
                            var sid = reference as SecurityIdentifier;
                            if (sid == null) continue;

                            // Deny 对所有令牌组生效；Allow 只认当前令牌中已启用的组。
                            allGroups.Add(sid);
                            if (principal.IsInRole(sid)) allowGroups.Add(sid);
                        }
                    }

                    return new IdentityFact
                    {
                        User = identity.User,
                        AllGroups = allGroups,
                        AllowGroups = allowGroups,
                        Authenticated = identity.IsAuthenticated
                    };
                }
            }
            catch (SecurityException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static AclDecision EvaluateWriteAccess(string path, IdentityFact identity)
        {
            AuthorizationRuleCollection rules;
            try
            {
                DirectorySecurity security = Directory.GetAccessControl(
                    path, AccessControlSections.Access);
                rules = security.GetAccessRules(
                    true, true, typeof(SecurityIdentifier));
            }
            catch (UnauthorizedAccessException)
            {
                return AclDecision.Unknown;
            }
            catch (SecurityException)
            {
                return AclDecision.Unknown;
            }
            catch (PathTooLongException)
            {
                return AclDecision.Unknown;
            }
            catch (IOException)
            {
                return AclDecision.Unknown;
            }
            catch (ArgumentException)
            {
                return AclDecision.Unknown;
            }
            catch (NotSupportedException)
            {
                return AclDecision.Unknown;
            }
            catch (InvalidOperationException)
            {
                return AclDecision.Unknown;
            }

            if (rules == null)
            {
                return AclDecision.Unknown;
            }

            bool denied = false;
            FileSystemRights allowed = 0;

            foreach (AuthorizationRule rule in rules)
            {
                var fileRule = rule as FileSystemAccessRule;
                if (fileRule == null) continue;

                // InheritOnly ACE 只作用于子项，不作用于目录自身。
                if ((fileRule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                {
                    continue;
                }
                bool forAllow = fileRule.AccessControlType != AccessControlType.Deny;
                if (!IsApplicable(fileRule.IdentityReference, identity, forAllow))
                {
                    continue;
                }

                FileSystemRights rights = fileRule.FileSystemRights & RequiredWriteRights;
                if (rights == 0) continue;

                if (fileRule.AccessControlType == AccessControlType.Deny)
                {
                    denied = true;
                }
                else
                {
                    allowed |= rights;
                }
            }

            if (denied)
            {
                return AclDecision.Denied;
            }
            if ((allowed & RequiredWriteRights) == RequiredWriteRights)
            {
                return AclDecision.Allowed;
            }
            return AclDecision.NotGranted;
        }

        private static bool IsApplicable(
            IdentityReference reference, IdentityFact identity, bool forAllow)
        {
            var sid = reference as SecurityIdentifier;
            if (sid == null) return false;

            if (sid.Equals(identity.User)) return true;
            foreach (SecurityIdentifier group in forAllow ? identity.AllowGroups : identity.AllGroups)
            {
                if (sid.Equals(group)) return true;
            }

            // 不解析对象所有者；Deny 对 CREATOR OWNER / OWNER RIGHTS 按可能适用处理，
            // Allow 不据此判定可写，避免把未知所有者误判为已授权。
            if (!forAllow
                && (sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid)
                    || sid.IsWellKnown(WellKnownSidType.CreatorGroupSid)
                    || sid.Equals(OwnerRightsSid)))
            {
                return true;
            }

            if (sid.IsWellKnown(WellKnownSidType.WorldSid)) return true;
            if (identity.Authenticated
                && sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid))
            {
                return true;
            }
            return false;
        }

        private enum RootState
        {
            Directory,
            File,
            Missing,
            Reparse,
            Unavailable
        }

        private enum AclDecision
        {
            Allowed,
            Denied,
            NotGranted,
            Unknown
        }

        private sealed class RootFact
        {
            public RootState State;
            public FileAttributes Attributes;
            public string Reason;
        }

        private sealed class IdentityFact
        {
            public SecurityIdentifier User;
            public List<SecurityIdentifier> AllGroups;
            public List<SecurityIdentifier> AllowGroups;
            public bool Authenticated;
        }
    }
}
