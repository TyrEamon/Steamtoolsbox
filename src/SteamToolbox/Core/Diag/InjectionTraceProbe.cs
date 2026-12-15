using System;
using System.IO;
using System.Security;
using System.Text;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// C2 注入痕迹的只读有界扫描。只读传入 steamRoot 下的 config\config.vdf，
    /// 不追随 #include/#base，不创建测试文件，不修改 ACL，不写盘。
    /// </summary>
    public static class InjectionTraceProbe
    {
        public const string C2ItemId = "C2";
        public const string C2ItemName = "注入痕迹（2868840|2868841 等 ID 命中）";

        private const string Group = "配置与痕迹";
        private const string ConfigRelative = @"config\config.vdf";
        private const string HistoryKey = "DownloadsStoreRecentlyCompleted";
        private const string FirstId = "2868840";
        private const string SecondId = "2868841";

        public static CheckItem ProbeC2(string steamRoot)
        {
            var item = new CheckItem(C2ItemId, C2ItemName, Group, true);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;

            TraceResult result = Read(steamRoot);
            switch (result.Status)
            {
                case TraceStatus.Ok:
                    if (result.Hits > 0)
                    {
                        Verified(item, CheckResult.Present,
                            "命中 " + result.Hits + " 处注入痕迹");
                    }
                    else
                    {
                        Verified(item, CheckResult.Absent, "未见注入痕迹（0 处）");
                    }
                    break;

                case TraceStatus.Missing:
                    Verified(item, CheckResult.Absent,
                        "配置文件不存在，未见注入痕迹");
                    break;

                case TraceStatus.Malformed:
                    Unknown(item, "配置文件语法损坏，无法安全判定");
                    break;

                case TraceStatus.Unsupported:
                    Unknown(item, "配置文件含未支持结构，无法安全判定");
                    break;

                case TraceStatus.TooLarge:
                    Unknown(item, "配置文件超过读取上限");
                    break;

                case TraceStatus.TooDeep:
                    Unknown(item, "配置文件嵌套过深");
                    break;

                case TraceStatus.NotFile:
                    Unknown(item, "同名路径不是文件");
                    break;

                case TraceStatus.UnsafeHistory:
                    Unknown(item, "下载历史结构无法安全识别");
                    break;

                case TraceStatus.AccessDenied:
                    Unknown(item, "无权限读取配置文件");
                    break;

                case TraceStatus.InvalidEncoding:
                    Unknown(item, "配置文件不是有效 UTF-8");
                    break;

                case TraceStatus.IoError:
                    Unknown(item, "配置文件无法读取");
                    break;

                case TraceStatus.RootUnavailable:
                    Unknown(item, "Steam 根目录不可用");
                    break;

                case TraceStatus.RootAccessDenied:
                    Unknown(item, "无权限读取 Steam 根目录");
                    break;

                default:
                    Unknown(item, "配置文件无法读取");
                    break;
            }

            return item;
        }

        private static void Verified(CheckItem item, CheckResult result, string basis)
        {
            item.Result = result;
            item.Evi = Evidence.Verified;
            item.Basis = basis;
        }

        private static void Unknown(CheckItem item, string basis)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = basis;
        }

        private static TraceResult Read(string steamRoot)
        {
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Fail(TraceStatus.RootUnavailable);
            }

            string rootReason;
            if (!TryCheckRoot(steamRoot, out rootReason))
            {
                return Fail(rootReason == "无权限读取 Steam 根目录"
                    ? TraceStatus.RootAccessDenied
                    : TraceStatus.RootUnavailable);
            }

            string path;
            string pathReason;
            if (!TryCombine(steamRoot, ConfigRelative, out path, out pathReason))
            {
                return Fail(pathReason == "无权限构造探测路径"
                    ? TraceStatus.RootAccessDenied
                    : TraceStatus.RootUnavailable);
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return Fail(TraceStatus.NotFile);
                }

                long length = new FileInfo(path).Length;
                if (length > ConfigFileProbe.MaxBytes)
                {
                    return Fail(TraceStatus.TooLarge);
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(
                    stream, new UTF8Encoding(false, true), true))
                {
                    var scanner = new TraceScanner(reader, ConfigFileProbe.MaxBytes);
                    return scanner.Scan();
                }
            }
            catch (FileNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(TraceStatus.Missing);
                }
                return Fail(TraceStatus.RootUnavailable);
            }
            catch (DirectoryNotFoundException)
            {
                string reason;
                if (TryCheckRoot(steamRoot, out reason))
                {
                    return Fail(TraceStatus.Missing);
                }
                return Fail(TraceStatus.RootUnavailable);
            }
            catch (DecoderFallbackException)
            {
                return Fail(TraceStatus.InvalidEncoding);
            }
            catch (UnauthorizedAccessException)
            {
                return Fail(TraceStatus.AccessDenied);
            }
            catch (SecurityException)
            {
                return Fail(TraceStatus.AccessDenied);
            }
            catch (PathTooLongException)
            {
                return Fail(TraceStatus.IoError);
            }
            catch (NotSupportedException)
            {
                return Fail(TraceStatus.IoError);
            }
            catch (IOException)
            {
                return Fail(TraceStatus.IoError);
            }
            catch (ArgumentException)
            {
                return Fail(TraceStatus.IoError);
            }
        }

        private static bool TryCheckRoot(string root, out string reason)
        {
            reason = null;
            try
            {
                FileAttributes attributes = File.GetAttributes(root);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    reason = "Steam 根路径不是目录";
                    return false;
                }
                return true;
            }
            catch (FileNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                reason = "Steam 根目录不存在";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                reason = "无权限读取 Steam 根目录";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限读取 Steam 根目录";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "Steam 根路径过长";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "Steam 根路径格式不受支持";
                return false;
            }
            catch (IOException)
            {
                reason = "读取 Steam 根目录失败";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "Steam 根路径无效";
                return false;
            }
        }

        private static bool TryCombine(
            string root, string relativePath, out string path, out string reason)
        {
            path = null;
            reason = null;
            try
            {
                path = Path.Combine(root, relativePath);
                return true;
            }
            catch (ArgumentException)
            {
                reason = "探测路径无效";
                return false;
            }
            catch (NotSupportedException)
            {
                reason = "探测路径格式不受支持";
                return false;
            }
            catch (PathTooLongException)
            {
                reason = "探测路径过长";
                return false;
            }
            catch (SecurityException)
            {
                reason = "无权限构造探测路径";
                return false;
            }
        }

        private static TraceResult Fail(TraceStatus status)
        {
            return new TraceResult { Status = status };
        }

        private sealed class TraceScanner
        {
            private readonly VdfLexer _lexer;
            private VdfToken _lookahead;
            private bool _hasLookahead;
            private int _hits;

            public TraceScanner(TextReader reader, int maxChars)
            {
                _lexer = new VdfLexer(reader, maxChars);
            }

            public TraceResult Scan()
            {
                try
                {
                    ParseRoot();
                    return new TraceResult { Status = TraceStatus.Ok, Hits = _hits };
                }
                catch (VdfParseException ex)
                {
                    return Fail(MapStatus(ex.Status));
                }
                catch (UnsafeHistoryException)
                {
                    return Fail(TraceStatus.UnsafeHistory);
                }
            }

            private void ParseRoot()
            {
                VdfToken first = Peek();
                if (first.Kind == VdfTokenKind.End) return;

                if (first.Kind == VdfTokenKind.OpenBrace)
                {
                    Take();
                    ParseEntries(1, true);
                    if (Peek().Kind != VdfTokenKind.End)
                    {
                        throw Malformed();
                    }
                    return;
                }

                ParseEntries(0, false);
            }

            private void ParseEntries(int depth, bool expectClose)
            {
                while (true)
                {
                    VdfToken token = Peek();
                    if (token.Kind == VdfTokenKind.End)
                    {
                        if (expectClose) throw Malformed();
                        return;
                    }
                    if (token.Kind == VdfTokenKind.CloseBrace)
                    {
                        if (!expectClose) throw Malformed();
                        Take();
                        return;
                    }
                    if (token.Kind != VdfTokenKind.Word)
                    {
                        throw Malformed();
                    }

                    string key = Take().Text;
                    _hits += CountIds(key);

                    VdfToken value = Take();
                    if (value.Kind == VdfTokenKind.Word)
                    {
                        // 历史键的值整段跳过，不把其中的 ID 当成注入痕迹。
                        if (string.Equals(key, HistoryKey, StringComparison.OrdinalIgnoreCase)) continue;
                        _hits += CountIds(value.Text);
                    }
                    else if (value.Kind == VdfTokenKind.OpenBrace)
                    {
                        // 历史键不是单值字符串时，不能安全区分历史与注入，统一 Unknown。
                        if (string.Equals(key, HistoryKey, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new UnsafeHistoryException();
                        }
                        CheckDepth(depth);
                        ParseEntries(depth + 1, true);
                    }
                    else
                    {
                        throw Malformed();
                    }
                }
            }

            private void CheckDepth(int depth)
            {
                if (depth >= VdfParser.MaxDepth)
                {
                    throw new VdfParseException(
                        VdfReadStatus.TooDeep, "嵌套深度超过上限");
                }
            }

            private VdfToken Peek()
            {
                if (!_hasLookahead)
                {
                    _lookahead = _lexer.Next();
                    _hasLookahead = true;
                }
                return _lookahead;
            }

            private VdfToken Take()
            {
                VdfToken token = Peek();
                _hasLookahead = false;
                return token;
            }

            private static VdfParseException Malformed()
            {
                return new VdfParseException(VdfReadStatus.Malformed, "VDF 语法损坏");
            }

            private static TraceStatus MapStatus(VdfReadStatus status)
            {
                switch (status)
                {
                    case VdfReadStatus.Malformed: return TraceStatus.Malformed;
                    case VdfReadStatus.Unsupported: return TraceStatus.Unsupported;
                    case VdfReadStatus.TooLarge: return TraceStatus.TooLarge;
                    case VdfReadStatus.TooDeep: return TraceStatus.TooDeep;
                    default: return TraceStatus.IoError;
                }
            }
        }

        private sealed class UnsafeHistoryException : Exception
        {
        }

        private enum TraceStatus
        {
            Ok,
            Missing,
            Malformed,
            Unsupported,
            TooLarge,
            TooDeep,
            NotFile,
            UnsafeHistory,
            AccessDenied,
            InvalidEncoding,
            IoError,
            RootUnavailable,
            RootAccessDenied
        }

        private sealed class TraceResult
        {
            public TraceStatus Status;
            public int Hits;
        }

        private static int CountIds(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            int count = 0;
            int lastStart = text.Length - FirstId.Length;
            for (int i = 0; i <= lastStart; i++)
            {
                if (!IsDigit(text[i])) continue;
                if (i > 0 && IsDigit(text[i - 1])) continue;

                int next = i + FirstId.Length;
                if (next < text.Length && IsDigit(text[next])) continue;

                if (Matches(text, i, FirstId) || Matches(text, i, SecondId))
                {
                    count++;
                    i = next - 1;
                }
            }
            return count;
        }

        private static bool Matches(string text, int index, string value)
        {
            if (index + value.Length > text.Length) return false;
            for (int i = 0; i < value.Length; i++)
            {
                if (text[index + i] != value[i]) return false;
            }
            return true;
        }

        private static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }
    }
}
