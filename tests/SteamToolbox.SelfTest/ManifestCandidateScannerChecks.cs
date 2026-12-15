using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SteamToolbox.Core.Switching;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// manifest 候选扫描器自检。全部在 %TEMP% 的虚构目录中构造；
    /// 不读取真实 Steam 目录，不写回仓库，也不把候选标记为可执行。
    /// </summary>
    internal static class ManifestCandidateScannerChecks
    {
        private const string AppA = "990001";
        private const string AppB = "990002";
        private const string AppC = "990003";
        private const string AppD = "990004";
        private const string AppE = "990005";
        private const string AppF = "990006";
        private const string SecretLuaMarker = "secret-lua-content-marker";

        public static void Run(Action<string, bool, string> check)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-manifest-scan-" + Guid.NewGuid().ToString("N"));
            try
            {
                RunCore((name, passed) => check(name, passed, null), root);
            }
            catch (Exception ex)
            {
                check("manifest 候选扫描自检未处理异常", false, ex.GetType().Name);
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
            string steam = Path.Combine(root, "steam");
            string config = Path.Combine(steam, "config");
            string stLua = Path.Combine(config, "st-plug-in");
            string parkLua = Path.Combine(config, "_st_parked", "lua");
            string rootDepot = Path.Combine(steam, "depotcache");
            string configDepot = Path.Combine(config, "depotcache");

            Directory.CreateDirectory(stLua);
            Directory.CreateDirectory(parkLua);
            Directory.CreateDirectory(rootDepot);
            Directory.CreateDirectory(configDepot);
            File.WriteAllText(
                Path.Combine(root, "outside-steam-sentinel.txt"),
                "must remain unchanged\n");

            byte[] alphaBytes = Utf8("alpha manifest bytes\n");
            byte[] betaBytes = Utf8("beta manifest bytes\n");
            byte[] gammaBytes = Utf8("gamma manifest bytes\n");
            byte[] shaderBytes = Utf8("prefix steam_shader_cache suffix\n");

            File.WriteAllBytes(
                Path.Combine(rootDepot, AppA + "_alpha.manifest"), alphaBytes);
            File.WriteAllBytes(
                Path.Combine(configDepot, AppA + "_beta.manifest"), betaBytes);
            File.WriteAllBytes(
                Path.Combine(configDepot, AppB + "_gamma.manifest"), gammaBytes);
            File.WriteAllBytes(
                Path.Combine(rootDepot, AppC + "_orphan.manifest"),
                Utf8("not referenced by any lua\n"));
            File.WriteAllBytes(
                Path.Combine(rootDepot, AppD + "_shader.manifest"), shaderBytes);
            File.WriteAllBytes(
                Path.Combine(rootDepot, AppE + "_commented.manifest"),
                Utf8("not a real candidate\n"));
            File.WriteAllBytes(
                Path.Combine(rootDepot, AppF + "_shader_case.manifest"),
                Utf8("Steam_Shader_Cache\n"));
            File.WriteAllBytes(
                Path.Combine(rootDepot, "990007.manifest"),
                Utf8("missing underscore\n"));
            File.WriteAllBytes(
                Path.Combine(rootDepot, "notnumeric_value.manifest"),
                Utf8("non numeric prefix\n"));

            File.WriteAllText(
                Path.Combine(stLua, "a.lua"),
                "addappid(" + AppA + ")\n"
                + "-- " + SecretLuaMarker + "\n");
            File.WriteAllText(
                Path.Combine(parkLua, "b.lua"),
                "addappid(" + AppA + ")\n"
                + "addappid(" + AppB + ")\n");
            File.WriteAllText(
                Path.Combine(stLua, "none.lua"),
                "print(\"no ids here\")\n");
            File.WriteAllText(
                Path.Combine(stLua, "bad.lua"),
                "addappid(not-a-number)\n");
            File.WriteAllText(
                Path.Combine(stLua, "shader.lua"),
                "addappid(" + AppD + ")\n");
            File.WriteAllBytes(
                Path.Combine(stLua, "empty.lua"), new byte[0]);
            File.WriteAllText(
                Path.Combine(stLua, "commented.lua"),
                "-- addappid(" + AppE + ")\n"
                + "--[[ addappid(" + AppE + ") ]]\n"
                + "print(\"addappid(" + AppE + ")\")\n"
                + "print([[addappid(" + AppE + ")]])\n");
            File.WriteAllText(
                Path.Combine(stLua, "shader-case.lua"),
                "addappid(" + AppF + ")\n");
            File.WriteAllBytes(
                Path.Combine(stLua, "bad-utf8.lua"),
                new byte[] { 0xFF, 0xFE, 0x00 });
            File.WriteAllText(
                Path.Combine(stLua, "huge.lua"),
                new string('x', ManifestCandidateScanner.MaxLuaBytes + 1));

            SortedDictionary<string, string> before = CaptureTree(root);
            ManifestCandidateScanResult result =
                ManifestCandidateScanner.Scan(steam);
            SortedDictionary<string, string> after = CaptureTree(root);

            check("manifest 扫描：虚构候选数量正确",
                result.Candidates.Count == 3);
            check("manifest 扫描：扫描器不写入、不移动、不删除文件",
                TreeEqual(before, after));

            ManifestCandidate alpha = Find(
                result, @"depotcache\990001_alpha.manifest");
            ManifestCandidate beta = Find(
                result, @"config\depotcache\990001_beta.manifest");
            ManifestCandidate gamma = Find(
                result, @"config\depotcache\990002_gamma.manifest");

            check("manifest 扫描：根 depotcache 候选含大小和 SHA256",
                alpha != null
                && alpha.SizeBytes == alphaBytes.LongLength
                && alpha.Sha256 == Sha(alphaBytes));
            check("manifest 扫描：config depotcache 候选也含大小和 SHA256",
                beta != null
                && beta.SizeBytes == betaBytes.LongLength
                && beta.Sha256 == Sha(betaBytes)
                && gamma != null
                && gamma.SizeBytes == gammaBytes.LongLength
                && gamma.Sha256 == Sha(gammaBytes));
            check("manifest 扫描：同一候选的重复 lua 来源合并但只输出一次",
                alpha != null
                && Contains(alpha.SourceBasis, @"config\st-plug-in\a.lua")
                && Contains(alpha.SourceBasis, @"config\_st_parked\lua\b.lua")
                && CountByPath(result, alpha.RelativePath) == 1);
            check("manifest 扫描：两处 lua 来源和两处 manifest 来源均可识别",
                alpha != null
                && alpha.RelativePath.StartsWith(
                    @"depotcache\", StringComparison.OrdinalIgnoreCase)
                && beta != null
                && beta.RelativePath.StartsWith(
                    @"config\depotcache\", StringComparison.OrdinalIgnoreCase)
                && Contains(beta.SourceBasis, @"config\st-plug-in\a.lua")
                && Contains(beta.SourceBasis, @"config\_st_parked\lua\b.lua")
                && gamma != null
                && Contains(gamma.SourceBasis, @"config\_st_parked\lua\b.lua")
                && Contains(gamma.SourceBasis, "addappid=" + AppB));

            check("manifest 扫描：无 addappid 的 lua 和孤立 manifest 不输出",
                Find(result, @"depotcache\990003_orphan.manifest") == null
                && !HasCandidateWithBasis(result, "none.lua"));
            check("manifest 扫描：不符合 <ID>_*.manifest 的文件不成为候选",
                Find(result, @"depotcache\990007.manifest") == null
                && Find(result, @"depotcache\notnumeric_value.manifest") == null);
            check("manifest 扫描：空 lua 静默跳过",
                !HasDiagnostic(result, "empty.lua"));
            check("manifest 扫描：shader 账本按内容排除",
                Find(result, @"depotcache\990004_shader.manifest") == null
                && HasDiagnostic(result, "shader 账本")
                && HasDiagnostic(result, "990004_shader.manifest"));
            check("manifest 扫描：shader 账本大小写变体也排除",
                Find(result, @"depotcache\990006_shader_case.manifest") == null
                && HasDiagnostic(result, "990006_shader_case.manifest"));
            check("manifest 扫描：注释和字符串里的 addappid 不产生候选",
                Find(result, @"depotcache\990005_commented.manifest") == null
                && !HasCandidateWithBasis(result, "commented.lua"));
            check("manifest 扫描：坏 addappid、坏 UTF-8、超大 lua 均保守跳过",
                !HasCandidateWithBasis(result, "bad.lua")
                && !HasCandidateWithBasis(result, "bad-utf8.lua")
                && !HasCandidateWithBasis(result, "huge.lua")
                && HasDiagnostic(result, "bad.lua")
                && HasDiagnostic(result, "bad-utf8.lua")
                && HasDiagnostic(result, "huge.lua"));

            string output = AllOutput(result);
            check("manifest 扫描：输出不泄露 lua 原文",
                output.IndexOf(SecretLuaMarker, StringComparison.Ordinal) < 0);
            check("manifest 扫描：输出不泄露绝对根路径",
                output.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            check("manifest 扫描：只提供只读 Scan，没有获准/执行字段",
                ReadOnlyPublicApi());

            ManifestCandidateScanResult invalid =
                ManifestCandidateScanner.Scan(Path.Combine(root, "missing-root"));
            check("manifest 扫描：无效根目录返回诊断而不抛出",
                invalid.Candidates.Count == 0
                && invalid.Diagnostics.Count > 0);

            ManifestCandidateScanResult relative =
                ManifestCandidateScanner.Scan("relative-root");
            check("manifest 扫描：相对根目录被拒绝而不抛出",
                relative.Candidates.Count == 0
                && relative.Diagnostics.Count > 0);
        }

        private static ManifestCandidate Find(
            ManifestCandidateScanResult result,
            string relativePath)
        {
            foreach (ManifestCandidate candidate in result.Candidates)
            {
                if (string.Equals(
                    candidate.RelativePath,
                    relativePath,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static int CountByPath(
            ManifestCandidateScanResult result,
            string relativePath)
        {
            int count = 0;
            foreach (ManifestCandidate candidate in result.Candidates)
            {
                if (string.Equals(
                    candidate.RelativePath,
                    relativePath,
                    StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
        }

        private static bool HasCandidateWithBasis(
            ManifestCandidateScanResult result,
            string fileName)
        {
            foreach (ManifestCandidate candidate in result.Candidates)
            {
                if (Contains(candidate.SourceBasis, fileName)) return true;
            }
            return false;
        }

        private static bool HasDiagnostic(
            ManifestCandidateScanResult result,
            string text)
        {
            foreach (string diagnostic in result.Diagnostics)
            {
                if (Contains(diagnostic, text)) return true;
            }
            return false;
        }

        private static string AllOutput(ManifestCandidateScanResult result)
        {
            var text = new StringBuilder();
            foreach (ManifestCandidate candidate in result.Candidates)
            {
                text.AppendLine(candidate.RelativePath);
                text.AppendLine(candidate.Sha256);
                text.AppendLine(candidate.SourceBasis);
            }
            foreach (string diagnostic in result.Diagnostics)
                text.AppendLine(diagnostic);
            return text.ToString();
        }

        private static bool ReadOnlyPublicApi()
        {
            bool foundScan = false;
            foreach (MethodInfo method in typeof(ManifestCandidateScanner)
                .GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.DeclaringType != typeof(ManifestCandidateScanner))
                    continue;
                if (method.Name != "Scan") return false;
                foundScan = true;
            }
            Type[] resultTypes =
            {
                typeof(ManifestCandidate),
                typeof(ManifestCandidateScanResult)
            };
            foreach (Type type in resultTypes)
            {
                foreach (PropertyInfo property in type.GetProperties(
                    BindingFlags.Public | BindingFlags.Instance))
                {
                    if (property.Name.IndexOf(
                        "Approv", StringComparison.OrdinalIgnoreCase) >= 0
                        || property.Name.IndexOf(
                            "Execut", StringComparison.OrdinalIgnoreCase) >= 0
                        || property.Name.IndexOf(
                            "Write", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return false;
                    }
                }
            }
            return foundScan;
        }

        private static SortedDictionary<string, string> CaptureTree(string root)
        {
            var result = new SortedDictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }

            foreach (string directory in Directory.GetDirectories(
                root, "*", SearchOption.AllDirectories))
            {
                string relative = directory.Substring(prefix.Length)
                    .Replace('/', '\\');
                result[relative + "\\"] = "<directory>";
            }

            foreach (string file in Directory.GetFiles(
                root, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(prefix.Length).Replace('/', '\\');
                result[relative] = ShaFile(file);
            }
            return result;
        }

        private static bool TreeEqual(
            SortedDictionary<string, string> left,
            SortedDictionary<string, string> right)
        {
            if (left.Count != right.Count) return false;
            foreach (KeyValuePair<string, string> pair in left)
            {
                string value;
                if (!right.TryGetValue(pair.Key, out value)
                    || !string.Equals(pair.Value, value, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool Contains(string text, string value)
        {
            return text != null
                && value != null
                && text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static byte[] Utf8(string text)
        {
            return new UTF8Encoding(false).GetBytes(text);
        }

        private static string Sha(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return Hex(sha.ComputeHash(bytes));
        }

        private static string ShaFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
                return Hex(sha.ComputeHash(stream));
        }

        private static string Hex(byte[] hash)
        {
            var text = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                text.Append(hash[i].ToString("x2"));
            return text.ToString();
        }

        private static void DeleteTempRoot(string root)
        {
            try
            {
                string full = Path.GetFullPath(root);
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (!temp.EndsWith("\\", StringComparison.Ordinal)
                    && !temp.EndsWith("/", StringComparison.Ordinal))
                {
                    temp += Path.DirectorySeparatorChar;
                }
                if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith(
                        "SteamToolbox-manifest-scan-",
                        StringComparison.Ordinal))
                {
                    return;
                }
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception)
            {
            }
        }
    }
}
