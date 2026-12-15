using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.State
{
    /// <summary>用户明确选择的期望 profile；Unset 表示尚未选择或状态文件不可用。</summary>
    public enum ExpectedProfile
    {
        Unset,
        Main,
        AltSt,
        AltOst
    }

    /// <summary>state.json 的读取结果；任何异常都落到 Unset，不把损坏内容当成有效期望。</summary>
    public enum ExpectedProfileReadStatus
    {
        Ok,
        Missing,
        Corrupt,
        Unsupported,
        InvalidRoot,
        IoError
    }

    public sealed class ExpectedProfileReadResult
    {
        public ExpectedProfile Profile { get; internal set; }
        public ExpectedProfileReadStatus Status { get; internal set; }

        public ExpectedProfileReadResult(ExpectedProfile profile, ExpectedProfileReadStatus status)
        {
            Profile = profile;
            Status = status;
        }
    }

    /// <summary>
    /// 只读写当前数据根下的 state.json 的期望 profile 字段。
    /// 读取绝不创建目录；保存只在用户显式操作时调用，并保留其它顶层字段。
    /// </summary>
    public static class ExpectedProfileStore
    {
        public const string StateFileName = "state.json";
        private const string ExpectedProfileKey = "expectedProfile";
        private const string VersionKey = "version";
        private const int CurrentVersion = 1;

        public static ExpectedProfileReadResult Load(string dataRoot)
        {
            string path;
            if (!TryStatePath(dataRoot, out path))
                return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.InvalidRoot);

            try
            {
                if (!File.Exists(path))
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Missing);

                string text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text))
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Corrupt);

                object parsed;
                try
                {
                    parsed = new JavaScriptSerializer().DeserializeObject(text);
                }
                catch (Exception)
                {
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Corrupt);
                }

                var root = parsed as Dictionary<string, object>;
                if (root == null)
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Corrupt);

                object version;
                if (root.TryGetValue(VersionKey, out version) && !IsCurrentVersion(version))
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Unsupported);

                object raw;
                if (!root.TryGetValue(ExpectedProfileKey, out raw))
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Missing);

                string value = raw as string;
                if (value == null)
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Unsupported);

                ExpectedProfile profile;
                if (!ExpectedProfiles.TryParse(value, out profile))
                    return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Unsupported);

                return Result(profile, ExpectedProfileReadStatus.Ok);
            }
            catch (IOException)
            {
                return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.IoError);
            }
            catch (UnauthorizedAccessException)
            {
                return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.IoError);
            }
            catch (Exception)
            {
                return Result(ExpectedProfile.Unset, ExpectedProfileReadStatus.Corrupt);
            }
        }

        /// <summary>
        /// 显式保存期望 profile。失败时不修改旧 state.json，调用方也不应更新内存选择。
        /// </summary>
        public static bool Save(string dataRoot, ExpectedProfile profile)
        {
            if (!IsDefined(profile)) return false;

            string path;
            if (!TryStatePath(dataRoot, out path)) return false;

            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory)) return false;
                Directory.CreateDirectory(directory);

                // 不能以新 profile 覆盖损坏或未来版本的状态文件：其中可能有尚未恢复的历史。
                bool exists = File.Exists(path);
                var state = exists ? ReadExistingObject(path) : new Dictionary<string, object>();
                if (state == null) return false;
                object oldVersion;
                if (state.TryGetValue(VersionKey, out oldVersion) && !IsCurrentVersion(oldVersion))
                    return false;
                state[VersionKey] = CurrentVersion;
                state[ExpectedProfileKey] = ExpectedProfiles.Token(profile);

                string json = new JavaScriptSerializer().Serialize(state);
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (exists)
                    File.Replace(temp, path, null, true);
                else
                    File.Move(temp, path);
                return true;
            }
            catch (Exception)
            {
                TryDelete(temp);
                return false;
            }
        }

        private static Dictionary<string, object> ReadExistingObject(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                object parsed = new JavaScriptSerializer().DeserializeObject(
                    File.ReadAllText(path, Encoding.UTF8));
                return parsed as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryStatePath(string dataRoot, out string path)
        {
            path = null;
            if (!IsAbsolutePath(dataRoot)) return false;
            try
            {
                path = Path.Combine(Path.GetFullPath(dataRoot), StateFileName);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
            if (path.Length > 1 && path[1] == ':')
                return path.Length > 2 && (path[2] == '\\' || path[2] == '/');
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static bool IsCurrentVersion(object value)
        {
            if (value is int) return (int)value == CurrentVersion;
            if (value is long) return (long)value == CurrentVersion;
            string text = value as string;
            int parsed;
            return text != null
                && int.TryParse(text, out parsed)
                && parsed == CurrentVersion;
        }

        private static bool IsDefined(ExpectedProfile profile)
        {
            return profile == ExpectedProfile.Unset
                || profile == ExpectedProfile.Main
                || profile == ExpectedProfile.AltSt
                || profile == ExpectedProfile.AltOst;
        }

        private static ExpectedProfileReadResult Result(
            ExpectedProfile profile, ExpectedProfileReadStatus status)
        {
            return new ExpectedProfileReadResult(profile, status);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }
    }

    /// <summary>profile 的稳定存储 token 与界面文案的唯一映射。</summary>
    public static class ExpectedProfiles
    {
        public static string Token(ExpectedProfile profile)
        {
            switch (profile)
            {
                case ExpectedProfile.Main: return "main";
                case ExpectedProfile.AltSt: return "alt-st";
                case ExpectedProfile.AltOst: return "alt-ost";
                default: return "unset";
            }
        }

        public static string Display(ExpectedProfile profile)
        {
            switch (profile)
            {
                case ExpectedProfile.Main: return "大号";
                case ExpectedProfile.AltSt: return "小号-ST";
                case ExpectedProfile.AltOst: return "小号-OST";
                default: return "未设置";
            }
        }

        public static bool TryParse(string value, out ExpectedProfile profile)
        {
            profile = ExpectedProfile.Unset;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string text = value.Trim().ToLowerInvariant();
            switch (text)
            {
                case "unset":
                case "未设置":
                    profile = ExpectedProfile.Unset;
                    return true;
                case "main":
                case "大号":
                    profile = ExpectedProfile.Main;
                    return true;
                case "alt-st":
                case "alt_st":
                case "小号-st":
                case "小号_st":
                    profile = ExpectedProfile.AltSt;
                    return true;
                case "alt-ost":
                case "alt_ost":
                case "小号-ost":
                case "小号_ost":
                    profile = ExpectedProfile.AltOst;
                    return true;
                default:
                    return false;
            }
        }
    }
}
