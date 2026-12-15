using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SteamToolbox.Core.Diag
{
    internal enum VdfReadStatus
    {
        Ok,
        Missing,
        Malformed,
        Unsupported,
        TooLarge,
        TooDeep,
        IoError,
        RootUnavailable
    }

    internal sealed class VdfReadResult
    {
        public VdfReadStatus Status;
        public int UserCount;
        public bool UsersFound;
        public bool UsersShapeInvalid;
        public long? LatestTimestamp;
        // A1 只保留聚合事实：不保存账号名、SteamID 或原始键值。
        public int MostRecentAccountCount;
        public bool MostRecentFound;
        public bool MostRecentShapeInvalid;
        public bool MostRecentWithoutTimestamp;
        public string Reason;
    }

    internal sealed class VdfParseException : Exception
    {
        public VdfReadStatus Status { get; private set; }

        public VdfParseException(VdfReadStatus status, string message) : base(message)
        {
            Status = status;
        }
    }

    internal enum VdfTokenKind
    {
        Word,
        OpenBrace,
        CloseBrace,
        End
    }

    internal struct VdfToken
    {
        public VdfTokenKind Kind;
        public string Text;

        public VdfToken(VdfTokenKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }
    }

    /// <summary>
    /// 有界、只读的 KV1/VDF 流式语法检查器。
    /// 不保存键值字典，不读取 #base/#include 指向的外部文件。
    /// </summary>
    internal sealed class VdfLexer
    {
        private readonly TextReader _reader;
        private readonly int _maxChars;
        private int _charsRead;
        private int _pushback = -1;

        public VdfLexer(TextReader reader, int maxChars)
        {
            _reader = reader;
            _maxChars = maxChars;
        }

        public VdfToken Next()
        {
            while (true)
            {
                int c = ReadChar();
                if (c < 0) return new VdfToken(VdfTokenKind.End, null);
                if (c == '\uFEFF' || char.IsWhiteSpace((char)c)) continue;

                if (c == '/')
                {
                    int next = ReadChar();
                    if (next == '/')
                    {
                        SkipLine();
                        continue;
                    }
                    if (next >= 0) _pushback = next;
                    return ReadBare('/');
                }

                if (c == '{') return new VdfToken(VdfTokenKind.OpenBrace, null);
                if (c == '}') return new VdfToken(VdfTokenKind.CloseBrace, null);
                if (c == '"') return ReadQuoted();
                if (c == '#' || c == '[')
                {
                    throw new VdfParseException(
                        VdfReadStatus.Unsupported, "未支持指令或条件语法");
                }
                return ReadBare((char)c);
            }
        }

        private void SkipLine()
        {
            while (true)
            {
                int c = ReadChar();
                if (c < 0 || c == '\n' || c == '\r') return;
            }
        }

        private VdfToken ReadQuoted()
        {
            var sb = new StringBuilder();
            while (true)
            {
                int c = ReadChar();
                if (c < 0)
                {
                    throw new VdfParseException(VdfReadStatus.Malformed, "引号未闭合");
                }
                if (c == '"')
                {
                    return new VdfToken(VdfTokenKind.Word, sb.ToString());
                }
                if (c == '\\')
                {
                    int next = ReadChar();
                    if (next < 0)
                    {
                        throw new VdfParseException(VdfReadStatus.Malformed, "转义未闭合");
                    }
                    if (next == '"' || next == '\\')
                    {
                        sb.Append((char)next);
                    }
                    else
                    {
                        sb.Append('\\').Append((char)next);
                    }
                    continue;
                }
                sb.Append((char)c);
            }
        }

        private VdfToken ReadBare(char first)
        {
            var sb = new StringBuilder();
            sb.Append(first);
            while (true)
            {
                int c = ReadChar();
                if (c < 0) break;
                if (c == '[' || c == '#')
                {
                    throw new VdfParseException(
                        VdfReadStatus.Unsupported, "未支持指令或条件语法");
                }
                if (c == '"')
                {
                    throw new VdfParseException(
                        VdfReadStatus.Malformed, "裸词中出现引号");
                }
                if (c == '/')
                {
                    int next = ReadChar();
                    if (next == '/')
                    {
                        SkipLine();
                        break;
                    }
                    sb.Append('/');
                    if (next < 0) break;
                    if (next == '[' || next == '#')
                    {
                        throw new VdfParseException(
                            VdfReadStatus.Unsupported, "未支持指令或条件语法");
                    }
                    if (next == '"')
                    {
                        throw new VdfParseException(
                            VdfReadStatus.Malformed, "裸词中出现引号");
                    }
                    if (char.IsWhiteSpace((char)next) || next == '{' || next == '}')
                    {
                        _pushback = next;
                        break;
                    }
                    sb.Append((char)next);
                    continue;
                }
                if (char.IsWhiteSpace((char)c) || c == '{' || c == '}')
                {
                    _pushback = c;
                    break;
                }
                sb.Append((char)c);
            }
            return new VdfToken(VdfTokenKind.Word, sb.ToString());
        }

        private int ReadChar()
        {
            if (_pushback >= 0)
            {
                int c = _pushback;
                _pushback = -1;
                return c;
            }

            int read = _reader.Read();
            if (read >= 0)
            {
                _charsRead++;
                if (_charsRead > _maxChars)
                {
                    throw new VdfParseException(
                        VdfReadStatus.TooLarge, "文件超过读取上限");
                }
            }
            return read;
        }
    }

    internal sealed class VdfParser
    {
        public const int MaxDepth = 64;

        private enum Context
        {
            Root,
            Users,
            Account,
            Normal
        }

        private readonly VdfLexer _lexer;
        private VdfToken _lookahead;
        private bool _hasLookahead;
        private int _userCount;
        private bool _usersFound;
        private bool _usersShapeInvalid;
        private long? _latestTimestamp;
        private int _mostRecentAccountCount;
        private bool _mostRecentFound;
        private bool _mostRecentShapeInvalid;
        private bool _mostRecentWithoutTimestamp;
        private bool _accountMostRecentSeen;
        private bool _accountMostRecent;
        private bool _accountTimestampValid;
        private bool _accountTimestampSeen;
        private bool _accountTimestampInvalid;

        private VdfParser(TextReader reader, int maxChars)
        {
            _lexer = new VdfLexer(reader, maxChars);
        }

        public static VdfReadResult Parse(TextReader reader, int maxChars)
        {
            var parser = new VdfParser(reader, maxChars);
            try
            {
                parser.ParseRoot();
                return new VdfReadResult
                {
                    Status = VdfReadStatus.Ok,
                    UserCount = parser._userCount,
                    UsersFound = parser._usersFound,
                    UsersShapeInvalid = parser._usersShapeInvalid,
                    LatestTimestamp = parser._latestTimestamp,
                    MostRecentAccountCount = parser._mostRecentAccountCount,
                    MostRecentFound = parser._mostRecentFound,
                    MostRecentShapeInvalid = parser._mostRecentShapeInvalid,
                    MostRecentWithoutTimestamp = parser._mostRecentWithoutTimestamp
                };
            }
            catch (VdfParseException ex)
            {
                return new VdfReadResult { Status = ex.Status, Reason = ex.Message };
            }
        }

        private void ParseRoot()
        {
            VdfToken first = Peek();
            if (first.Kind == VdfTokenKind.End) return;

            if (first.Kind == VdfTokenKind.OpenBrace)
            {
                Take();
                ParseEntries(1, Context.Root, true);
                if (Peek().Kind != VdfTokenKind.End)
                {
                    throw Malformed("根对象后存在多余内容");
                }
                return;
            }

            ParseEntries(0, Context.Root, false);
        }

        private void ParseEntries(int depth, Context context, bool expectClose)
        {
            while (true)
            {
                VdfToken token = Peek();
                if (token.Kind == VdfTokenKind.End)
                {
                    if (expectClose) throw Malformed("对象缺少右花括号");
                    return;
                }
                if (token.Kind == VdfTokenKind.CloseBrace)
                {
                    if (!expectClose) throw Malformed("根对象出现多余右花括号");
                    Take();
                    return;
                }
                if (token.Kind != VdfTokenKind.Word)
                {
                    throw Malformed("期望键名");
                }

                string key = Take().Text;
                if (context == Context.Root && key == "users")
                {
                    ParseUsersRoot(depth);
                }
                else if (context == Context.Users)
                {
                    ParseUsersEntry(depth, key);
                }
                else if (context == Context.Account)
                {
                    ParseAccountEntry(depth, key);
                }
                else
                {
                    ParseValue(depth);
                }
            }
        }

        private void ParseUsersRoot(int depth)
        {
            VdfToken value = Take();
            if (value.Kind == VdfTokenKind.Word)
            {
                _usersShapeInvalid = true;
                return;
            }
            if (value.Kind == VdfTokenKind.OpenBrace)
            {
                _usersFound = true;
                CheckDepth(depth);
                ParseEntries(depth + 1, Context.Users, true);
                return;
            }
            throw Malformed("users 期望对象或值");
        }

        private void ParseUsersEntry(int depth, string key)
        {
            VdfToken value = Take();
            if (value.Kind == VdfTokenKind.Word) return;
            if (value.Kind == VdfTokenKind.OpenBrace)
            {
                bool numericAccount = IsNumericKey(key);
                if (numericAccount)
                {
                    _userCount++;
                    _accountMostRecentSeen = false;
                    _accountMostRecent = false;
                    _accountTimestampValid = false;
                    _accountTimestampSeen = false;
                    _accountTimestampInvalid = false;
                }
                CheckDepth(depth);
                ParseEntries(
                    depth + 1, numericAccount ? Context.Account : Context.Normal, true);
                if (numericAccount) FinishAccount();
                return;
            }
            throw Malformed("users 条目期望对象或值");
        }

        private void ParseAccountEntry(int depth, string key)
        {
            VdfToken value = Take();
            if (key == "Timestamp")
            {
                if (_accountTimestampSeen) _accountTimestampInvalid = true;
                _accountTimestampSeen = true;
                if (value.Kind == VdfTokenKind.Word)
                {
                    long timestamp;
                    if (TryParseUnixTimestamp(value.Text, out timestamp))
                    {
                        _accountTimestampValid = true;
                        if (!_latestTimestamp.HasValue || timestamp > _latestTimestamp.Value)
                        {
                            _latestTimestamp = timestamp;
                        }
                    }
                    else
                    {
                        _accountTimestampInvalid = true;
                    }
                    return;
                }

                if (value.Kind == VdfTokenKind.OpenBrace)
                {
                    _accountTimestampInvalid = true;
                    CheckDepth(depth);
                    ParseEntries(depth + 1, Context.Normal, true);
                    return;
                }
                throw Malformed("账号条目期望值或对象");
            }

            if (key == "MostRecent")
            {
                _mostRecentFound = true;
                if (_accountMostRecentSeen) _mostRecentShapeInvalid = true;
                _accountMostRecentSeen = true;

                if (value.Kind == VdfTokenKind.Word)
                {
                    if (value.Text == "1")
                    {
                        _accountMostRecent = true;
                    }
                    else if (value.Text != "0")
                    {
                        _mostRecentShapeInvalid = true;
                    }
                    return;
                }

                if (value.Kind == VdfTokenKind.OpenBrace)
                {
                    _mostRecentShapeInvalid = true;
                    CheckDepth(depth);
                    ParseEntries(depth + 1, Context.Normal, true);
                    return;
                }
                throw Malformed("账号条目期望值或对象");
            }

            if (value.Kind == VdfTokenKind.Word) return;
            if (value.Kind == VdfTokenKind.OpenBrace)
            {
                CheckDepth(depth);
                ParseEntries(depth + 1, Context.Normal, true);
                return;
            }
            throw Malformed("账号条目期望值或对象");
        }

        private void FinishAccount()
        {
            if (_accountMostRecent)
            {
                _mostRecentAccountCount++;
                if (!_accountTimestampValid || _accountTimestampInvalid)
                    _mostRecentWithoutTimestamp = true;
            }
        }

        private void ParseValue(int depth)
        {
            VdfToken value = Take();
            if (value.Kind == VdfTokenKind.Word) return;
            if (value.Kind == VdfTokenKind.OpenBrace)
            {
                CheckDepth(depth);
                ParseEntries(depth + 1, Context.Normal, true);
                return;
            }
            throw Malformed("期望值或对象");
        }

        private void CheckDepth(int depth)
        {
            if (depth >= MaxDepth)
            {
                throw new VdfParseException(VdfReadStatus.TooDeep, "嵌套深度超过上限");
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

        private static bool IsNumericKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            foreach (char c in key)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        private static bool TryParseUnixTimestamp(string text, out long timestamp)
        {
            timestamp = 0;
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
            {
                if (c < '0' || c > '9') return false;
            }
            if (!long.TryParse(
                text, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp))
            {
                return false;
            }
            try
            {
                DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime();
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        private static VdfParseException Malformed(string reason)
        {
            return new VdfParseException(VdfReadStatus.Malformed, reason);
        }
    }
}
