using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 只读 manifest 候选扫描器。它只读取 lua 与 manifest 内容，
    /// 不提供写入、移动、复制、删除、进程或“已获准执行”接口。
    /// </summary>
    public static class ManifestCandidateScanner
    {
        public const int MaxLuaBytes = 1024 * 1024;
        public const int MaxManifestBytes = 64 * 1024 * 1024;

        private const string StLuaDirectory = @"config\st-plug-in";
        // 真实 SteamTools 安装用的是不带连字符的 stplug-in，两个目录都要扫。
        private const string StLuaDirectoryLegacy = @"config\stplug-in";
        private const string ParkLuaDirectory = @"config\_st_parked\lua";
        private const string RootDepotCacheDirectory = "depotcache";
        private const string ConfigDepotCacheDirectory = @"config\depotcache";
        private const string ShaderMarker = "steam_shader_cache";
        private const int BufferSize = 81920;

        private static readonly string[] LuaDirectories =
        {
            StLuaDirectory,
            StLuaDirectoryLegacy,
            ParkLuaDirectory
        };

        private static readonly string[] ManifestDirectories =
        {
            RootDepotCacheDirectory,
            ConfigDepotCacheDirectory
        };

        private static readonly Regex AddAppIdCallRegex = new Regex(
            @"\baddappid\s*\(\s*([^)]*)\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex AddAppIdTokenRegex = new Regex(
            @"\baddappid\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly byte[] ShaderMarkerAscii =
            Encoding.ASCII.GetBytes(ShaderMarker);

        private static readonly byte[] ShaderMarkerUtf16 =
            Encoding.Unicode.GetBytes(ShaderMarker);

        /// <summary>
        /// 从用户选定根目录扫描候选。返回项全部使用相对路径，不返回 lua 原文。
        /// 该方法不修改文件系统，也不会把任何候选标记为已获准。
        /// </summary>
        public static ManifestCandidateScanResult Scan(string root)
        {
            var diagnostics = new List<string>();
            var builders = new Dictionary<string, CandidateBuilder>(
                StringComparer.OrdinalIgnoreCase);

            string rootFull;
            string rootReason;
            if (!TryNormalizeRoot(root, out rootFull, out rootReason))
            {
                AddDiagnostic(diagnostics, rootReason);
                return CreateResult(builders, diagnostics);
            }

            var manifestIndex = new Dictionary<string, List<ManifestFileRef>>(
                StringComparer.Ordinal);
            foreach (string relative in ManifestDirectories)
            {
                IndexManifestDirectory(
                    rootFull, relative, manifestIndex, diagnostics);
            }

            foreach (string relative in LuaDirectories)
            {
                ScanLuaDirectory(
                    rootFull,
                    relative,
                    manifestIndex,
                    builders,
                    diagnostics);
            }

            return CreateResult(builders, diagnostics);
        }

        private static void IndexManifestDirectory(
            string root,
            string relativeDirectory,
            IDictionary<string, List<ManifestFileRef>> index,
            IList<string> diagnostics)
        {
            string directory;
            string reason;
            if (!TryGetSafeDirectory(
                root, relativeDirectory, out directory, out reason))
            {
                AddDiagnostic(diagnostics, reason);
                return;
            }
            if (!Directory.Exists(directory)) return;

            string[] files;
            try
            {
                files = Directory.GetFiles(
                    directory, "*.manifest", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                AddDiagnostic(
                    diagnostics, "无法枚举 manifest 目录：" + relativeDirectory);
                return;
            }

            foreach (string file in files)
            {
                if (!IsSameOrInside(file, root))
                {
                    AddDiagnostic(
                        diagnostics, "manifest 路径逃逸根目录：" + relativeDirectory);
                    continue;
                }

                string relativeFile = MakeRelative(root, file);
                if (string.IsNullOrEmpty(relativeFile))
                {
                    AddDiagnostic(
                        diagnostics, "manifest 相对路径无效：" + relativeDirectory);
                    continue;
                }

                string appId;
                if (!TryGetManifestAppId(file, out appId)) continue;

                List<ManifestFileRef> entries;
                if (!index.TryGetValue(appId, out entries))
                {
                    entries = new List<ManifestFileRef>();
                    index.Add(appId, entries);
                }
                entries.Add(new ManifestFileRef(file, relativeFile));
            }
        }

        private static void ScanLuaDirectory(
            string root,
            string relativeDirectory,
            IDictionary<string, List<ManifestFileRef>> manifestIndex,
            IDictionary<string, CandidateBuilder> builders,
            IList<string> diagnostics)
        {
            string directory;
            string reason;
            if (!TryGetSafeDirectory(
                root, relativeDirectory, out directory, out reason))
            {
                AddDiagnostic(diagnostics, reason);
                return;
            }
            if (!Directory.Exists(directory)) return;

            string[] files;
            try
            {
                files = Directory.GetFiles(
                    directory, "*.lua", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                AddDiagnostic(diagnostics, "无法枚举 lua 目录：" + relativeDirectory);
                return;
            }

            foreach (string file in files)
            {
                if (!file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!IsSameOrInside(file, root))
                {
                    AddDiagnostic(
                        diagnostics, "lua 路径逃逸根目录：" + relativeDirectory);
                    continue;
                }

                string relativeFile = MakeRelative(root, file);
                if (string.IsNullOrEmpty(relativeFile))
                {
                    AddDiagnostic(
                        diagnostics, "lua 相对路径无效：" + relativeDirectory);
                    continue;
                }

                ScanLuaFile(
                    file,
                    relativeFile,
                    root,
                    manifestIndex,
                    builders,
                    diagnostics);
            }
        }

        private static void ScanLuaFile(
            string luaPath,
            string luaRelative,
            string root,
            IDictionary<string, List<ManifestFileRef>> manifestIndex,
            IDictionary<string, CandidateBuilder> builders,
            IList<string> diagnostics)
        {
            byte[] bytes;
            string readReason;
            if (!TryReadBoundedFile(
                luaPath, root, MaxLuaBytes, true, out bytes, out readReason))
            {
                AddDiagnostic(
                    diagnostics,
                    "跳过 lua " + luaRelative + "：" + readReason);
                return;
            }
            if (bytes.Length == 0) return;

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (Exception)
            {
                AddDiagnostic(
                    diagnostics,
                    "跳过 lua " + luaRelative + "：不是有效 UTF-8");
                return;
            }

            List<string> appIds;
            string parseReason;
            if (!TryExtractAddAppIds(text, out appIds, out parseReason))
            {
                AddDiagnostic(
                    diagnostics,
                    "跳过 lua " + luaRelative + "：" + parseReason);
                return;
            }

            if (appIds.Count == 0)
            {
                AddDiagnostic(diagnostics, "未发现 addappid：" + luaRelative);
                return;
            }

            foreach (string appId in appIds)
            {
                List<ManifestFileRef> manifests;
                if (!manifestIndex.TryGetValue(appId, out manifests))
                {
                    AddDiagnostic(
                        diagnostics,
                        "未找到 manifest：" + luaRelative + "; addappid=" + appId);
                    continue;
                }

                foreach (ManifestFileRef manifest in manifests)
                {
                    AddCandidate(
                        manifest,
                        luaRelative,
                        appId,
                        root,
                        builders,
                        diagnostics);
                }
            }
        }

        private static void AddCandidate(
            ManifestFileRef manifest,
            string luaRelative,
            string appId,
            string root,
            IDictionary<string, CandidateBuilder> builders,
            IList<string> diagnostics)
        {
            string basis = "lua=" + luaRelative + "; addappid=" + appId;
            CandidateBuilder existing;
            if (builders.TryGetValue(manifest.FullPath, out existing))
            {
                existing.AddBasis(basis);
                return;
            }

            byte[] bytes;
            string readReason;
            if (!TryReadBoundedFile(
                manifest.FullPath,
                root,
                MaxManifestBytes,
                false,
                out bytes,
                out readReason))
            {
                AddDiagnostic(
                    diagnostics,
                    "跳过 manifest " + manifest.RelativePath + "：" + readReason);
                return;
            }

            if (ContainsShaderMarker(bytes))
            {
                AddDiagnostic(
                    diagnostics, "排除 shader 账本 " + manifest.RelativePath);
                return;
            }

            var builder = new CandidateBuilder(
                manifest.RelativePath,
                bytes.LongLength,
                Sha256(bytes));
            builder.AddBasis(basis);
            builders.Add(manifest.FullPath, builder);
        }

        private static bool TryExtractAddAppIds(
            string text,
            out List<string> appIds,
            out string reason)
        {
            appIds = new List<string>();
            reason = null;

            // 有意采用最小化文本解析：不执行 lua，不追求完整 Lua 语法；
            // 先遮蔽注释和字符串，避免把说明文字误当成 addappid 调用。
            string code = MaskLuaCommentsAndStrings(text);
            MatchCollection calls = AddAppIdCallRegex.Matches(code);
            int tokens = AddAppIdTokenRegex.Matches(code).Count;
            if (calls.Count == 0)
            {
                if (tokens == 0) return true;
                reason = "addappid 语法不完整";
                return false;
            }

            if (tokens != calls.Count)
            {
                reason = "addappid 语法不完整";
                return false;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match call in calls)
            {
                string arguments = call.Groups[1].Value.Trim();
                int comma = arguments.IndexOf(',');
                string firstArgument = comma >= 0
                    ? arguments.Substring(0, comma).Trim()
                    : arguments;

                ulong value;
                if (!ulong.TryParse(
                    firstArgument,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out value)
                    || value == 0)
                {
                    reason = "addappid 参数不是正整数";
                    return false;
                }

                string id = value.ToString(CultureInfo.InvariantCulture);
                if (seen.Add(id)) appIds.Add(id);
            }

            return true;
        }

        private static string MaskLuaCommentsAndStrings(string text)
        {
            var masked = new StringBuilder(text.Length);
            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];

                if (current == '-'
                    && index + 1 < text.Length
                    && text[index + 1] == '-')
                {
                    int start = index;
                    index += 2;

                    int equals;
                    int contentStart;
                    if (index < text.Length
                        && TryReadLongBracketOpen(
                            text, index, out equals, out contentStart))
                    {
                        int close = FindLongBracketClose(
                            text, contentStart, equals);
                        if (close < 0)
                        {
                            AppendMasked(text, start, text.Length, masked);
                            index = text.Length;
                            continue;
                        }

                        index = close + equals + 2;
                        AppendMasked(text, start, index, masked);
                        continue;
                    }

                    while (index < text.Length
                        && text[index] != '\r'
                        && text[index] != '\n')
                    {
                        index++;
                    }
                    AppendMasked(text, start, index, masked);
                    continue;
                }

                if (current == '"' || current == '\'')
                {
                    int start = index;
                    char quote = current;
                    index++;
                    while (index < text.Length)
                    {
                        if (text[index] == '\\')
                        {
                            index += (index + 1 < text.Length) ? 2 : 1;
                            continue;
                        }
                        if (text[index] == quote)
                        {
                            index++;
                            break;
                        }
                        index++;
                    }
                    AppendMasked(text, start, index, masked);
                    continue;
                }

                if (current == '[')
                {
                    int equals;
                    int contentStart;
                    if (TryReadLongBracketOpen(
                        text, index, out equals, out contentStart))
                    {
                        int start = index;
                        int close = FindLongBracketClose(
                            text, contentStart, equals);
                        if (close < 0)
                        {
                            AppendMasked(text, start, text.Length, masked);
                            index = text.Length;
                            continue;
                        }

                        index = close + equals + 2;
                        AppendMasked(text, start, index, masked);
                        continue;
                    }
                }

                masked.Append(current);
                index++;
            }
            return masked.ToString();
        }

        private static bool TryReadLongBracketOpen(
            string text,
            int start,
            out int equals,
            out int contentStart)
        {
            equals = 0;
            contentStart = 0;
            if (start >= text.Length || text[start] != '[')
                return false;

            int index = start + 1;
            while (index < text.Length && text[index] == '=')
            {
                equals++;
                index++;
            }
            if (index >= text.Length || text[index] != '[')
                return false;

            contentStart = index + 1;
            return true;
        }

        private static int FindLongBracketClose(
            string text,
            int contentStart,
            int equals)
        {
            string close = "]" + new string('=', equals) + "]";
            return text.IndexOf(close, contentStart, StringComparison.Ordinal);
        }

        private static void AppendMasked(
            string text,
            int start,
            int end,
            StringBuilder masked)
        {
            if (start < 0) start = 0;
            if (end > text.Length) end = text.Length;
            for (int index = start; index < end; index++)
            {
                char current = text[index];
                masked.Append(
                    current == '\r' || current == '\n' ? current : ' ');
            }
        }

        private static bool TryGetManifestAppId(
            string path,
            out string appId)
        {
            appId = null;
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name)
                || !name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int underscore = name.IndexOf('_');
            if (underscore <= 0) return false;

            string prefix = name.Substring(0, underscore);
            ulong value;
            if (!ulong.TryParse(
                prefix,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value)
                || value == 0)
            {
                return false;
            }

            appId = value.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        private static bool TryNormalizeRoot(
            string root,
            out string fullRoot,
            out string reason)
        {
            fullRoot = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(root))
            {
                reason = "根目录未配置";
                return false;
            }

            try
            {
                if (!Path.IsPathRooted(root))
                {
                    reason = "根目录不是完整绝对路径";
                    return false;
                }

                string candidate = Path.GetFullPath(root);
                string pathRoot = Path.GetPathRoot(candidate);
                if (!string.IsNullOrEmpty(pathRoot)
                    && candidate.Length > pathRoot.Length)
                {
                    candidate = candidate.TrimEnd(
                        Path.DirectorySeparatorChar,
                        Path.AltDirectorySeparatorChar);
                }

                if (!Directory.Exists(candidate))
                {
                    reason = "根目录不存在或不是目录";
                    return false;
                }
                if (HasReparsePointInChain(candidate, candidate))
                {
                    reason = "根目录包含重解析点，拒绝扫描";
                    return false;
                }

                fullRoot = candidate;
                return true;
            }
            catch (Exception)
            {
                reason = "根目录路径无效";
                return false;
            }
        }

        private static bool TryGetSafeDirectory(
            string root,
            string relativeDirectory,
            out string fullDirectory,
            out string reason)
        {
            fullDirectory = null;
            reason = null;
            try
            {
                string candidate = Path.GetFullPath(
                    Path.Combine(root, relativeDirectory));
                if (!IsSameOrInside(candidate, root))
                {
                    reason = "目录路径逃逸根目录：" + relativeDirectory;
                    return false;
                }
                if (HasReparsePointInChain(candidate, root))
                {
                    reason = "目录包含重解析点：" + relativeDirectory;
                    return false;
                }

                fullDirectory = candidate;
                return true;
            }
            catch (Exception)
            {
                reason = "目录路径无效：" + relativeDirectory;
                return false;
            }
        }

        private static bool TryReadBoundedFile(
            string path,
            string root,
            int maxBytes,
            bool allowEmpty,
            out byte[] bytes,
            out string reason)
        {
            bytes = null;
            reason = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                reason = "文件不存在";
                return false;
            }

            try
            {
                FileAttributes attributes;
                if (!TryGetAttributes(path, out attributes))
                {
                    reason = "文件不可读";
                    return false;
                }
                if ((attributes & FileAttributes.Directory) != 0
                    || (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "不是普通文件";
                    return false;
                }
                if (HasReparsePointInChain(path, root))
                {
                    reason = "路径包含重解析点";
                    return false;
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > maxBytes)
                    {
                        reason = "超过大小上限";
                        return false;
                    }
                    bytes = ReadBounded(stream, maxBytes);
                }

                if (bytes == null)
                {
                    reason = "文件为空";
                    return false;
                }
                if (bytes.Length == 0)
                {
                    if (allowEmpty) return true;
                    bytes = null;
                    reason = "文件为空";
                    return false;
                }

                return true;
            }
            catch (FileTooLargeException)
            {
                bytes = null;
                reason = "超过大小上限";
                return false;
            }
            catch (Exception)
            {
                bytes = null;
                reason = "读取失败";
                return false;
            }
        }

        private static byte[] ReadBounded(Stream stream, int maxBytes)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + read > maxBytes)
                        throw new FileTooLargeException();
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }

        private static bool TryGetAttributes(
            string path,
            out FileAttributes attributes)
        {
            attributes = 0;
            try
            {
                attributes = File.GetAttributes(path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasReparsePointInChain(
            string path,
            string stopAt)
        {
            string current = path;
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    if (File.Exists(current) || Directory.Exists(current))
                    {
                        FileAttributes attributes;
                        if (TryGetAttributes(current, out attributes)
                            && (attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            return true;
                        }
                    }

                    if (!string.IsNullOrEmpty(stopAt)
                        && string.Equals(
                            current, stopAt, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    DirectoryInfo parent = Directory.GetParent(current);
                    if (parent == null) break;
                    current = parent.FullName;
                }
                catch (Exception)
                {
                    // 无法证明路径安全时按不安全处理。
                    return true;
                }
            }
            return false;
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
                return false;
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                return true;

            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string MakeRelative(string root, string path)
        {
            if (!IsSameOrInside(path, root)
                || string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.Substring(prefix.Length).Replace('/', '\\');
        }

        private static bool ContainsShaderMarker(byte[] bytes)
        {
            return IndexOfBytesIgnoreCase(bytes, ShaderMarkerAscii) >= 0
                || IndexOfBytesIgnoreCase(bytes, ShaderMarkerUtf16) >= 0;
        }

        private static int IndexOfBytesIgnoreCase(byte[] haystack, byte[] needle)
        {
            if (haystack == null || needle == null || needle.Length == 0)
                return -1;
            int last = haystack.Length - needle.Length;
            for (int i = 0; i <= last; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (ToLowerAscii(haystack[i + j]) != ToLowerAscii(needle[j]))
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        private static byte ToLowerAscii(byte value)
        {
            return value >= (byte)'A' && value <= (byte)'Z'
                ? (byte)(value + ('a' - 'A'))
                : value;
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

        private static void AddDiagnostic(
            IList<string> diagnostics,
            string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            foreach (string existing in diagnostics)
            {
                if (string.Equals(existing, message, StringComparison.Ordinal))
                    return;
            }
            diagnostics.Add(message);
        }

        private static ManifestCandidateScanResult CreateResult(
            IDictionary<string, CandidateBuilder> builders,
            IList<string> diagnostics)
        {
            var candidates = new List<ManifestCandidate>();
            foreach (CandidateBuilder builder in builders.Values)
                candidates.Add(builder.Build());
            candidates.Sort(delegate(ManifestCandidate left, ManifestCandidate right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(
                    left.RelativePath, right.RelativePath);
            });
            var sortedDiagnostics = new List<string>(diagnostics);
            sortedDiagnostics.Sort(StringComparer.OrdinalIgnoreCase);
            return new ManifestCandidateScanResult(candidates, sortedDiagnostics);
        }

        private sealed class FileTooLargeException : IOException
        {
        }

        private sealed class ManifestFileRef
        {
            public string FullPath { get; private set; }
            public string RelativePath { get; private set; }

            public ManifestFileRef(string fullPath, string relativePath)
            {
                FullPath = fullPath;
                RelativePath = relativePath;
            }
        }

        private sealed class CandidateBuilder
        {
            private readonly SortedSet<string> _basis =
                new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            public string RelativePath { get; private set; }
            public long SizeBytes { get; private set; }
            public string Sha256 { get; private set; }

            public CandidateBuilder(
                string relativePath,
                long sizeBytes,
                string sha256)
            {
                RelativePath = relativePath;
                SizeBytes = sizeBytes;
                Sha256 = sha256;
            }

            public void AddBasis(string basis)
            {
                if (!string.IsNullOrEmpty(basis)) _basis.Add(basis);
            }

            public ManifestCandidate Build()
            {
                var text = new StringBuilder();
                foreach (string item in _basis)
                {
                    if (text.Length > 0) text.Append(" | ");
                    text.Append(item);
                }
                return new ManifestCandidate(
                    RelativePath,
                    SizeBytes,
                    Sha256,
                    text.ToString());
            }
        }
    }

    /// <summary>
    /// 一个 manifest 候选。只有相对路径、大小、哈希和来源依据，
    /// 没有“已获准/可执行”字段。
    /// </summary>
    public sealed class ManifestCandidate
    {
        internal ManifestCandidate(
            string relativePath,
            long sizeBytes,
            string sha256,
            string sourceBasis)
        {
            RelativePath = relativePath;
            SizeBytes = sizeBytes;
            Sha256 = sha256;
            SourceBasis = sourceBasis;
        }

        public string RelativePath { get; private set; }
        public long SizeBytes { get; private set; }
        public string Sha256 { get; private set; }
        public string SourceBasis { get; private set; }
    }

    /// <summary>
    /// 只读扫描结果。Candidates 仍需人工确认白名单；本结果不表示获准执行。
    /// </summary>
    public sealed class ManifestCandidateScanResult
    {
        private readonly IReadOnlyList<ManifestCandidate> _candidates;
        private readonly IReadOnlyList<string> _diagnostics;

        internal ManifestCandidateScanResult(
            IList<ManifestCandidate> candidates,
            IList<string> diagnostics)
        {
            _candidates = (candidates == null
                ? new List<ManifestCandidate>()
                : new List<ManifestCandidate>(candidates)).AsReadOnly();
            _diagnostics = (diagnostics == null
                ? new List<string>()
                : new List<string>(diagnostics)).AsReadOnly();
        }

        public IReadOnlyList<ManifestCandidate> Candidates
        {
            get { return _candidates; }
        }

        public IReadOnlyList<string> Diagnostics
        {
            get { return _diagnostics; }
        }

        public bool HasCandidates
        {
            get { return _candidates.Count > 0; }
        }
    }
}
