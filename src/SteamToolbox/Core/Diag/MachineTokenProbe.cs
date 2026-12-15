using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// C5：只读定位 config.vdf 中的 RememberedMachineID 标量，并只从 JWT payload
    /// 读取 exp 元数据。不验证签名、不联网、不输出原始 token/payload。
    /// </summary>
    public static class MachineTokenProbe
    {
        public const string C5ItemId = "C5";
        public const string C5ItemName = "设备令牌记录（RememberedMachineID）";

        private const string Group = "配置与痕迹";
        private const string ConfigRelative = @"config\config.vdf";
        private const string TargetKey = "RememberedMachineID";
        private const int MaxPayloadChars = 64 * 1024;
        private const int MaxTokenChars = 256 * 1024;

        public static CheckItem ProbeC5(string steamRoot)
        {
            var item = new CheckItem(C5ItemId, C5ItemName, Group, false);
            item.App = Applicability.Applicable;
            item.Expected = null;
            item.Evi = Evidence.Unknown;

            string text;
            VdfReadResult read = ConfigFileProbe.ReadText(steamRoot, ConfigRelative, out text);
            switch (read.Status)
            {
                case VdfReadStatus.Ok:
                    break;
                case VdfReadStatus.Missing:
                    return Verified(item, CheckResult.Absent, "config.vdf 不存在");
                case VdfReadStatus.Malformed:
                    return Unknown(item, "config.vdf 语法损坏");
                case VdfReadStatus.Unsupported:
                    return Unknown(item, "未支持指令（#base/#include/条件），无法安全判定");
                case VdfReadStatus.TooLarge:
                    return Unknown(item, "文件超过读取上限");
                case VdfReadStatus.TooDeep:
                    return Unknown(item, "嵌套深度超过上限");
                case VdfReadStatus.RootUnavailable:
                    return Unknown(item, "根目录不可用");
                case VdfReadStatus.IoError:
                    return Unknown(item, "config.vdf 不可读");
                default:
                    return Unknown(item, "读取失败");
            }

            VdfKeyScanResult scan = VdfKeyScanner.Scan(
                new StringReader(text), ConfigFileProbe.MaxBytes, TargetKey);
            switch (scan.Status)
            {
                case VdfReadStatus.Ok:
                    break;
                case VdfReadStatus.Malformed:
                    return Unknown(item, "config.vdf 语法损坏");
                case VdfReadStatus.Unsupported:
                    return Unknown(item, "未支持指令（#base/#include/条件），无法安全判定");
                case VdfReadStatus.TooLarge:
                    return Unknown(item, "文件超过读取上限");
                case VdfReadStatus.TooDeep:
                    return Unknown(item, "嵌套深度超过上限");
                default:
                    return Unknown(item, "读取失败");
            }

            if (scan.TargetShapeInvalid)
            {
                return Unknown(item, "RememberedMachineID 结构无法识别");
            }
            if (scan.Values.Count == 0)
            {
                return Verified(item, CheckResult.Absent, "未发现 RememberedMachineID 记录");
            }

            int parsed = 0;
            int expired = 0;
            int unavailable = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (string token in scan.Values)
            {
                long exp;
                if (!TryReadExp(token, out exp))
                {
                    unavailable++;
                    continue;
                }
                parsed++;
                if (exp <= now) expired++;
            }

            item.Result = CheckResult.Present;
            item.Evi = Evidence.Inferred;
            var basis = new StringBuilder();
            basis.Append("RememberedMachineID 记录 ")
                .Append(scan.Values.Count.ToString(CultureInfo.InvariantCulture))
                .Append(" 条（存在性已核实）；exp 元数据可解析 ")
                .Append(parsed.ToString(CultureInfo.InvariantCulture))
                .Append(" 条");
            if (parsed > 0)
            {
                basis.Append("（已过期 ")
                    .Append(expired.ToString(CultureInfo.InvariantCulture))
                    .Append(" 条）");
            }
            if (unavailable > 0)
            {
                basis.Append("；exp 元数据不可用 ")
                    .Append(unavailable.ToString(CultureInfo.InvariantCulture))
                    .Append(" 条");
            }
            basis.Append("；有效性未联网验证");
            item.Basis = basis.ToString();
            return item;
        }

        /// <summary>
        /// 仅解析 JWT payload 的 exp 数值；不验证 header、签名、issuer 或网络状态。
        /// 返回 false 只表示“没有可取得的 exp 元数据”，不表示令牌无效。
        /// </summary>
        internal static bool TryReadExp(string token, out long exp)
        {
            exp = 0;
            if (string.IsNullOrEmpty(token) || token.Length > MaxTokenChars) return false;

            string[] parts = token.Split('.');
            if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0)
            {
                return false;
            }

            byte[] payloadBytes;
            if (!TryDecodeBase64Url(parts[1], out payloadBytes)
                || payloadBytes.Length == 0
                || payloadBytes.Length > MaxPayloadChars)
            {
                return false;
            }

            string json;
            try
            {
                json = new UTF8Encoding(false, true).GetString(payloadBytes);
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }

            object payload;
            try
            {
                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = MaxPayloadChars;
                payload = serializer.DeserializeObject(json);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (OverflowException)
            {
                return false;
            }

            var map = payload as IDictionary<string, object>;
            if (map == null) return false;

            object rawExp;
            if (!map.TryGetValue("exp", out rawExp)) return false;
            if (!TryConvertIntegral(rawExp, out exp)) return false;

            try
            {
                DateTimeOffset.FromUnixTimeSeconds(exp);
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
            return true;
        }

        private static bool TryDecodeBase64Url(string text, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(text) || text.Length > MaxPayloadChars) return false;

            var builder = new StringBuilder(text.Length + 3);
            foreach (char c in text)
            {
                if (c >= 'A' && c <= 'Z') builder.Append(c);
                else if (c >= 'a' && c <= 'z') builder.Append(c);
                else if (c >= '0' && c <= '9') builder.Append(c);
                else if (c == '-') builder.Append('+');
                else if (c == '_') builder.Append('/');
                else return false;
            }

            switch (builder.Length % 4)
            {
                case 0:
                    break;
                case 2:
                    builder.Append("==");
                    break;
                case 3:
                    builder.Append('=');
                    break;
                default:
                    return false;
            }

            try
            {
                bytes = Convert.FromBase64String(builder.ToString());
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static bool TryConvertIntegral(object raw, out long value)
        {
            value = 0;
            if (raw is int) { value = (int)raw; return true; }
            if (raw is long) { value = (long)raw; return true; }
            if (raw is short) { value = (short)raw; return true; }
            if (raw is sbyte) { value = (sbyte)raw; return true; }
            if (raw is byte) { value = (byte)raw; return true; }
            if (raw is ushort) { value = (ushort)raw; return true; }
            if (raw is uint) { value = (uint)raw; return true; }
            if (raw is ulong)
            {
                ulong unsigned = (ulong)raw;
                if (unsigned > long.MaxValue) return false;
                value = (long)unsigned;
                return true;
            }
            if (raw is decimal)
            {
                decimal number = (decimal)raw;
                if (number != decimal.Truncate(number)
                    || number < long.MinValue || number > long.MaxValue)
                {
                    return false;
                }
                value = (long)number;
                return true;
            }
            if (raw is double)
            {
                double number = (double)raw;
                if (double.IsNaN(number) || double.IsInfinity(number)
                    || Math.Truncate(number) != number
                    || number < long.MinValue || number > long.MaxValue)
                {
                    return false;
                }
                value = (long)number;
                return true;
            }
            if (raw is float)
            {
                float number = (float)raw;
                if (float.IsNaN(number) || float.IsInfinity(number)
                    || Math.Truncate(number) != number
                    || number < long.MinValue || number > long.MaxValue)
                {
                    return false;
                }
                value = (long)number;
                return true;
            }
            return false;
        }

        private static CheckItem Verified(CheckItem item, CheckResult result, string basis)
        {
            item.Result = result;
            item.Evi = Evidence.Verified;
            item.Basis = basis;
            return item;
        }

        private static CheckItem Unknown(CheckItem item, string basis)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = basis;
            return item;
        }
    }
}
