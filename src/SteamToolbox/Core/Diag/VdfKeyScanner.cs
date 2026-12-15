using System;
using System.Collections.Generic;
using System.IO;

namespace SteamToolbox.Core.Diag
{
    internal sealed class VdfKeyScanResult
    {
        public VdfReadStatus Status;
        public List<string> Values = new List<string>();
        public bool TargetShapeInvalid;
        public string Reason;
    }

    /// <summary>
    /// 有界、只读的 VDF 标量收集器。复用 VdfLexer，不解释 #base/#include，
    /// 只收集指定键的标量值；目标键若为对象则明确标记结构不可识别。
    /// </summary>
    internal sealed class VdfKeyScanner
    {
        public const int MaxDepth = 64;

        private readonly VdfLexer _lexer;
        private readonly string _targetKey;
        private readonly List<string> _values = new List<string>();
        private VdfToken _lookahead;
        private bool _hasLookahead;
        private bool _targetShapeInvalid;

        private VdfKeyScanner(TextReader reader, int maxChars, string targetKey)
        {
            _lexer = new VdfLexer(reader, maxChars);
            _targetKey = targetKey;
        }

        public static VdfKeyScanResult Scan(TextReader reader, int maxChars, string targetKey)
        {
            var scanner = new VdfKeyScanner(reader, maxChars, targetKey);
            try
            {
                scanner.ParseRoot();
                return new VdfKeyScanResult
                {
                    Status = VdfReadStatus.Ok,
                    Values = scanner._values,
                    TargetShapeInvalid = scanner._targetShapeInvalid
                };
            }
            catch (VdfParseException ex)
            {
                return new VdfKeyScanResult
                {
                    Status = ex.Status,
                    Reason = ex.Message
                };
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
                    throw Malformed("根对象后存在多余内容");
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
                VdfToken value = Take();
                if (value.Kind == VdfTokenKind.Word)
                {
                    if (string.Equals(key, _targetKey, StringComparison.Ordinal))
                    {
                        _values.Add(value.Text);
                    }
                    continue;
                }

                if (value.Kind == VdfTokenKind.OpenBrace)
                {
                    if (string.Equals(key, _targetKey, StringComparison.Ordinal))
                    {
                        _targetShapeInvalid = true;
                    }
                    CheckDepth(depth);
                    ParseEntries(depth + 1, true);
                    continue;
                }

                throw Malformed("键值期望标量或对象");
            }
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

        private static VdfParseException Malformed(string reason)
        {
            return new VdfParseException(VdfReadStatus.Malformed, reason);
        }
    }
}
