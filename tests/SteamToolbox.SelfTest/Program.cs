using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using SteamToolbox.Core;
using SteamToolbox.Core.Diag;
using SteamToolbox.Core.Log;
using SteamToolbox.Core.State;
using SteamToolbox.Data;
using SteamToolbox.UI;

namespace SteamToolbox.SelfTest
{
    /// <summary>
    /// 零依赖自检：云端 CI 跑它，任一断言失败即非 0 退出。
    /// 只测纯逻辑与只读探测（状态模型 / 结论算法 / 脱敏 / 计数 / 路径规则 / ACL 推断 / 卷空间），不触碰真实 Steam 目录；
    /// P1/E1/E2/K1/K2/K3/C1/C2/C3/C4/C5/C6/A1/A3/S1/S2/S3/Runner 执行前后对 fixture 做内存快照比对，不写回 fixture。
    /// P1/E1/E2 只使用虚构进程/模块事实或 Disabled/Simulation 来源，不读取本机 steam 进程。
    /// </summary>
    internal static class Program
    {
        private static int _failures;
        private static int _total;

        private static int Main()
        {
            VerdictLevels();
            CompletenessVsConformance();
            NotApplicableNotPending();
            RedactionRules();
            OpLogTailRedactionChecks();
            MockSampleShape();
            SessionViewProjectionChecks();
            SwitchPlanChecks.Run(Check);
            SwitchExecutionChecks.Run(Check);
            SwitchPresetExecutionChecks.Run(Check);
            LoginUsersChecks.Run(Check);
            ManifestCandidateScannerChecks.Run(Check);

            string fixtureRoot = FixtureRoot();
            SortedDictionary<string, FixtureEntry> before = null;
            string beforeError = null;
            try
            {
                before = CaptureFixtureTree(fixtureRoot);
            }
            catch (Exception ex)
            {
                beforeError = "快照读取失败：" + ex.GetType().Name;
            }

            KernelFileProbeChecks();
            K2ProbeChecks();
            K3ProbeChecks();
            ConfigFileProbeChecks();
            MachineTokenProbeChecks();
            InjectionTraceProbeChecks();
            ProcessFactChecks();
            LoadedModuleProbeChecks();
            DirectoryCountProbeChecks();
            LandingDirectoryProbeChecks();
            StorageSpaceProbeChecks();
            BackupStagingProbeChecks();
            BackupStoreChecks.Run();
            ConfigDirectorySnapshotChecks.Run(Check);
            RestoreChecks.Run(Check);
            BackupPageChecks.Run(Check);
            VdfParserLimitChecks();
            DiagnosticsRunnerChecks();
            ExpectedProfileChecks.Run(Check, fixtureRoot);
            DiagnosticLogChecks();
            RuntimePermissionChecks.Run();

            SortedDictionary<string, FixtureEntry> after = null;
            string afterError = null;
            try
            {
                after = CaptureFixtureTree(fixtureRoot);
            }
            catch (Exception ex)
            {
                afterError = "快照读取失败：" + ex.GetType().Name;
            }

            if (beforeError != null || afterError != null)
            {
                Check("P1/E1/E2/K1/K2/K3/C1/C2/C3/C4/C5/C6/A1/A3/S1/S2/S3/BackupStore/Runner 执行前后 fixture 树不变",
                    false, beforeError ?? afterError);
            }
            else
            {
                string diff = CompareFixtureSnapshots(before, after);
                Check("P1/E1/E2/K1/K2/K3/C1/C2/C3/C4/C5/C6/A1/A3/S1/S2/S3/BackupStore/Runner 执行前后 fixture 树不变", diff == null, diff);
            }

            FixtureSnapshotComparatorChecks();
            SettingsDefaults();
            LaunchOptionsChecks.Run(Check);
            RedactorPathChecks.Run(Check);

            Console.WriteLine();
            Console.WriteLine(string.Format("{0} 项断言，{1} 失败", _total, _failures));
            return _failures == 0 ? 0 : 1;
        }

        private static void VerdictLevels()
        {
            // L1：全部直接观测且符合
            var l1 = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("P1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified),
                It("K1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified)
            });
            Check("L1 全 Verified 且符合", l1.Level == VerdictLevel.L1);
            Check("L1 无偏离", l1.Deviations == 0);

            // L2：完整但含推断证据
            var l2 = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("P1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified),
                It("C5", true, CheckResult.Present, CheckResult.Present, Evidence.Inferred)
            });
            Check("L2 含推断证据", l2.Level == VerdictLevel.L2);

            // L3：有未确定项（Pending/Unknown），且无偏离
            var l3 = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("P1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified),
                It("C2", true, CheckResult.Pending, CheckResult.Present, Evidence.Unknown)
            });
            Check("L3 未确定项导致无法判定", l3.Level == VerdictLevel.L3);
            Check("L3 文案不得出现通过/一致", NoVerdictWord(l3.Headline));

            var unknown = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("S3", true, CheckResult.Unknown, CheckResult.Present, Evidence.Unknown)
            });
            Check("Unknown 与 Pending 同等视为未确定", unknown.Level == VerdictLevel.L3);
        }

        private static void CompletenessVsConformance()
        {
            // 关键：9 项全 Verified（完整性满分）但 1 项偏离 → 必须 L4
            var items = new List<CheckItem>();
            for (int i = 0; i < 8; i++) items.Add(It("K" + i, true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified));
            items.Add(It("K1", true, CheckResult.Present, CheckResult.Absent, Evidence.Verified));

            var v = VerdictEvaluator.Evaluate(items);
            Check("完整性满分 + 偏离 = L4", v.Level == VerdictLevel.L4);
            Check("L4 记录偏离项", v.DeviationIds.Contains("K1"));
            Check("L4 完整性仍显示已核对", v.KeyChecked == 9 && v.KeyPending == 0);
            Check("L4 文案不得出现通过/一致", NoVerdictWord(v.Headline));
            Check("L4 完整时结论不追加未检测", !v.Headline.Contains("另有") && !v.Headline.Contains("未能检测"));

            // 偏离 + 未确定并存：仍为 L4，且提示覆盖不完整
            items.Add(It("C2", true, CheckResult.Pending, CheckResult.Present, Evidence.Unknown));
            var both = VerdictEvaluator.Evaluate(items);
            Check("偏离优先于未确定（L4 > L3）", both.Level == VerdictLevel.L4);
            Check("L4 并存时提示覆盖不完整", both.Detail.Contains("未确定"));
            Check("L4 + 关键项未确定：结论追加未检测计数", both.KeyPending == 1
                && both.Headline.Contains("另有 1 项未能检测"));
            Check("L4 未检测追加后仍无通过/一致", NoVerdictWord(both.Headline));

            // 非关键项 Pending 不影响完整性，也不应计入结论追加计数
            var nonKeyPending = new List<CheckItem>();
            for (int i = 0; i < 8; i++) nonKeyPending.Add(It("K" + i, true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified));
            nonKeyPending.Add(It("K1", true, CheckResult.Present, CheckResult.Absent, Evidence.Verified));
            nonKeyPending.Add(It("K4", false, CheckResult.Pending, CheckResult.Absent, Evidence.Unknown));
            var nonKeyVerdict = VerdictEvaluator.Evaluate(nonKeyPending);
            Check("L4 + 非关键项 Pending 不追加未检测", nonKeyVerdict.Level == VerdictLevel.L4
                && nonKeyVerdict.KeyPending == 0 && !nonKeyVerdict.Headline.Contains("另有"));

            // 空集合不抛
            var empty = VerdictEvaluator.Evaluate(null);
            Check("空集合无法判定", empty.Level == VerdictLevel.L3 && empty.KeyTotal == 0);
        }

        private static void NotApplicableNotPending()
        {
            var na = It("E1", true, CheckResult.Present, CheckResult.Present, Evidence.Unknown);
            na.App = Applicability.NotApplicable;

            var v = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("P1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified),
                na
            });
            Check("不适用不进入未确定计数", v.KeyPending == 0);
            Check("不适用计入已核对分母", v.KeyNotApplicable == 1);
            Check("不适用仍可得 L1", v.Level == VerdictLevel.L1);
            Check("不适用项符合性为未判定", na.ConformanceKind == Conformance.Undetermined);

            // 无期望 profile 时不判偏离
            var noExpected = It("K2", true, CheckResult.Present, null, Evidence.Verified);
            Check("缺少期望时不得判为偏离", noExpected.ConformanceKind == Conformance.Undetermined);
            var noExpectedVerdict = VerdictEvaluator.Evaluate(new List<CheckItem> { noExpected });
            Check("缺少期望时不得声称一致", noExpectedVerdict.Level == VerdictLevel.L3);
            Check("缺少期望不影响完整性", noExpectedVerdict.KeyChecked == 1 && noExpectedVerdict.KeyPending == 0);
            Check("缺少期望归入符合性未判定", noExpectedVerdict.ConformanceText.Contains("未能判定"));
            Check("不适用关键项单独列出", v.NotApplicableText.Contains("E1"));
            var noEvidence = It("K3", true, CheckResult.Absent, CheckResult.Absent, Evidence.Unknown);
            Check("关键项无证据不得声称一致",
                VerdictEvaluator.Evaluate(new List<CheckItem> { noEvidence }).Level == VerdictLevel.L3);

            var nonKeyInference = VerdictEvaluator.Evaluate(new List<CheckItem>
            {
                It("P1", true, CheckResult.Absent, CheckResult.Absent, Evidence.Verified),
                It("C5", false, CheckResult.Present, CheckResult.Present, Evidence.Inferred)
            });
            Check("非关键项推断不阻断 L1", nonKeyInference.Level == VerdictLevel.L1);
        }

        private static void RedactionRules()
        {
            // 运行期拼接，源文件里不出现完整的敏感样本（否则云端脱敏门禁会命中自身）
            string fakeSteamId = "7656" + "1000000000001";
            string fakeJwt = "eyJ" + "hbGciOiJIUzI1NiJ9." + "eyJ" + "zdWIiOiIxMjM0NTY3ODkwIn0." + "abcdefghijklmnopqrstuvwxyz";

            string raw = "account " + fakeSteamId + " path C:\\Users\\SomeUser\\AppData\\Local token " + fakeJwt;
            string clean = Redactor.Clean(raw);

            Check("SteamID64 被脱敏", !clean.Contains(fakeSteamId) && clean.Contains("<STEAMID64>"));
            Check("用户目录被整体脱敏", !clean.Contains("SomeUser") && clean.Contains("<PATH>"));
            Check("单层绝对路径被脱敏", !Redactor.Clean(@"Steam root D:\steam").Contains(@"D:\steam"));
            Check("多层绝对路径被脱敏", !Redactor.Clean(@"Backup E:\SteamToolbox\backups").Contains(@"E:\SteamToolbox"));
            Check("JWT 被脱敏", !clean.Contains(fakeJwt) && clean.Contains("<TOKEN>"));
            Check("普通文本保留", clean.Contains("account"));

            string mockNormal = @"Z:\MockSteam";
            string mockJson = @"Z:\\MockSteam";
            string cleanMockNormal = Redactor.Clean("path " + mockNormal);
            string cleanMockJson = Redactor.Clean("path " + mockJson);
            Check("虚构普通路径替换为 <PATH>", !cleanMockNormal.Contains(mockNormal) && cleanMockNormal.Contains("<PATH>"));
            Check("虚构 JSON 转义路径替换为 <PATH>", !cleanMockJson.Contains(mockJson) && cleanMockJson.Contains("<PATH>"));
            Check("重复脱敏不回退 <PATH> 标记", Redactor.Clean(cleanMockJson) == cleanMockJson);

            string legacyJson = "{\"ts\":\"2026-01-02 03:04:05\",\"event\":\"diag.start\",\"path\":\"Z:\\\\MockSteam\"}";
            string cleanLegacyJson = Redactor.Clean(legacyJson);
            Check("JSON 行内路径脱敏后保留 ts/event", cleanLegacyJson.Contains("\"ts\":\"2026-01-02 03:04:05\"")
                && cleanLegacyJson.Contains("\"event\":\"diag.start\"")
                && cleanLegacyJson.Contains("\"path\":\"<PATH>\""));

            Redactor.AddSensitive("SomeAccountName");
            string c2 = Redactor.Clean("login SomeAccountName ok");
            Check("自定义敏感词被脱敏", c2.Contains("<REDACTED>") && !c2.Contains("SomeAccountName"));
        }

        private static void OpLogTailRedactionChecks()
        {
            string[] legacyLines =
            {
                "{\"ts\":\"2026-01-02 03:04:05\",\"event\":\"diag.start\",\"path\":\"Z:\\\\MockSteam\"}",
                "{\"ts\":\"2026-01-02 03:05:06\",\"event\":\"diag.done\",\"path\":\"<PATH>\"}"
            };
            string[] lines = OpLog.RedactTailLines(legacyLines, 10);

            Check("Tail 逻辑取到虚构旧日志两行", lines.Length == 2);
            if (lines.Length != 2) return;

            string legacy = lines[0];
            Check("Tail 脱敏 JSON 转义路径且标记 <PATH>",
                !legacy.Contains(@"Z:\\MockSteam") && !legacy.Contains(@"Z:\MockSteam") && legacy.Contains("<PATH>"));
            Check("Tail 保留 ts/event 字段可解析",
                legacy.Contains("\"ts\":\"2026-01-02 03:04:05\"") && legacy.Contains("\"event\":\"diag.start\""));
            Check("Tail 保持 JSON 字段结构", legacy.Contains("\"path\":\"<PATH>\""));
            Check("Tail 不改写已脱敏历史行",
                lines[1].Contains("\"ts\":\"2026-01-02 03:05:06\"")
                && lines[1].Contains("\"event\":\"diag.done\"")
                && lines[1].Contains("\"path\":\"<PATH>\"")
                && !lines[1].Contains("MockSteam"));
        }

        private static void MockSampleShape()
        {
            var items = MockDiagnostics.Build();
            Check("虚构样本 22 项", items.Count == 22);

            int key = 0;
            foreach (var i in items) if (i.Key) key++;
            Check("虚构样本 9 个关键项", key == 9);

            var before = VerdictEvaluator.Evaluate(items);
            Check("慢项未完成时已能报偏离（L4）", before.Level == VerdictLevel.L4);
            Check("慢项未完成时未确定 3 项（C2/K4/S3）", before.UnknownIds.Count == 3);

            MockDiagnostics.ResolveSlow(items);
            var after = VerdictEvaluator.Evaluate(items);
            Check("慢项完成后仍为 L4", after.Level == VerdictLevel.L4);
            Check("虚构样本含 1 项偏离", after.Deviations == 1);
            Check("虚构样本保留 1 项未知（只读不写探测）", after.UnknownIds.Count == 1);
        }

        private static void SessionViewProjectionChecks()
        {
            var view = new SessionView();
            Check("SessionView 默认期望 profile 为未设置", view.ProfileName == "未设置");
            view.ExpectedProfile = SteamToolbox.Core.State.ExpectedProfile.Main;
            Check("SessionView 期望 profile 显示大号", view.ProfileName == "大号");
            view.ProfileName = "小号-ST";
            Check("SessionView 兼容旧 ProfileName 文本赋值",
                view.ExpectedProfile == SteamToolbox.Core.State.ExpectedProfile.AltSt);
            view.ExpectedProfile = SteamToolbox.Core.State.ExpectedProfile.Unset;

            var utc = new DateTimeOffset(2024, 3, 4, 5, 6, 7, TimeSpan.Zero);
            string expectedDate = utc.ToLocalTime()
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var a3 = It("A3", false, CheckResult.Present, null, Evidence.Verified);
            view.A3LatestUtc = utc;
            Check("SessionView A3 Present/Verified 显示本地日期",
                view.ResultText(a3) == expectedDate);

            var a3Absent = It("A3", false, CheckResult.Absent, null, Evidence.Verified);
            Check("SessionView A3 非 Present 不显示时间",
                view.ResultText(a3Absent) == "不存在");

            var a3Unknown = It("A3", false, CheckResult.Unknown, null, Evidence.Unknown);
            Check("SessionView A3 Unknown 不显示时间",
                view.ResultText(a3Unknown) == "未知");

            view.A3LatestUtc = null;
            Check("SessionView A3 Present 未提供时间回退存在",
                view.ResultText(a3) == "存在");

            view.A3LatestUtc = utc;
            var a3Inferred = It("A3", false, CheckResult.Present, null, Evidence.Inferred);
            Check("SessionView A3 非 Verified 不使用时间",
                view.ResultText(a3Inferred) == "存在");

            var a3NotApplicable = It("A3", false, CheckResult.Present, null, Evidence.Verified);
            a3NotApplicable.App = Applicability.NotApplicable;
            Check("SessionView A3 不适用 -> —",
                view.ResultText(a3NotApplicable) == "—");

            Check("SessionView A1 尚无结果 -> 未知",
                view.AccountCandidateSummary(null) == "未知（尚未诊断）");
            var a1Present = It("A1", false, CheckResult.Present, null, Evidence.Inferred);
            string a1PresentText = view.AccountCandidateSummary(a1Present);
            Check("SessionView A1 Present/Inferred 只显示最近记录候选",
                a1PresentText == "存在最近记录候选（推断；未验证当前会话）"
                && a1PresentText.IndexOf("当前就是", StringComparison.Ordinal) < 0
                && a1PresentText.IndexOf("当前用户", StringComparison.Ordinal) < 0);
            var a1Absent = It("A1", false, CheckResult.Absent, null, Evidence.Inferred);
            Check("SessionView A1 Absent/Inferred 明示未发现候选",
                view.AccountCandidateSummary(a1Absent) == "未发现最近记录候选");
            var a1Unknown = It("A1", false, CheckResult.Unknown, null, Evidence.Unknown);
            Check("SessionView A1 Unknown 不猜测身份",
                view.AccountCandidateSummary(a1Unknown) == "未知（最近记录候选无法确认）");
            var a1Verified = It("A1", false, CheckResult.Present, null, Evidence.Verified);
            Check("SessionView A1 非 Inferred 不采用候选",
                view.AccountCandidateSummary(a1Verified) == "未知（最近记录候选无法确认）");
            var a1Pending = It("A1", false, CheckResult.Pending, null, Evidence.Unknown);
            Check("SessionView A1 检测中", view.AccountCandidateSummary(a1Pending) == "检测中");

            var s3 = It("S3", false, CheckResult.Present, null, Evidence.Verified);
            view.S3EntryCount = 4;
            view.S3TotalBytes = 8;
            Check("SessionView S3 显示条目数与字节", view.ResultText(s3) == "4 条 · 8 B");
            view.S3TotalBytes = 1024;
            Check("SessionView S3 显示 KiB", view.ResultText(s3) == "4 条 · 1.0 KiB");
            view.S3TotalBytes = 1024L * 1024;
            Check("SessionView S3 显示 MiB", view.ResultText(s3) == "4 条 · 1.0 MiB");
            view.S3TotalBytes = 1024L * 1024 * 1024;
            Check("SessionView S3 显示 GiB", view.ResultText(s3) == "4 条 · 1.0 GiB");
            view.S3EntryCount = 0;
            view.S3TotalBytes = 0;
            s3.Result = CheckResult.Absent;
            Check("SessionView S3 缺失目录明示 0 条 0 B", view.ResultText(s3) == "0 条 · 0 B");
            s3.Result = CheckResult.Unknown;
            view.S3EntryCount = null;
            view.S3TotalBytes = null;
            Check("SessionView S3 无值回退未知", view.ResultText(s3) == "未知");

            Check("SessionView E1 尚无结果 -> 未知",
                view.LoadedModuleSummary(null) == "未知（尚无加载结果）");

            var e1NotApplicable = It("E1", true, CheckResult.Unknown, null, Evidence.Unknown);
            e1NotApplicable.App = Applicability.NotApplicable;
            Check("SessionView E1 未运行 -> 不适用",
                view.LoadedModuleSummary(e1NotApplicable) == "不适用（Steam 未运行）");

            var e1Unknown = It("E1", true, CheckResult.Unknown, null, Evidence.Unknown);
            Check("SessionView E1 查询失败/模拟 -> 未知",
                view.LoadedModuleSummary(e1Unknown) == "未知（模块来源无法确认）");

            var e1Hit = It("E1", true, CheckResult.Present, null, Evidence.Verified);
            Check("SessionView E1 命中只讲已知目标模块来自所选根",
                view.LoadedModuleSummary(e1Hit) == "命中：已知目标模块来自所选 Steam 根");

            var e1Miss = It("E1", true, CheckResult.Absent, null, Evidence.Verified);
            Check("SessionView E1 未命中只讲已知目标模块来源",
                view.LoadedModuleSummary(e1Miss) == "未命中：未发现已知目标模块来自所选 Steam 根");

            var e1Inferred = It("E1", true, CheckResult.Present, null, Evidence.Inferred);
            Check("SessionView E1 非 Verified -> 未知",
                view.LoadedModuleSummary(e1Inferred) == "未知（模块来源无法确认）");

            var e1Pending = It("E1", true, CheckResult.Pending, null, Evidence.Unknown);
            Check("SessionView E1 检测中",
                view.LoadedModuleSummary(e1Pending) == "检测中");

            string e1Text = view.LoadedModuleSummary(e1Hit) + view.LoadedModuleSummary(e1Miss);
            Check("SessionView E1 摘要不声称安全/E2 一致/尚未接入",
                e1Text.IndexOf("安全", StringComparison.Ordinal) < 0
                && e1Text.IndexOf("一致", StringComparison.Ordinal) < 0
                && e1Text.IndexOf("探测尚未接入", StringComparison.Ordinal) < 0);

            var e2Consistent = It("E2", true, CheckResult.Present,
                CheckResult.Present, Evidence.Verified);
            Check("SessionView E2 Present -> 一致",
                view.ResultText(e2Consistent) == "一致");
            var e2Deviation = It("E2", true, CheckResult.Absent,
                CheckResult.Present, Evidence.Verified);
            Check("SessionView E2 Absent -> 偏离",
                view.ResultText(e2Deviation) == "偏离");
            var e2Unknown = It("E2", true, CheckResult.Unknown,
                CheckResult.Present, Evidence.Unknown);
            Check("SessionView E2 Unknown -> 未判定文案",
                view.ResultText(e2Unknown) == "未知");
        }

        private static void DiagnosticLogChecks()
        {
            string fixtures = FixtureRoot();
            DiagnosticsRun run = DiagnosticsRunner.Run(
                Path.Combine(fixtures, "c1c4-valid"), false);
            Check("诊断日志测试运行包含 22 项", run.Count == 22);

            string tempRoot = Path.Combine(
                Path.GetTempPath(),
                "SteamToolboxDiagLog-" + Guid.NewGuid().ToString("N"));
            string steamRoot = Path.Combine(tempRoot, "steam");
            string dataRoot = Path.Combine(tempRoot, "data");
            Directory.CreateDirectory(steamRoot);
            Directory.CreateDirectory(dataRoot);
            Console.WriteLine("诊断日志验证目录（保留）: " + tempRoot);

            string first = DiagnosticLog.Write(dataRoot, steamRoot, run);
            string firstFull = Path.GetFullPath(first);
            string logsPrefix = Path.GetFullPath(Path.Combine(dataRoot, "logs"))
                + Path.DirectorySeparatorChar;
            Check("诊断日志位于 dataRoot\\logs 下",
                firstFull.StartsWith(logsPrefix, StringComparison.OrdinalIgnoreCase));
            Check("诊断日志文件存在", File.Exists(first));
            Check("诊断日志文件名为 diag-*.log",
                Path.GetFileName(first).StartsWith("diag-", StringComparison.Ordinal)
                && first.EndsWith(".log", StringComparison.OrdinalIgnoreCase));

            string content = File.ReadAllText(first, Encoding.UTF8);
            Check("诊断日志含范围、时间与结论",
                content.Contains("诊断范围: 默认诊断")
                && content.Contains("生成时间:")
                && content.Contains("项目数: 22")
                && content.Contains("结论等级:")
                && content.Contains("结论标题:"));
            Check("诊断日志含 22 项结果/期望/符合性/证据/Basis",
                CountOccurrences(content, "  Basis: ") == 22
                && content.Contains("结果:")
                && content.Contains("期望:")
                && content.Contains("符合性:")
                && content.Contains("证据:"));

            string second = DiagnosticLog.Write(dataRoot, steamRoot, run);
            Check("唯一日志不覆盖已有文件",
                !string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
                && File.Exists(second));

            string inside = Path.Combine(steamRoot, "inside-data");
            bool insideRejected = false;
            try
            {
                DiagnosticLog.Write(inside, steamRoot, run);
            }
            catch (ArgumentException)
            {
                insideRejected = true;
            }
            Check("dataRoot 位于 Steam 目录内 -> 写前拒绝",
                insideRejected
                && !Directory.Exists(inside)
                && !Directory.Exists(Path.Combine(inside, "logs")));

            bool equalRejected = false;
            try
            {
                DiagnosticLog.Write(steamRoot, steamRoot, run);
            }
            catch (ArgumentException)
            {
                equalRejected = true;
            }
            Check("dataRoot 等于 Steam 目录 -> 写前拒绝", equalRejected);

            bool relativeRejected = false;
            try
            {
                DiagnosticLog.Write("relative-diag-data", steamRoot, run);
            }
            catch (ArgumentException)
            {
                relativeRejected = true;
            }
            Check("dataRoot 非绝对路径 -> 写前拒绝", relativeRejected);

            Check("Steam 目录未新增日志",
                !Directory.Exists(Path.Combine(steamRoot, "logs")));

            string account = "DiagLogSensitiveAccount";
            string fakeSteamId = "7656" + "1000000000002";
            Redactor.AddSensitive(account);
            run[0].Basis = "login " + account + " id " + fakeSteamId;

            string sensitivePath = DiagnosticLog.Write(dataRoot, steamRoot, run);
            string sensitiveLog = File.ReadAllText(sensitivePath, Encoding.UTF8);
            Check("诊断日志账号脱敏",
                !sensitiveLog.Contains(account) && sensitiveLog.Contains("<REDACTED>"));
            Check("诊断日志 SteamID64 脱敏",
                !sensitiveLog.Contains(fakeSteamId) && sensitiveLog.Contains("<STEAMID64>"));
            Check("诊断日志不含原始 VDF 文本",
                !sensitiveLog.Contains("AppState") && !sensitiveLog.Contains("appid"));
            Check("诊断日志不含原始异常内容",
                !sensitiveLog.Contains("Exception"));

            string s3BackupRoot = Path.Combine(FixtureRoot(), "s3-backups");
            DiagnosticsRun s3Run = DiagnosticsRunner.Run(
                Path.Combine(FixtureRoot(), "c1c4-valid"), false, s3BackupRoot);
            string s3LogPath = DiagnosticLog.Write(dataRoot, steamRoot, s3Run);
            string s3Log = File.ReadAllText(s3LogPath, Encoding.UTF8);
            Check("S3 诊断日志保留精确数值但不含备份根/文件名",
                s3Log.Contains("合计 8 字节")
                && !s3Log.Contains(s3BackupRoot)
                && !s3Log.Contains("note.txt")
                && !s3Log.Contains("payload"));

            DiagnosticsRun a1Run = DiagnosticsRunner.Run(
                Path.Combine(fixtures, "a3-valid"), false);
            string a1LogPath = DiagnosticLog.Write(dataRoot, steamRoot, a1Run);
            string a1Log = File.ReadAllText(a1LogPath, Encoding.UTF8);
            Check("A1 诊断日志保留推断结果但不含身份/时间原值/路径",
                a1Log.Contains("[A1] ")
                && a1Log.Contains("存在最近记录中的身份候选")
                && a1Log.Contains("不能证明当前会话身份")
                && !a1Log.Contains("fixture-")
                && !a1Log.Contains("1001")
                && !a1Log.Contains("1002")
                && !a1Log.Contains("2001")
                && !a1Log.Contains("3001")
                && !a1Log.Contains("4001")
                && !a1Log.Contains("1700000000")
                && !a1Log.Contains("1700000200")
                && !a1Log.Contains(fixtures));

            Check("诊断日志验证目录保留",
                Directory.Exists(tempRoot) && File.Exists(first) && File.Exists(sensitivePath));
        }

        private static void KernelFileProbeChecks()
        {
            string fixtures = FixtureRoot();

            var present = KernelFileProbe.ProbeK1(Path.Combine(fixtures, "k1-present"));
            Check("K1 项元数据对齐 STATES", present.Id == "K1" && present.Key
                && present.Name == "根目录注入器 XInput1_4.dll" && present.Group == "内核二进制");
            Check("K1 不携带期望值", !present.Expected.HasValue);
            Check("K1 文件存在 -> Present", present.Result == CheckResult.Present);
            Check("K1 文件存在 -> Verified", present.Evi == Evidence.Verified);
            Check("K1 存在依据含文件名与大小", present.Basis.Contains("XInput1_4.dll") && present.Basis.Contains("字节"));

            var absent = KernelFileProbe.ProbeK1(Path.Combine(fixtures, "k1-absent"));
            Check("K1 文件不存在 -> Absent", absent.Result == CheckResult.Absent);
            Check("K1 文件不存在 -> Verified", absent.Evi == Evidence.Verified);
            Check("K1 不存在依据含文件名", absent.Basis.Contains("XInput1_4.dll") && absent.Basis.Contains("不存在"));

            var directory = KernelFileProbe.ProbeK1(Path.Combine(fixtures, "k1-directory"));
            Check("K1 同名目录 -> Unknown", directory.Result == CheckResult.Unknown);
            Check("K1 同名目录 -> 证据 Unknown", directory.Evi == Evidence.Unknown);
            Check("K1 同名目录依据说明原因", directory.Basis.Contains("目录"));

            var missingRoot = KernelFileProbe.ProbeK1(Path.Combine(fixtures, "k1-missing-root"));
            Check("K1 根目录缺失 -> Unknown（不与不存在混淆）", missingRoot.Result == CheckResult.Unknown);
            Check("K1 根目录缺失 -> 证据 Unknown", missingRoot.Evi == Evidence.Unknown);
            Check("K1 根目录缺失依据说明路径问题", missingRoot.Basis.Contains("根目录不存在"));
        }

        private static void K2ProbeChecks()
        {
            string fixtures = FixtureRoot();

            var absent = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-absent"));
            Check("K2 恒 Applicable", absent.App == Applicability.Applicable);
            Check("K2 不携带期望值", !absent.Expected.HasValue);
            Check("K2 项元数据对齐 STATES", absent.Id == "K2" && absent.Key
                && absent.Name == @"OST 三件套（bin\dwmapi.dll / winmm.dll / OpenSteamTool.dll）"
                && absent.Group == "内核二进制");
            Check("K2 三路径均不存在 -> Absent", absent.Result == CheckResult.Absent);
            Check("K2 三路径均不存在 -> Verified", absent.Evi == Evidence.Verified);
            Check("K2 0/3 逐路径依据", absent.Basis.Contains("命中 0/3")
                && absent.Basis.Contains(@"bin\dwmapi.dll=不存在")
                && absent.Basis.Contains("winmm.dll=不存在")
                && absent.Basis.Contains("OpenSteamTool.dll=不存在")
                && !absent.Basis.Contains("完整"));

            var one = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-partial-1"));
            Check("K2 根目录 winmm 存在 -> Present", one.Result == CheckResult.Present);
            Check("K2 1/3 -> Verified", one.Evi == Evidence.Verified);
            Check("K2 1/3 不表述为完整", one.Basis.Contains("命中 1/3") && !one.Basis.Contains("完整"));
            Check("K2 1/3 逐路径依据", one.Basis.Contains("winmm.dll=存在")
                && one.Basis.Contains(@"bin\dwmapi.dll=不存在")
                && one.Basis.Contains("OpenSteamTool.dll=不存在"));

            var two = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-partial-2"));
            Check("K2 bin dwmapi + 根目录 core -> Present", two.Result == CheckResult.Present);
            Check("K2 2/3 不表述为完整", two.Basis.Contains("命中 2/3") && !two.Basis.Contains("完整"));
            Check("K2 2/3 逐路径依据", two.Basis.Contains(@"bin\dwmapi.dll=存在")
                && two.Basis.Contains("OpenSteamTool.dll=存在")
                && two.Basis.Contains("winmm.dll=不存在"));

            var full = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-full"));
            Check("K2 3/3 -> Present", full.Result == CheckResult.Present && full.Evi == Evidence.Verified);
            Check("K2 3/3 逐路径依据", full.Basis.Contains("命中 3/3")
                && full.Basis.Contains(@"bin\dwmapi.dll=存在")
                && full.Basis.Contains("winmm.dll=存在")
                && full.Basis.Contains("OpenSteamTool.dll=存在"));

            var rootNoBin = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-root-exists-bin-missing"));
            Check("K2 根存在但 bin 缺失 -> Absent", rootNoBin.Result == CheckResult.Absent);
            Check("K2 根存在但 bin 缺失 -> Verified", rootNoBin.Evi == Evidence.Verified);
            Check("K2 根存在但 bin 缺失逐路径依据", rootNoBin.Basis.Contains("命中 0/3")
                && rootNoBin.Basis.Contains(@"bin\dwmapi.dll=不存在")
                && rootNoBin.Basis.Contains("winmm.dll=不存在")
                && rootNoBin.Basis.Contains("OpenSteamTool.dll=不存在"));

            var rootFileNoBin = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-root-file-present-bin-missing"));
            Check("K2 根文件存在但 bin 缺失 -> Present", rootFileNoBin.Result == CheckResult.Present);
            Check("K2 根文件存在但 bin 缺失 -> Verified", rootFileNoBin.Evi == Evidence.Verified);
            Check("K2 根文件存在但 bin 缺失为 1/3", rootFileNoBin.Basis.Contains("命中 1/3")
                && rootFileNoBin.Basis.Contains(@"bin\dwmapi.dll=不存在")
                && rootFileNoBin.Basis.Contains("winmm.dll=存在")
                && rootFileNoBin.Basis.Contains("OpenSteamTool.dll=不存在")
                && !rootFileNoBin.Basis.Contains("完整"));

            var directory = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-directory"));
            Check("K2 无 Present 且同名目录 -> Unknown", directory.Result == CheckResult.Unknown);
            Check("K2 同名目录 -> 证据 Unknown", directory.Evi == Evidence.Unknown);
            Check("K2 同名目录依据", directory.Basis.Contains(@"bin\dwmapi.dll=未知")
                && directory.Basis.Contains("目录")
                && directory.Basis.Contains("命中 0/3"));

            var missingRoot = KernelFileProbe.ProbeK2(Path.Combine(fixtures, "k2-missing-root"));
            Check("K2 根目录缺失 -> Unknown", missingRoot.Result == CheckResult.Unknown);
            Check("K2 根目录缺失 -> 证据 Unknown", missingRoot.Evi == Evidence.Unknown);
            Check("K2 根目录缺失逐路径依据", missingRoot.Basis.Contains("命中 0/3")
                && missingRoot.Basis.Contains("未知 3")
                && missingRoot.Basis.Contains("根目录不存在"));
        }

        private static void K3ProbeChecks()
        {
            string fixtures = FixtureRoot();

            var bothAbsent = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-both-absent"));
            Check("K3 恒 Applicable", bothAbsent.Item.App == Applicability.Applicable);
            Check("K3 不携带期望值", !bothAbsent.Item.Expected.HasValue);
            Check("K3 项元数据对齐 STATES", bothAbsent.Item.Id == "K3" && bothAbsent.Item.Key
                && bothAbsent.Item.Name == "opensteamtool.toml / .off 配对状态"
                && bothAbsent.Item.Group == "内核二进制");
            Check("K3 均不存在 -> BothAbsent", bothAbsent.PairState == K3PairState.BothAbsent);
            Check("K3 均不存在 -> Absent/Verified",
                bothAbsent.Item.Result == CheckResult.Absent && bothAbsent.Item.Evi == Evidence.Verified);
            Check("K3 均不存在逐路径依据", bothAbsent.Item.Basis.Contains("配对态：均不存在")
                && bothAbsent.Item.Basis.Contains("opensteamtool.toml=不存在")
                && bothAbsent.Item.Basis.Contains("opensteamtool.toml.off=不存在"));

            var enabled = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-enabled-only"));
            Check("K3 仅启用 -> EnabledOnly", enabled.PairState == K3PairState.EnabledOnly);
            Check("K3 仅启用 -> Present/Verified",
                enabled.Item.Result == CheckResult.Present && enabled.Item.Evi == Evidence.Verified);
            Check("K3 仅启用依据", enabled.Item.Basis.Contains("配对态：仅启用配置")
                && enabled.Item.Basis.Contains("opensteamtool.toml=存在")
                && enabled.Item.Basis.Contains("opensteamtool.toml.off=不存在")
                && enabled.Item.Basis.Contains("不推断实际加载"));

            var disabled = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-disabled-only"));
            Check("K3 仅停用 -> DisabledOnly", disabled.PairState == K3PairState.DisabledOnly);
            Check("K3 仅停用 -> Present/Verified",
                disabled.Item.Result == CheckResult.Present && disabled.Item.Evi == Evidence.Verified);
            Check("K3 仅停用依据", disabled.Item.Basis.Contains("配对态：仅停用配置")
                && disabled.Item.Basis.Contains("opensteamtool.toml=不存在")
                && disabled.Item.Basis.Contains("opensteamtool.toml.off=存在")
                && disabled.Item.Basis.Contains("不推断实际加载"));

            var both = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-both-present"));
            Check("K3 两者同时存在 -> BothPresent", both.PairState == K3PairState.BothPresent);
            Check("K3 两者同时存在 -> Present/Verified",
                both.Item.Result == CheckResult.Present && both.Item.Evi == Evidence.Verified);
            Check("K3 两者同时存在不推断启用成功", both.Item.Basis.Contains("配对态：两者同时存在")
                && both.Item.Basis.Contains("配对冲突")
                && both.Item.Basis.Contains("不推断当前生效")
                && !both.Item.Basis.Contains("启用成功")
                && both.Item.Basis.Contains("opensteamtool.toml=存在")
                && both.Item.Basis.Contains("opensteamtool.toml.off=存在"));

            var directory = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-directory"));
            Check("K3 同名目录 -> 配对态 Unknown", directory.PairState == K3PairState.Unknown);
            Check("K3 同名目录 -> Result/Evidence Unknown",
                directory.Item.Result == CheckResult.Unknown && directory.Item.Evi == Evidence.Unknown);
            Check("K3 同名目录依据", directory.Item.Basis.Contains("配对态：无法检测")
                && directory.Item.Basis.Contains("opensteamtool.toml=未知")
                && directory.Item.Basis.Contains("目录")
                && directory.Item.Basis.Contains("opensteamtool.toml.off=不存在"));

            var missingRoot = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-missing-root"));
            Check("K3 根目录缺失 -> 配对态 Unknown", missingRoot.PairState == K3PairState.Unknown);
            Check("K3 根目录缺失 -> Result/Evidence Unknown",
                missingRoot.Item.Result == CheckResult.Unknown && missingRoot.Item.Evi == Evidence.Unknown);
            Check("K3 根目录缺失依据", missingRoot.Item.Basis.Contains("配对态：无法检测")
                && missingRoot.Item.Basis.Contains("根目录不存在")
                && missingRoot.Item.Basis.Contains("opensteamtool.toml=未知")
                && missingRoot.Item.Basis.Contains("opensteamtool.toml.off=未知"));

            var presentWithUnknown = KernelFileProbe.ProbeK3(Path.Combine(fixtures, "k3-present-with-unknown"));
            Check("K3 存在与未知并存 -> 配对态 Unknown", presentWithUnknown.PairState == K3PairState.Unknown);
            Check("K3 存在与未知并存 -> Result Present/Verified",
                presentWithUnknown.Item.Result == CheckResult.Present
                && presentWithUnknown.Item.Evi == Evidence.Verified);
            Check("K3 存在与未知并存依据", presentWithUnknown.Item.Basis.Contains("配对态：无法检测")
                && presentWithUnknown.Item.Basis.Contains("opensteamtool.toml=存在")
                && presentWithUnknown.Item.Basis.Contains("opensteamtool.toml.off=未知")
                && presentWithUnknown.Item.Basis.Contains("目录"));
        }

        private static void ConfigFileProbeChecks()
        {
            string fixtures = FixtureRoot();
            string validRoot = Path.Combine(fixtures, "c1c4-valid");

            var c1 = ConfigFileProbe.ProbeC1(validRoot);
            Check("C1 BOM/注释/转义/嵌套/裸词/引号内[]# -> Present/Verified",
                c1.Result == CheckResult.Present && c1.Evi == Evidence.Verified);
            Check("C1 有效语法依据", c1.Basis == "VDF 语法有效");
            Check("C1 元数据与空期望",
                c1.Id == "C1" && c1.Key && c1.Group == "配置与痕迹"
                && !c1.Expected.HasValue && c1.App == Applicability.Applicable);
            Check("C1 依据不含 VDF 原文",
                !c1.Basis.Contains("AppState") && !c1.Basis.Contains("appid")
                && !c1.Basis.Contains("quote:"));

            var c1Missing = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-missing"));
            Check("C1 有效 root 中文件缺失 -> Absent/Verified",
                c1Missing.Result == CheckResult.Absent && c1Missing.Evi == Evidence.Verified);
            Check("C1 缺失依据", c1Missing.Basis == "config.vdf 不存在");

            var c1Invalid = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-invalid"));
            Check("C1 语法损坏 -> Absent/Verified",
                c1Invalid.Result == CheckResult.Absent && c1Invalid.Evi == Evidence.Verified);
            Check("C1 损坏依据", c1Invalid.Basis == "VDF 语法损坏");

            var c1MissingRoot = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-missing-root"));
            Check("C1 root 缺失 -> Unknown/Unknown",
                c1MissingRoot.Result == CheckResult.Unknown
                && c1MissingRoot.Evi == Evidence.Unknown);
            Check("C1 root 缺失依据", c1MissingRoot.Basis.Contains("根目录不存在"));

            var c1Directory = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-directory"));
            Check("C1 同名目录 -> Unknown/Unknown",
                c1Directory.Result == CheckResult.Unknown
                && c1Directory.Evi == Evidence.Unknown
                && c1Directory.Basis.Contains("目录"));

            var c1Unsupported = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-unsupported"));
            Check("C1 #base 未支持指令 -> Unknown/Unknown",
                c1Unsupported.Result == CheckResult.Unknown
                && c1Unsupported.Evi == Evidence.Unknown
                && c1Unsupported.Basis.Contains("未支持指令"));

            var c1Include = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-include"));
            Check("C1 #include 未支持指令 -> Unknown/Unknown",
                c1Include.Result == CheckResult.Unknown
                && c1Include.Evi == Evidence.Unknown
                && c1Include.Basis.Contains("未支持指令"));

            var c1Condition = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-condition"));
            Check("C1 条件语法 -> Unknown/Unknown",
                c1Condition.Result == CheckResult.Unknown
                && c1Condition.Evi == Evidence.Unknown
                && c1Condition.Basis.Contains("未支持指令"));

            var c1Adjacent = ConfigFileProbe.ProbeC1(
                Path.Combine(fixtures, "c1-adjacent-condition"));
            Check("C1 裸词紧邻条件 -> Unknown/Unknown",
                c1Adjacent.Result == CheckResult.Unknown
                && c1Adjacent.Evi == Evidence.Unknown
                && c1Adjacent.Basis.Contains("未支持指令"));

            var c1BareQuote = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-bare-quote"));
            Check("C1 裸词内引号 -> Absent/Verified（坏语法）",
                c1BareQuote.Result == CheckResult.Absent
                && c1BareQuote.Evi == Evidence.Verified
                && c1BareQuote.Basis == "VDF 语法损坏");

            var c1TooDeep = ConfigFileProbe.ProbeC1(Path.Combine(fixtures, "c1-too-deep"));
            Check("C1 超深嵌套 -> Unknown 而非坏语法",
                c1TooDeep.Result == CheckResult.Unknown
                && c1TooDeep.Evi == Evidence.Unknown
                && c1TooDeep.Basis.Contains("深度"));

            var c4 = ConfigFileProbe.ProbeC4(validRoot);
            Check("C4 users 下数字键对象计数为 3（含重复键）",
                c4.Result == CheckResult.Present
                && c4.Evi == Evidence.Verified
                && c4.Basis.Contains("账号对象 3 个"));
            Check("C4 不数非数字键与数字标量",
                c4.Basis.Contains("账号对象 3 个") && !c4.Basis.Contains("账号对象 4 个"));
            Check("C4 元数据与空期望",
                c4.Id == "C4" && c4.Key && c4.Group == "配置与痕迹"
                && !c4.Expected.HasValue && c4.App == Applicability.Applicable);
            Check("C4 依据不含账号名/ID",
                !c4.Basis.Contains("fixture-a") && !c4.Basis.Contains("1001")
                && !c4.Basis.Contains("1002") && !c4.Basis.Contains("1003"));

            var c4Zero = ConfigFileProbe.ProbeC4(Path.Combine(fixtures, "c4-zero"));
            Check("C4 users 空对象 -> Absent/Verified",
                c4Zero.Result == CheckResult.Absent && c4Zero.Evi == Evidence.Verified);
            Check("C4 空对象依据", c4Zero.Basis.Contains("账号对象 0 个"));

            var c4Missing = ConfigFileProbe.ProbeC4(Path.Combine(fixtures, "c1-missing"));
            Check("C4 有效 root 中文件缺失 -> Absent/Verified",
                c4Missing.Result == CheckResult.Absent && c4Missing.Evi == Evidence.Verified);
            Check("C4 缺失依据", c4Missing.Basis == "loginusers.vdf 不存在");

            var c4Invalid = ConfigFileProbe.ProbeC4(Path.Combine(fixtures, "c4-invalid"));
            Check("C4 语法损坏 -> Unknown/Unknown",
                c4Invalid.Result == CheckResult.Unknown
                && c4Invalid.Evi == Evidence.Unknown);
            Check("C4 损坏依据", c4Invalid.Basis == "loginusers.vdf 语法损坏");

            var c4UsersMissing = ConfigFileProbe.ProbeC4(
                Path.Combine(fixtures, "c4-users-missing"));
            Check("C4 users 对象不存在 -> Absent/Verified（0 条）",
                c4UsersMissing.Result == CheckResult.Absent
                && c4UsersMissing.Evi == Evidence.Verified
                && c4UsersMissing.Basis.Contains("users 对象不存在")
                && c4UsersMissing.Basis.Contains("账号对象 0 个"));

            var c4UsersScalar = ConfigFileProbe.ProbeC4(
                Path.Combine(fixtures, "c4-users-scalar"));
            Check("C4 users 不是对象 -> Unknown/Unknown",
                c4UsersScalar.Result == CheckResult.Unknown
                && c4UsersScalar.Evi == Evidence.Unknown
                && c4UsersScalar.Basis.Contains("users 不是对象"));

            var c4MissingRoot = ConfigFileProbe.ProbeC4(Path.Combine(fixtures, "c1-missing-root"));
            Check("C4 root 缺失 -> Unknown/Unknown",
                c4MissingRoot.Result == CheckResult.Unknown
                && c4MissingRoot.Evi == Evidence.Unknown
                && c4MissingRoot.Basis.Contains("根目录不存在"));

            var c4Directory = ConfigFileProbe.ProbeC4(Path.Combine(fixtures, "c4-directory"));
            Check("C4 同名目录 -> Unknown/Unknown",
                c4Directory.Result == CheckResult.Unknown
                && c4Directory.Evi == Evidence.Unknown
                && c4Directory.Basis.Contains("目录"));

            CheckItem a1 = ConfigFileProbe.ProbeA1(Path.Combine(fixtures, "a3-valid"));
            Check("A1 唯一 MostRecent + 有效 Timestamp -> Present/Inferred",
                a1.Result == CheckResult.Present && a1.Evi == Evidence.Inferred);
            Check("A1 元数据与空期望",
                a1.Id == "A1" && !a1.Key && a1.Group == "账号态"
                && !a1.Expected.HasValue && a1.App == Applicability.Applicable);
            Check("A1 依据只说明最近记录候选，不声称当前会话身份",
                a1.Basis.Contains("身份候选")
                && a1.Basis.Contains("不能证明当前会话身份")
                && a1.Basis.IndexOf("当前就是", StringComparison.Ordinal) < 0
                && a1.Basis.IndexOf("已验证", StringComparison.Ordinal) < 0);
            Check("A1 依据不含账号名/ID/Timestamp/路径/异常",
                A1BasisSafe(a1, fixtures)
                && !a1.Basis.Contains("1700000000")
                && !a1.Basis.Contains("1700000200"));

            CheckItem a1NoMostRecent = ConfigFileProbe.ProbeA1(validRoot);
            Check("A1 有账号但无 MostRecent -> Unknown/Unknown",
                a1NoMostRecent.Result == CheckResult.Unknown
                && a1NoMostRecent.Evi == Evidence.Unknown
                && a1NoMostRecent.Basis == "没有最近记录标识");

            CheckItem a1NotRecent = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a1-most-recent-zero"));
            Check("A1 MostRecent 明确为 0 -> Absent/Inferred",
                a1NotRecent.Result == CheckResult.Absent
                && a1NotRecent.Evi == Evidence.Inferred
                && a1NotRecent.Basis.Contains("没有可用的最近记录身份候选"));

            CheckItem a1Zero = ConfigFileProbe.ProbeA1(Path.Combine(fixtures, "c4-zero"));
            Check("A1 users 空对象 -> Absent/Inferred",
                a1Zero.Result == CheckResult.Absent
                && a1Zero.Evi == Evidence.Inferred
                && a1Zero.Basis.Contains("没有可用的账号记录"));

            CheckItem a1UsersMissing = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c4-users-missing"));
            Check("A1 users 对象不存在 -> Absent/Inferred",
                a1UsersMissing.Result == CheckResult.Absent
                && a1UsersMissing.Evi == Evidence.Inferred
                && a1UsersMissing.Basis.Contains("没有可用的账号记录"));

            CheckItem a1Ambiguous = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a1-ambiguous-most-recent"));
            Check("A1 多个 MostRecent -> Unknown/Unknown",
                a1Ambiguous.Result == CheckResult.Unknown
                && a1Ambiguous.Evi == Evidence.Unknown
                && a1Ambiguous.Basis.Contains("不唯一"));

            CheckItem a1MissingTimestamp = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a1-missing-timestamp"));
            Check("A1 MostRecent 缺少 Timestamp -> Unknown/Unknown",
                a1MissingTimestamp.Result == CheckResult.Unknown
                && a1MissingTimestamp.Evi == Evidence.Unknown
                && a1MissingTimestamp.Basis.Contains("缺少有效时间"));

            CheckItem a1InvalidTimestamp = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a1-invalid-timestamp"));
            Check("A1 MostRecent 的 Timestamp 无效 -> Unknown/Unknown",
                a1InvalidTimestamp.Result == CheckResult.Unknown
                && a1InvalidTimestamp.Evi == Evidence.Unknown
                && a1InvalidTimestamp.Basis.Contains("缺少有效时间"));

            CheckItem a1UsersScalar = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c4-users-scalar"));
            Check("A1 users 不是对象 -> Unknown/Unknown",
                a1UsersScalar.Result == CheckResult.Unknown
                && a1UsersScalar.Evi == Evidence.Unknown
                && a1UsersScalar.Basis.Contains("users 结构无法识别"));

            CheckItem a1Missing = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c1-missing"));
            Check("A1 loginusers.vdf 缺失 -> Unknown/Unknown",
                a1Missing.Result == CheckResult.Unknown
                && a1Missing.Evi == Evidence.Unknown
                && a1Missing.Basis == "loginusers.vdf 不存在");

            CheckItem a1Malformed = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c4-invalid"));
            Check("A1 语法损坏 -> Unknown/Unknown",
                a1Malformed.Result == CheckResult.Unknown
                && a1Malformed.Evi == Evidence.Unknown
                && a1Malformed.Basis.Contains("语法损坏"));

            CheckItem a1Unsupported = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a3-unsupported"));
            Check("A1 未支持指令 -> Unknown/Unknown",
                a1Unsupported.Result == CheckResult.Unknown
                && a1Unsupported.Evi == Evidence.Unknown
                && a1Unsupported.Basis.Contains("未支持指令"));

            CheckItem a1TooDeep = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "a3-too-deep"));
            Check("A1 超深嵌套 -> Unknown/Unknown",
                a1TooDeep.Result == CheckResult.Unknown
                && a1TooDeep.Evi == Evidence.Unknown
                && a1TooDeep.Basis.Contains("深度"));

            CheckItem a1Directory = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c4-directory"));
            Check("A1 同名目录 -> Unknown/Unknown",
                a1Directory.Result == CheckResult.Unknown
                && a1Directory.Evi == Evidence.Unknown
                && a1Directory.Basis == "读取失败");

            CheckItem a1MissingRoot = ConfigFileProbe.ProbeA1(
                Path.Combine(fixtures, "c1-missing-root"));
            Check("A1 root 缺失 -> Unknown/Unknown",
                a1MissingRoot.Result == CheckResult.Unknown
                && a1MissingRoot.Evi == Evidence.Unknown
                && a1MissingRoot.Basis == "根目录不可用");

            Check("A1 证据上限：确定结果只用 Inferred，失败/歧义只用 Unknown",
                a1.Evi == Evidence.Inferred
                && a1NotRecent.Evi == Evidence.Inferred
                && a1Zero.Evi == Evidence.Inferred
                && a1UsersMissing.Evi == Evidence.Inferred
                && a1NoMostRecent.Evi == Evidence.Unknown
                && a1Ambiguous.Evi == Evidence.Unknown
                && a1MissingTimestamp.Evi == Evidence.Unknown
                && a1InvalidTimestamp.Evi == Evidence.Unknown
                && a1UsersScalar.Evi == Evidence.Unknown
                && a1Missing.Evi == Evidence.Unknown
                && a1Malformed.Evi == Evidence.Unknown
                && a1Unsupported.Evi == Evidence.Unknown
                && a1TooDeep.Evi == Evidence.Unknown
                && a1Directory.Evi == Evidence.Unknown
                && a1MissingRoot.Evi == Evidence.Unknown);

            Check("A1 依据安全：不含身份/路径/原文",
                A1BasisSafe(a1, fixtures)
                && A1BasisSafe(a1NoMostRecent, fixtures)
                && A1BasisSafe(a1NotRecent, fixtures)
                && A1BasisSafe(a1Zero, fixtures)
                && A1BasisSafe(a1UsersMissing, fixtures)
                && A1BasisSafe(a1Ambiguous, fixtures)
                && A1BasisSafe(a1MissingTimestamp, fixtures)
                && A1BasisSafe(a1InvalidTimestamp, fixtures)
                && A1BasisSafe(a1UsersScalar, fixtures)
                && A1BasisSafe(a1Missing, fixtures)
                && A1BasisSafe(a1Malformed, fixtures)
                && A1BasisSafe(a1Unsupported, fixtures)
                && A1BasisSafe(a1TooDeep, fixtures)
                && A1BasisSafe(a1Directory, fixtures)
                && A1BasisSafe(a1MissingRoot, fixtures));

            string a3Root = Path.Combine(fixtures, "a3-valid");
            LastLoginProbeResult a3 = ConfigFileProbe.ProbeA3(a3Root);
            DateTimeOffset a3Expected = DateTimeOffset.FromUnixTimeSeconds(1700000200);
            Check("A3 纯数字账号对象的最近有效 Timestamp -> Present/Verified",
                a3.Item.Result == CheckResult.Present
                && a3.Item.Evi == Evidence.Verified
                && a3.LatestUtc.HasValue
                && a3.LatestUtc.Value == a3Expected
                && a3.LatestUtc.Value.Offset == TimeSpan.Zero);
            Check("A3 元数据与空期望",
                a3.Item.Id == "A3" && !a3.Item.Key && a3.Item.Group == "账号态"
                && !a3.Item.Expected.HasValue
                && a3.Item.App == Applicability.Applicable);
            string a3Local = a3Expected.ToLocalTime().ToString(
                "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            Check("A3 依据显示本地时间且保留时区偏移",
                a3.Item.Basis.Contains("最近历史登录时间")
                && a3.Item.Basis.Contains(a3Local));
            Check("A3 不采用 MostRecent 作为当前身份，也不泄露身份",
                !a3.Item.Basis.Contains("MostRecent")
                && !a3.Item.Basis.Contains("AccountName")
                && !a3.Item.Basis.Contains("fixture-")
                && !a3.Item.Basis.Contains("1001")
                && !a3.Item.Basis.Contains("1002")
                && !a3.Item.Basis.Contains("1800000000")
                && !a3.Item.Basis.Contains("1900000000")
                && a3.Item.Basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0);
            Check("A3 忽略非数字账号、越界与嵌套 Timestamp，只取最近合法标量",
                a3.LatestUtc.HasValue && a3.LatestUtc.Value == a3Expected);

            LastLoginProbeResult a3Invalid = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "a3-invalid"));
            Check("A3 无有效 Timestamp -> Unknown/Unknown",
                a3Invalid.Item.Result == CheckResult.Unknown
                && a3Invalid.Item.Evi == Evidence.Unknown
                && !a3Invalid.LatestUtc.HasValue
                && a3Invalid.Item.Basis == "无有效 Timestamp");

            LastLoginProbeResult a3Missing = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "c1-missing"));
            Check("A3 loginusers.vdf 缺失 -> Unknown/Unknown",
                a3Missing.Item.Result == CheckResult.Unknown
                && a3Missing.Item.Evi == Evidence.Unknown
                && !a3Missing.LatestUtc.HasValue
                && a3Missing.Item.Basis == "loginusers.vdf 不存在");

            LastLoginProbeResult a3Malformed = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "c4-invalid"));
            Check("A3 语法损坏 -> Unknown/Unknown",
                a3Malformed.Item.Result == CheckResult.Unknown
                && a3Malformed.Item.Evi == Evidence.Unknown
                && !a3Malformed.LatestUtc.HasValue
                && a3Malformed.Item.Basis.Contains("语法损坏"));

            LastLoginProbeResult a3Unsupported = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "a3-unsupported"));
            Check("A3 #base 未支持指令 -> Unknown/Unknown",
                a3Unsupported.Item.Result == CheckResult.Unknown
                && a3Unsupported.Item.Evi == Evidence.Unknown
                && !a3Unsupported.LatestUtc.HasValue
                && a3Unsupported.Item.Basis.Contains("未支持指令"));

            LastLoginProbeResult a3TooDeep = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "a3-too-deep"));
            Check("A3 超深嵌套 -> Unknown/Unknown",
                a3TooDeep.Item.Result == CheckResult.Unknown
                && a3TooDeep.Item.Evi == Evidence.Unknown
                && !a3TooDeep.LatestUtc.HasValue
                && a3TooDeep.Item.Basis.Contains("深度"));

            LastLoginProbeResult a3Directory = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "c4-directory"));
            Check("A3 同名目录 -> Unknown/Unknown",
                a3Directory.Item.Result == CheckResult.Unknown
                && a3Directory.Item.Evi == Evidence.Unknown
                && !a3Directory.LatestUtc.HasValue
                && a3Directory.Item.Basis == "读取失败");

            LastLoginProbeResult a3MissingRoot = ConfigFileProbe.ProbeA3(
                Path.Combine(fixtures, "c1-missing-root"));
            Check("A3 root 缺失 -> Unknown/Unknown",
                a3MissingRoot.Item.Result == CheckResult.Unknown
                && a3MissingRoot.Item.Evi == Evidence.Unknown
                && !a3MissingRoot.LatestUtc.HasValue
                && a3MissingRoot.Item.Basis == "根目录不可用");

            string a3Temp = Path.Combine(
                Path.GetTempPath(), "SteamToolboxA3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(a3Temp, "config"));
            string oversizedA3 = Path.Combine(a3Temp, "config", "loginusers.vdf");
            using (var stream = new FileStream(
                oversizedA3, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.SetLength(ConfigFileProbe.MaxBytes + 1);
            }

            var beforeA3 = CaptureFixtureTree(a3Temp);
            LastLoginProbeResult a3TooLarge = ConfigFileProbe.ProbeA3(a3Temp);
            var afterA3 = CaptureFixtureTree(a3Temp);
            Check("A3 文件超过 4MB -> Unknown/Unknown",
                a3TooLarge.Item.Result == CheckResult.Unknown
                && a3TooLarge.Item.Evi == Evidence.Unknown
                && !a3TooLarge.LatestUtc.HasValue
                && a3TooLarge.Item.Basis.Contains("上限"));
            CheckItem a1TooLarge = ConfigFileProbe.ProbeA1(a3Temp);
            Check("A1 文件超过 4MB -> Unknown/Unknown",
                a1TooLarge.Result == CheckResult.Unknown
                && a1TooLarge.Evi == Evidence.Unknown
                && a1TooLarge.Basis.Contains("上限")
                && A1BasisSafe(a1TooLarge, fixtures));
            string a3TempDiff = CompareFixtureSnapshots(beforeA3, afterA3);
            Check("A3 超限探测前后 path/size/mtime/SHA 不变",
                a3TempDiff == null, a3TempDiff);

            Check("A3 依据只含本地时间/通用原因，不含身份/路径/原文",
                A3BasisSafe(a3.Item, fixtures)
                && A3BasisSafe(a3Invalid.Item, fixtures)
                && A3BasisSafe(a3Missing.Item, fixtures)
                && A3BasisSafe(a3Malformed.Item, fixtures)
                && A3BasisSafe(a3Unsupported.Item, fixtures)
                && A3BasisSafe(a3TooDeep.Item, fixtures)
                && A3BasisSafe(a3Directory.Item, fixtures)
                && A3BasisSafe(a3MissingRoot.Item, fixtures));
        }

        private static bool A1BasisSafe(CheckItem item, string fixtures)
        {
            return item.Basis.IndexOf("AccountName", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("MostRecent", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("fixture-", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1002", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("2001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("2002", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("3001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("3002", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("4001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("4002", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("5001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1700000000", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1700000100", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("SteamID", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("当前就是", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0;
        }

        private static bool A3BasisSafe(CheckItem item, string fixtures)
        {
            return item.Basis.IndexOf("AccountName", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("MostRecent", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("fixture-", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1001", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1002", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1003", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("1005", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("SteamID", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0;
        }

        private static void MachineTokenProbeChecks()
        {
            string fixtures = FixtureRoot();
            var c5 = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c5-valid"));
            Check("C5 RememberedMachineID -> Present/Inferred",
                c5.Result == CheckResult.Present && c5.Evi == Evidence.Inferred);
            Check("C5 元数据与空期望",
                c5.Id == "C5" && !c5.Key && c5.Group == "配置与痕迹"
                && !c5.Expected.HasValue && c5.App == Applicability.Applicable);
            Check("C5 逐条 exp 计数（4 条 / 可解析 2 条 / 过期 1 条 / 不可用 2 条）",
                c5.Basis.Contains("记录 4 条")
                && c5.Basis.Contains("exp 元数据可解析 2 条")
                && c5.Basis.Contains("已过期 1 条")
                && c5.Basis.Contains("exp 元数据不可用 2 条")
                && c5.Basis.Contains("有效性未联网验证"));
            Check("C5 不把过期/无法解析说成令牌无效",
                c5.Basis.IndexOf("令牌无效", StringComparison.Ordinal) < 0
                && c5.Basis.IndexOf("无效", StringComparison.Ordinal) < 0);
            Check("C5 依据不含 token/payload/账号/路径/异常",
                C5BasisSafe(c5, fixtures));

            var noRecords = MachineTokenProbe.ProbeC5(
                Path.Combine(fixtures, "c1c4-valid"));
            Check("C5 无 RememberedMachineID -> Absent/Verified",
                noRecords.Result == CheckResult.Absent
                && noRecords.Evi == Evidence.Verified
                && noRecords.Basis == "未发现 RememberedMachineID 记录");

            var missing = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c1-missing"));
            Check("C5 config.vdf 缺失 -> Absent/Verified（与不可读分开）",
                missing.Result == CheckResult.Absent
                && missing.Evi == Evidence.Verified
                && missing.Basis == "config.vdf 不存在");

            var malformed = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c1-invalid"));
            Check("C5 config.vdf 损坏 -> Unknown/Unknown",
                malformed.Result == CheckResult.Unknown
                && malformed.Evi == Evidence.Unknown
                && malformed.Basis == "config.vdf 语法损坏");

            var unsupported = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c1-include"));
            Check("C5 #include 未支持语法 -> Unknown/Unknown",
                unsupported.Result == CheckResult.Unknown
                && unsupported.Evi == Evidence.Unknown
                && unsupported.Basis.Contains("未支持指令"));

            var baseDirective = MachineTokenProbe.ProbeC5(
                Path.Combine(fixtures, "c1-unsupported"));
            Check("C5 #base 未支持语法 -> Unknown/Unknown",
                baseDirective.Result == CheckResult.Unknown
                && baseDirective.Evi == Evidence.Unknown
                && baseDirective.Basis.Contains("未支持指令"));

            var tooDeep = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c1-too-deep"));
            Check("C5 嵌套过深 -> Unknown/Unknown",
                tooDeep.Result == CheckResult.Unknown
                && tooDeep.Evi == Evidence.Unknown
                && tooDeep.Basis.Contains("嵌套深度"));

            var directory = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c1-directory"));
            Check("C5 config.vdf 同名目录 -> Unknown/不可读",
                directory.Result == CheckResult.Unknown
                && directory.Evi == Evidence.Unknown
                && directory.Basis == "config.vdf 不可读");

            var shape = MachineTokenProbe.ProbeC5(Path.Combine(fixtures, "c5-shape"));
            Check("C5 RememberedMachineID 非标量 -> Unknown/Unknown",
                shape.Result == CheckResult.Unknown
                && shape.Evi == Evidence.Unknown
                && shape.Basis.Contains("结构无法识别"));

            var missingRoot = MachineTokenProbe.ProbeC5(
                Path.Combine(fixtures, "c1-missing-root"));
            Check("C5 根目录缺失 -> Unknown/Unknown",
                missingRoot.Result == CheckResult.Unknown
                && missingRoot.Evi == Evidence.Unknown
                && missingRoot.Basis == "根目录不可用");
            Check("C5 缺失/损坏/未支持/不可读依据均不含 token/payload/路径/异常",
                C5BasisSafe(c5, fixtures)
                && C5BasisSafe(noRecords, fixtures)
                && C5BasisSafe(missing, fixtures)
                && C5BasisSafe(malformed, fixtures)
                && C5BasisSafe(unsupported, fixtures)
                && C5BasisSafe(baseDirective, fixtures)
                && C5BasisSafe(tooDeep, fixtures)
                && C5BasisSafe(directory, fixtures)
                && C5BasisSafe(shape, fixtures)
                && C5BasisSafe(missingRoot, fixtures));

            long exp;
            Check("C5 纯内存假 JWT：exp 可解析",
                MachineTokenProbe.TryReadExp(FakeJwt(4102444800), out exp)
                && exp == 4102444800);
            Check("C5 纯内存假 JWT：过期 exp 仍只作元数据",
                MachineTokenProbe.TryReadExp(FakeJwt(1), out exp) && exp == 1);
            Check("C5 纯内存假 JWT：无 exp -> 不可用",
                !MachineTokenProbe.TryReadExp(FakeJwt(null), out exp));
            Check("C5 纯内存假 JWT：非 JWT -> 不可用",
                !MachineTokenProbe.TryReadExp("not-a-jwt", out exp));
            Check("C5 纯内存假 JWT：exp 非数字 -> 不可用",
                !MachineTokenProbe.TryReadExp(
                    FakeJwtPayload(" {\"exp\":\"not-a-number\"}"), out exp));
            string futureToken = FakeJwt(4102444800);
            string alteredSignature = futureToken.Substring(
                0, futureToken.LastIndexOf('.') + 1) + "not-checked";
            Check("C5 不验证签名，签名段不影响 exp 元数据",
                MachineTokenProbe.TryReadExp(alteredSignature, out exp)
                && exp == 4102444800);

            string tooLargeRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxC5-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tooLargeRoot, "config"));
                string tooLargeFile = Path.Combine(tooLargeRoot, "config", "config.vdf");
                using (var stream = new FileStream(
                    tooLargeFile, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.SetLength(ConfigFileProbe.MaxBytes + 1);
                }

                var before = CaptureFixtureTree(tooLargeRoot);
                var tooLarge = MachineTokenProbe.ProbeC5(tooLargeRoot);
                var after = CaptureFixtureTree(tooLargeRoot);
                Check("C5 文件超过 4MB -> Unknown/Unknown",
                    tooLarge.Result == CheckResult.Unknown
                    && tooLarge.Evi == Evidence.Unknown
                    && tooLarge.Basis.Contains("上限"));
                string diff = CompareFixtureSnapshots(before, after);
                Check("C5 超限探测前后 temp 快照不变", diff == null, diff);
            }
            finally
            {
                TryDeleteDirectory(tooLargeRoot);
            }

            string lockedRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxC5Lock-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(lockedRoot, "config"));
                string lockedFile = Path.Combine(lockedRoot, "config", "config.vdf");
                File.WriteAllText(lockedFile, "\"AppState\" { \"fixture\" \"read-only\" }");
                using (var lockStream = new FileStream(
                    lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var locked = MachineTokenProbe.ProbeC5(lockedRoot);
                    Check("C5 不可读文件 -> Unknown/Unknown",
                        locked.Result == CheckResult.Unknown
                        && locked.Evi == Evidence.Unknown
                        && locked.Basis == "config.vdf 不可读");
                }
            }
            finally
            {
                TryDeleteDirectory(lockedRoot);
            }
        }

        private static string FakeJwt(long? exp)
        {
            return exp.HasValue
                ? FakeJwtPayload(" {\"exp\":" + exp.Value.ToString(
                    CultureInfo.InvariantCulture) + "}")
                : FakeJwtPayload(" {\"fixture\":\"c5\"}");
        }

        private static string FakeJwtPayload(string payload)
        {
            return Base64Url("fixture") + "." + Base64Url(payload)
                + "." + Base64Url("fixture-signature");
        }

        private static string Base64Url(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static bool C5BasisSafe(CheckItem item, string fixtures)
        {
            string basis = item.Basis;
            return basis.IndexOf("Zml4dHVyZQ", StringComparison.Ordinal) < 0
                && basis.IndexOf("IHsi", StringComparison.Ordinal) < 0
                && basis.IndexOf("eyJ", StringComparison.Ordinal) < 0
                && basis.IndexOf("fixture", StringComparison.Ordinal) < 0
                && basis.IndexOf("4102444800", StringComparison.Ordinal) < 0
                && basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0
                && basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0
                && basis.IndexOf("payload", StringComparison.OrdinalIgnoreCase) < 0
                && basis.IndexOf("AccountName", StringComparison.Ordinal) < 0;
        }

        private static void TryDeleteDirectory(string path)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return;
            }

            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!tempRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                tempRoot += Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(fullPath).StartsWith("SteamToolboxC5", StringComparison.Ordinal))
                return;

            try
            {
                string configDir = Path.Combine(fullPath, "config");
                string configFile = Path.Combine(configDir, "config.vdf");
                if (File.Exists(configFile)) File.Delete(configFile);
                if (Directory.Exists(configDir)) Directory.Delete(configDir, false);
                if (Directory.Exists(fullPath)) Directory.Delete(fullPath, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void InjectionTraceProbeChecks()
        {
            string fixtures = FixtureRoot();

            var hit = InjectionTraceProbe.ProbeC2(Path.Combine(fixtures, "c2-hit"));
            Check("C2 非历史 ID 命中 -> Present/Verified",
                hit.Result == CheckResult.Present
                && hit.Evi == Evidence.Verified
                && hit.Basis == "命中 2 处注入痕迹");
            Check("C2 元数据与空期望",
                hit.Id == "C2" && hit.Key && hit.Group == "配置与痕迹"
                && !hit.Expected.HasValue && hit.App == Applicability.Applicable);

            var historyOnly = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c2-history-only"));
            Check("C2 仅大小写变化的下载历史值 -> Absent/Verified",
                historyOnly.Result == CheckResult.Absent
                && historyOnly.Evi == Evidence.Verified
                && historyOnly.Basis == "未见注入痕迹（0 处）");

            var boundary = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c2-boundary"));
            Check("C2 数字子串不误命中 -> Absent/Verified",
                boundary.Result == CheckResult.Absent
                && boundary.Evi == Evidence.Verified
                && boundary.Basis == "未见注入痕迹（0 处）");

            var historyObject = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c2-history-object"));
            Check("C2 历史值结构不可安全识别 -> Unknown/Unknown",
                historyObject.Result == CheckResult.Unknown
                && historyObject.Evi == Evidence.Unknown
                && historyObject.Basis.Contains("历史结构"));

            var malformed = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c2-malformed"));
            Check("C2 语法损坏 -> Unknown/Unknown，不误报 Absent/Present",
                malformed.Result == CheckResult.Unknown
                && malformed.Evi == Evidence.Unknown
                && malformed.Basis.Contains("语法损坏"));

            var missing = InjectionTraceProbe.ProbeC2(Path.Combine(fixtures, "c1-missing"));
            Check("C2 有效 root 中文件缺失 -> Absent/Verified",
                missing.Result == CheckResult.Absent
                && missing.Evi == Evidence.Verified
                && missing.Basis.Contains("不存在"));

            var missingRoot = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c1-missing-root"));
            Check("C2 root 缺失 -> Unknown/Unknown",
                missingRoot.Result == CheckResult.Unknown
                && missingRoot.Evi == Evidence.Unknown
                && missingRoot.Basis.Contains("根目录不可用"));

            var unsupported = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c1-unsupported"));
            Check("C2 未支持指令 -> Unknown/Unknown",
                unsupported.Result == CheckResult.Unknown
                && unsupported.Evi == Evidence.Unknown
                && unsupported.Basis.Contains("未支持"));

            var tooDeep = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c1-too-deep"));
            Check("C2 超深嵌套 -> Unknown/Unknown",
                tooDeep.Result == CheckResult.Unknown
                && tooDeep.Evi == Evidence.Unknown
                && tooDeep.Basis.Contains("嵌套过深"));

            var directory = InjectionTraceProbe.ProbeC2(
                Path.Combine(fixtures, "c1-directory"));
            Check("C2 同名目录 -> Unknown/Unknown",
                directory.Result == CheckResult.Unknown
                && directory.Evi == Evidence.Unknown
                && directory.Basis.Contains("不是文件"));

            string tempRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxC2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "config"));
            string oversized = Path.Combine(tempRoot, "config", "config.vdf");
            using (var stream = new FileStream(
                oversized, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.SetLength(ConfigFileProbe.MaxBytes + 1);
            }

            var beforeTemp = CaptureFixtureTree(tempRoot);
            var tooLarge = InjectionTraceProbe.ProbeC2(tempRoot);
            var afterTemp = CaptureFixtureTree(tempRoot);
            Check("C2 文件超过 4MB -> Unknown/Unknown",
                tooLarge.Result == CheckResult.Unknown
                && tooLarge.Evi == Evidence.Unknown
                && tooLarge.Basis.Contains("上限"));
            string tempDiff = CompareFixtureSnapshots(beforeTemp, afterTemp);
            Check("C2 超限探测前后临时文件快照不变", tempDiff == null, tempDiff);

            Check("C2 依据只含数量与通用原因，不含路径/ID/原文",
                BasisIsSafe(hit, fixtures)
                && BasisIsSafe(historyOnly, fixtures)
                && BasisIsSafe(boundary, fixtures)
                && BasisIsSafe(historyObject, fixtures)
                && BasisIsSafe(malformed, fixtures)
                && BasisIsSafe(missing, fixtures)
                && BasisIsSafe(missingRoot, fixtures)
                && BasisIsSafe(unsupported, fixtures)
                && BasisIsSafe(tooDeep, fixtures)
                && BasisIsSafe(directory, fixtures));
        }

        private static bool BasisIsSafe(CheckItem item, string fixtures)
        {
            return item.Basis.IndexOf("2868840", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("2868841", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("AppState", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("DownloadsStoreRecentlyCompleted",
                    StringComparison.Ordinal) < 0
                && item.Basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0;
        }

        private static void ProcessFactChecks()
        {
            var absent = ProcessStatusProbe.ProbeP1(
                new FakeProcessFactSource(ProcessFactResult.Absent()));
            Check("P1 无进程 -> Absent/Verified",
                absent.Result == CheckResult.Absent
                && absent.Evi == Evidence.Verified
                && absent.Basis == "steam 进程 0 个");
            Check("P1 元数据与空期望",
                absent.Id == "P1" && absent.Key && absent.Group == "进程与环境"
                && !absent.Expected.HasValue && absent.App == Applicability.Applicable);

            var present = ProcessStatusProbe.ProbeP1(
                new FakeProcessFactSource(ProcessFactResult.Present(1)));
            Check("P1 进程与 StartTime 可读 -> Present/Verified",
                present.Result == CheckResult.Present
                && present.Evi == Evidence.Verified
                && present.Basis == "steam 进程 1 个；StartTime 可读");

            var multiple = ProcessStatusProbe.ProbeP1(
                new FakeProcessFactSource(ProcessFactResult.Present(3)));
            Check("P1 Present 依据只写数量与通用原因",
                multiple.Result == CheckResult.Present
                && multiple.Basis == "steam 进程 3 个；StartTime 可读");

            var queryFailed = ProcessStatusProbe.ProbeP1(
                new FakeProcessFactSource(ProcessFactResult.QueryFailed()));
            Check("P1 进程查询失败 -> Unknown/Unknown",
                queryFailed.Result == CheckResult.Unknown
                && queryFailed.Evi == Evidence.Unknown
                && queryFailed.Basis == "进程查询失败");

            var startTimeFailed = ProcessStatusProbe.ProbeP1(
                new FakeProcessFactSource(ProcessFactResult.StartTimeFailed(1)));
            Check("P1 StartTime 读取失败 -> Unknown/Unknown",
                startTimeFailed.Result == CheckResult.Unknown
                && startTimeFailed.Evi == Evidence.Unknown
                && startTimeFailed.Basis == "进程 StartTime 不可读");

            var disabled = ProcessStatusProbe.ProbeP1(ProcessFactSources.Default);
            Check("P1 默认来源未注入 -> Unknown/Unknown",
                disabled.Result == CheckResult.Unknown
                && disabled.Evi == Evidence.Unknown
                && disabled.Basis == "未注入进程事实来源");

            var simulation = ProcessStatusProbe.ProbeP1(ProcessFactSources.Simulation);
            Check("P1 模拟来源 -> Unknown/Unknown 且说明不检测",
                simulation.Result == CheckResult.Unknown
                && simulation.Evi == Evidence.Unknown
                && simulation.Basis == "模拟模式不检测本机进程");

            var nullSource = ProcessStatusProbe.ProbeP1(null);
            Check("P1 空来源 -> Unknown/Unknown",
                nullSource.Result == CheckResult.Unknown
                && nullSource.Evi == Evidence.Unknown
                && nullSource.Basis == "进程事实来源不可用");

            var throwing = ProcessStatusProbe.ProbeP1(new ThrowingProcessFactSource());
            Check("P1 来源异常不外泄 -> Unknown/Unknown",
                throwing.Result == CheckResult.Unknown
                && throwing.Evi == Evidence.Unknown
                && throwing.Basis == "进程查询失败"
                && throwing.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && throwing.Basis.IndexOf("InvalidOperation", StringComparison.Ordinal) < 0);

            bool zeroRejected = false;
            try
            {
                ProcessFactResult.Present(0);
            }
            catch (ArgumentOutOfRangeException)
            {
                zeroRejected = true;
            }
            Check("P1 Present 拒绝 0 进程", zeroRejected);

            IProcessFactSource uiSimulation = ProcessFactSources.ForUi(true);
            Check("UI 模拟接线不选 Live 来源",
                uiSimulation != null && !(uiSimulation is LiveProcessFactSource));
            Check("UI 模拟接线 P1 维持 Unknown/Unknown",
                ProcessStatusProbe.ProbeP1(uiSimulation).Result == CheckResult.Unknown
                && ProcessStatusProbe.ProbeP1(uiSimulation).Evi == Evidence.Unknown);

            IProcessFactSource uiLive = ProcessFactSources.ForUi(false);
            Check("UI 正常接线使用 Live 来源",
                uiLive is LiveProcessFactSource);

            string runnerRoot = Path.Combine(FixtureRoot(), "c1c4-valid");
            DiagnosticsRun runnerPresent = DiagnosticsRunner.Run(
                runnerRoot, false,
                new FakeProcessFactSource(ProcessFactResult.Present(1)));
            Check("Runner 注入进程事实后 P1 生效",
                runnerPresent.Count == 22
                && FindItem(runnerPresent.Items, "P1").Result == CheckResult.Present
                && FindItem(runnerPresent.Items, "P1").Evi == Evidence.Verified);

            DiagnosticsRun runnerSimulation = DiagnosticsRunner.Run(
                runnerRoot, false, ProcessFactSources.Simulation);
            Check("Runner 模拟来源 P1 维持 Unknown/Unknown",
                runnerSimulation.Count == 22
                && FindItem(runnerSimulation.Items, "P1").Result == CheckResult.Unknown
                && FindItem(runnerSimulation.Items, "P1").Evi == Evidence.Unknown
                && FindItem(runnerSimulation.Items, "P1").Basis == "模拟模式不检测本机进程");

            Check("P1 依据不含路径/异常/PID/用户名/启动时间",
                P1BasisSafe(absent)
                && P1BasisSafe(present)
                && P1BasisSafe(queryFailed)
                && P1BasisSafe(startTimeFailed)
                && P1BasisSafe(disabled)
                && P1BasisSafe(simulation));
        }

        private static bool P1BasisSafe(CheckItem item)
        {
            return item.Basis.IndexOf("\\", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("/", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("InvalidOperation", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("PID", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("User", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("steam.exe", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static void LoadedModuleProbeChecks()
        {
            string fixtures = FixtureRoot();
            string root = Path.Combine(fixtures, "c1c4-valid");

            var notRunning = LoadedModuleProbe.ProbeE1(
                Path.Combine(fixtures, "c1-missing-root"),
                new FakeModuleFactSource(ModuleFactResult.NotRunning()));
            Check("E1 无进程 -> NotApplicable 且明确未运行",
                notRunning.App == Applicability.NotApplicable
                && notRunning.Result == CheckResult.Unknown
                && notRunning.Evi == Evidence.Unknown
                && notRunning.Basis.Contains("未运行")
                && notRunning.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            Check("E1 元数据与空期望",
                notRunning.Id == "E1" && notRunning.Key && notRunning.Group == "加载态"
                && !notRunning.Expected.HasValue);

            var disabled = LoadedModuleProbe.ProbeE1(root, ModuleFactSources.Default);
            Check("E1 默认来源未注入 -> Unknown/Unknown",
                disabled.Result == CheckResult.Unknown
                && disabled.Evi == Evidence.Unknown
                && disabled.Basis == "未注入模块事实来源");

            var simulation = LoadedModuleProbe.ProbeE1(root, ModuleFactSources.Simulation);
            Check("E1 模拟来源 -> Unknown/Unknown 且说明不检测",
                simulation.Result == CheckResult.Unknown
                && simulation.Evi == Evidence.Unknown
                && simulation.Basis == "模拟模式不检测本机进程模块");

            var queryFailed = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.QueryFailed()));
            Check("E1 模块枚举失败 -> Unknown/Unknown",
                queryFailed.Result == CheckResult.Unknown
                && queryFailed.Evi == Evidence.Unknown
                && queryFailed.Basis == "模块枚举失败");

            var throwing = LoadedModuleProbe.ProbeE1(root, new ThrowingModuleFactSource());
            Check("E1 来源异常不外泄 -> Unknown/Unknown",
                throwing.Result == CheckResult.Unknown
                && throwing.Evi == Evidence.Unknown
                && throwing.Basis == "模块查询失败"
                && throwing.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && throwing.Basis.IndexOf("InvalidOperation", StringComparison.Ordinal) < 0);

            var nullSource = LoadedModuleProbe.ProbeE1(root, null);
            Check("E1 空来源 -> Unknown/Unknown",
                nullSource.Result == CheckResult.Unknown
                && nullSource.Evi == Evidence.Unknown
                && nullSource.Basis == "模块事实来源不可用");

            var targetFromRoot = new ModuleFact(
                "dwmapi.dll", Path.Combine(root, "bin", "dwmapi.dll"));
            var present = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { targetFromRoot })));
            Check("E1 目标模块来自选中根 -> Present/Verified",
                present.Result == CheckResult.Present
                && present.Evi == Evidence.Verified
                && present.Basis == "来自所选 Steam 根的已知目标模块 1 个");

            var pairSource = new CountingModuleFactSource(ModuleFactResult.Available(
                new[] { targetFromRoot }));
            LoadedModuleEvaluation pairPresent = LoadedModuleProbe.ProbeE1AndE2(
                root, pairSource, ExpectedProfile.Main);
            Check("E1/E2 共享同一次模块事实快照",
                pairSource.Reads == 1
                && pairPresent.E1.Result == CheckResult.Present
                && pairPresent.E2.Result == CheckResult.Absent
                && pairPresent.E2.Expected == CheckResult.Present
                && pairPresent.E2.Evi == Evidence.Verified
                && pairPresent.E2.ConformanceKind == Conformance.Deviate);
            var legacySource = new CountingModuleFactSource(
                ModuleFactResult.Available(new[] { targetFromRoot }));
            CheckItem legacyE1 = LoadedModuleProbe.ProbeE1(root, legacySource);
            Check("E1 独立入口仍只读一次且不附带 E2",
                legacyE1.Id == "E1"
                && legacySource.Reads == 1
                && legacyE1.Result == CheckResult.Present
                && !legacyE1.Expected.HasValue);
            Check("E2 大号 + 根内目标模块 -> 偏离且依据不含敏感内容",
                pairPresent.E2.App == Applicability.Applicable
                && pairPresent.E2.Basis.Contains("不一致")
                && E1BasisSafe(pairPresent.E2));

            var pairAbsentSource = new CountingModuleFactSource(
                ModuleFactResult.Available(new ModuleFact[0]));
            LoadedModuleEvaluation pairAbsent = LoadedModuleProbe.ProbeE1AndE2(
                root, pairAbsentSource, ExpectedProfile.Main);
            Check("E2 大号 + 无根内目标模块 -> 一致",
                pairAbsentSource.Reads == 1
                && pairAbsent.E1.Result == CheckResult.Absent
                && pairAbsent.E2.Result == CheckResult.Present
                && pairAbsent.E2.Expected == CheckResult.Present
                && pairAbsent.E2.Evi == Evidence.Verified
                && pairAbsent.E2.ConformanceKind == Conformance.Conform
                && pairAbsent.E2.Basis.Contains("一致"));

            var pairUnset = LoadedModuleProbe.ProbeE1AndE2(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { targetFromRoot })), ExpectedProfile.Unset);
            Check("E2 未设置 profile -> Unknown 且不编造一致/偏离",
                pairUnset.E2.Result == CheckResult.Unknown
                && pairUnset.E2.Evi == Evidence.Unknown
                && !pairUnset.E2.Expected.HasValue
                && pairUnset.E2.Basis.Contains("未设置"));

            var pairSt = LoadedModuleProbe.ProbeE1AndE2(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { targetFromRoot })), ExpectedProfile.AltSt);
            var pairOst = LoadedModuleProbe.ProbeE1AndE2(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { targetFromRoot })), ExpectedProfile.AltOst);
            Check("E2 ST/OST 加载映射未证实 -> Unknown",
                pairSt.E2.Result == CheckResult.Unknown
                && pairOst.E2.Result == CheckResult.Unknown
                && pairSt.E2.Basis.Contains("未证实")
                && pairOst.E2.Basis.Contains("未证实")
                && !pairSt.E2.Expected.HasValue
                && !pairOst.E2.Expected.HasValue);

            var pairNotRunning = LoadedModuleProbe.ProbeE1AndE2(
                root, new FakeModuleFactSource(ModuleFactResult.NotRunning()),
                ExpectedProfile.Main);
            Check("E2 Steam 未运行 -> NotApplicable",
                pairNotRunning.E1.App == Applicability.NotApplicable
                && pairNotRunning.E2.App == Applicability.NotApplicable
                && pairNotRunning.E2.Result == CheckResult.Unknown
                && !pairNotRunning.E2.Expected.HasValue);

            var pairSimulation = LoadedModuleProbe.ProbeE1AndE2(
                root, ModuleFactSources.Simulation, ExpectedProfile.Main);
            Check("E2 模拟模式 -> Unknown 且不编造一致/偏离",
                pairSimulation.E2.Result == CheckResult.Unknown
                && pairSimulation.E2.Evi == Evidence.Unknown
                && pairSimulation.E2.Basis.Contains("模拟")
                && pairSimulation.E2.Expected == CheckResult.Present);

            var pairQueryFailed = LoadedModuleProbe.ProbeE1AndE2(
                root, new FakeModuleFactSource(ModuleFactResult.QueryFailed()),
                ExpectedProfile.Main);
            Check("E2 模块事实不可读 -> Unknown",
                pairQueryFailed.E2.Result == CheckResult.Unknown
                && pairQueryFailed.E2.Basis == "模块枚举失败");

            var pairInvalidRoot = LoadedModuleProbe.ProbeE1AndE2(
                Path.Combine(fixtures, "c1-missing-root"),
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })),
                ExpectedProfile.Main);
            Check("E2 E1 未得到 Verified 结果 -> Unknown",
                pairInvalidRoot.E1.Result == CheckResult.Unknown
                && pairInvalidRoot.E2.Result == CheckResult.Unknown
                && pairInvalidRoot.E2.Evi == Evidence.Unknown
                && pairInvalidRoot.E2.Expected == CheckResult.Present
                && pairInvalidRoot.E2.Basis == "E1 未得到可核对的模块来源");
            Check("E2 依据不含路径/模块名/PID/用户名/异常",
                E1BasisSafe(pairPresent.E2)
                && E1BasisSafe(pairAbsent.E2)
                && E1BasisSafe(pairUnset.E2)
                && E1BasisSafe(pairSt.E2)
                && E1BasisSafe(pairOst.E2)
                && E1BasisSafe(pairNotRunning.E2)
                && E1BasisSafe(pairSimulation.E2)
                && E1BasisSafe(pairQueryFailed.E2)
                && E1BasisSafe(pairInvalidRoot.E2));

            var systemOnly = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[]
                    {
                        new ModuleFact(
                            "winmm.dll",
                            Path.Combine(Path.GetPathRoot(root), "Windows", "System32", "winmm.dll"))
                    })));
            Check("E1 仅系统目录同名模块 -> Absent/Verified",
                systemOnly.Result == CheckResult.Absent
                && systemOnly.Evi == Evidence.Verified
                && systemOnly.Basis == "已知目标模块 1 个，均不在所选 Steam 根");

            string siblingRoot = root + "-sibling";
            var prefixOnly = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[]
                    {
                        new ModuleFact(
                            "dwmapi.dll",
                            Path.Combine(siblingRoot, "bin", "dwmapi.dll"))
                    })));
            Check("E1 严格目录边界：前缀相同但非子目录 -> Absent",
                prefixOnly.Result == CheckResult.Absent
                && prefixOnly.Evi == Evidence.Verified);

            var caseVariant = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[]
                    {
                        new ModuleFact(
                            "DWMAPI.DLL",
                            Path.Combine(root, "BIN", "DWMAPI.DLL"))
                    })));
            Check("E1 根内大小写不同仍为 Present",
                caseVariant.Result == CheckResult.Present
                && caseVariant.Evi == Evidence.Verified);

            var nonTarget = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { new ModuleFact("unknown.dll", Path.Combine(root, "unknown.dll")) })));
            Check("E1 仅未登记模块 -> Absent 且不误报",
                nonTarget.Result == CheckResult.Absent
                && nonTarget.Evi == Evidence.Verified
                && nonTarget.Basis == "未发现已知目标模块");

            var empty = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(new ModuleFact[0])));
            Check("E1 可枚举但无目标模块 -> Absent/Verified",
                empty.Result == CheckResult.Absent
                && empty.Evi == Evidence.Verified
                && empty.Basis == "未发现已知目标模块");

            var allTargets = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[]
                    {
                        new ModuleFact("XInput1_4.dll", Path.Combine(root, "XInput1_4.dll")),
                        new ModuleFact("winmm.dll", Path.Combine(root, "winmm.dll")),
                        new ModuleFact("OpenSteamTool.dll", Path.Combine(root, "OpenSteamTool.dll")),
                        new ModuleFact("dwmapi.dll", Path.Combine(root, "bin", "dwmapi.dll"))
                    })));
            Check("E1 K1/K2 四个已知目标名均纳入比较",
                allTargets.Result == CheckResult.Present
                && allTargets.Evi == Evidence.Verified
                && allTargets.Basis == "来自所选 Steam 根的已知目标模块 4 个");
            Check("E1 已知目标名来自 K1/K2 且仅按文件名识别",
                ModuleFactSource.IsTargetName("XInput1_4.dll")
                && ModuleFactSource.IsTargetName(@"C:\Steam\bin\dwmapi.dll")
                && ModuleFactSource.IsTargetName("winmm.dll")
                && ModuleFactSource.IsTargetName("OpenSteamTool.dll")
                && !ModuleFactSource.IsTargetName("unknown.dll"));

            var nullModule = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new ModuleFact[] { null })));
            Check("E1 空模块事实 -> Unknown 而非 Absent",
                nullModule.Result == CheckResult.Unknown
                && nullModule.Evi == Evidence.Unknown
                && nullModule.Basis == "模块事实不可用");

            var missingSource = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { new ModuleFact("dwmapi.dll", null) })));
            Check("E1 目标模块来源为空 -> Unknown 而非 Absent",
                missingSource.Result == CheckResult.Unknown
                && missingSource.Evi == Evidence.Unknown
                && missingSource.Basis == "目标模块来源不可读");

            var relativeSource = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { new ModuleFact("dwmapi.dll", @"bin\dwmapi.dll") })));
            Check("E1 目标模块来源非绝对路径 -> Unknown 而非 Absent",
                relativeSource.Result == CheckResult.Unknown
                && relativeSource.Evi == Evidence.Unknown
                && relativeSource.Basis == "目标模块来源不可读");

            string driveRelative = Path.GetPathRoot(root).Substring(0, 2) + @"bin\dwmapi.dll";
            var driveRelativeSource = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { new ModuleFact("dwmapi.dll", driveRelative) })));
            Check("E1 盘符相对模块路径 -> Unknown",
                driveRelativeSource.Result == CheckResult.Unknown
                && driveRelativeSource.Basis == "目标模块来源不可读");

            var rootRelativeSource = LoadedModuleProbe.ProbeE1(
                root, new FakeModuleFactSource(ModuleFactResult.Available(
                    new[] { new ModuleFact("dwmapi.dll", @"\bin\dwmapi.dll") })));
            Check("E1 根相对模块路径 -> Unknown",
                rootRelativeSource.Result == CheckResult.Unknown
                && rootRelativeSource.Basis == "目标模块来源不可读");

            var missingRoot = LoadedModuleProbe.ProbeE1(
                Path.Combine(fixtures, "c1-missing-root"),
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            Check("E1 根目录不存在 -> Unknown 而非 Absent",
                missingRoot.Result == CheckResult.Unknown
                && missingRoot.Basis == "Steam 根目录不存在");

            var fileRoot = LoadedModuleProbe.ProbeE1(
                Path.Combine(root, "config", "config.vdf"),
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            Check("E1 根路径是文件 -> Unknown 而非 Absent",
                fileRoot.Result == CheckResult.Unknown
                && fileRoot.Basis == "Steam 根路径不是目录");

            var relativeRoot = LoadedModuleProbe.ProbeE1(
                "relative-steam-root",
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            Check("E1 根路径非绝对 -> Unknown 而非 Absent",
                relativeRoot.Result == CheckResult.Unknown
                && relativeRoot.Basis == "Steam 根路径不是绝对路径");

            var driveRelativeRoot = LoadedModuleProbe.ProbeE1(
                Path.GetPathRoot(root).Substring(0, 2) + "steam-root",
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            Check("E1 盘符相对根路径 -> Unknown",
                driveRelativeRoot.Result == CheckResult.Unknown
                && driveRelativeRoot.Basis == "Steam 根路径不是绝对路径");

            var rootRelativeRoot = LoadedModuleProbe.ProbeE1(
                @"\steam-root",
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            Check("E1 根相对根路径 -> Unknown",
                rootRelativeRoot.Result == CheckResult.Unknown
                && rootRelativeRoot.Basis == "Steam 根路径不是绝对路径");

            IModuleFactSource uiSimulation = ModuleFactSources.ForUi(true);
            Check("UI 模拟接线不选 Live 模块来源",
                uiSimulation != null && !(uiSimulation is LiveModuleFactSource));
            Check("UI 模拟接线 E1 维持 Unknown/Unknown",
                LoadedModuleProbe.ProbeE1(root, uiSimulation).Result == CheckResult.Unknown
                && LoadedModuleProbe.ProbeE1(root, uiSimulation).Evi == Evidence.Unknown);

            IModuleFactSource uiLive = ModuleFactSources.ForUi(false);
            Check("UI 正常接线使用 Live 模块来源",
                uiLive is LiveModuleFactSource);

            DiagnosticsRun runnerE1 = DiagnosticsRunner.Run(
                root, false, ProcessFactSources.Default,
                new FakeModuleFactSource(ModuleFactResult.Available(new[] { targetFromRoot })));
            CheckItem runnerE1Item = FindItem(runnerE1.Items, "E1");
            CheckItem runnerP1Item = FindItem(runnerE1.Items, "P1");
            Check("Runner 注入模块事实后 E1 生效",
                runnerE1.Count == 22
                && runnerE1Item != null
                && runnerE1Item.Result == CheckResult.Present
                && runnerE1Item.Evi == Evidence.Verified
                && runnerP1Item != null
                && runnerP1Item.Result == CheckResult.Unknown);

            var runnerPairSource = new CountingModuleFactSource(
                ModuleFactResult.Available(new[] { targetFromRoot }));
            DiagnosticsRun runnerMain = DiagnosticsRunner.Run(
                root, false, ProcessFactSources.Default, runnerPairSource,
                ExpectedProfile.Main);
            CheckItem runnerMainE1 = FindItem(runnerMain.Items, "E1");
            CheckItem runnerMainE2 = FindItem(runnerMain.Items, "E2");
            Check("Runner 大号 profile 使用同一次模块快照判 E2 偏离",
                runnerPairSource.Reads == 1
                && runnerMainE1 != null
                && runnerMainE1.Result == CheckResult.Present
                && runnerMainE2 != null
                && runnerMainE2.Result == CheckResult.Absent
                && runnerMainE2.Expected == CheckResult.Present
                && runnerMainE2.Evi == Evidence.Verified
                && E1BasisSafe(runnerMainE2));

            var runnerAltSource = new CountingModuleFactSource(
                ModuleFactResult.Available(new[] { targetFromRoot }));
            DiagnosticsRun runnerAlt = DiagnosticsRunner.Run(
                root, false, ProcessFactSources.Default, runnerAltSource,
                ExpectedProfile.AltSt);
            CheckItem runnerAltE2 = FindItem(runnerAlt.Items, "E2");
            Check("Runner 小号-ST 不判 E2 一致/偏离",
                runnerAltSource.Reads == 1
                && runnerAltE2 != null
                && runnerAltE2.Result == CheckResult.Unknown
                && !runnerAltE2.Expected.HasValue);

            Check("E1 依据不含路径/模块名/PID/用户名/异常",
                E1BasisSafe(notRunning)
                && E1BasisSafe(disabled)
                && E1BasisSafe(simulation)
                && E1BasisSafe(queryFailed)
                && E1BasisSafe(throwing)
                && E1BasisSafe(nullSource)
                && E1BasisSafe(present)
                && E1BasisSafe(systemOnly)
                && E1BasisSafe(prefixOnly)
                && E1BasisSafe(caseVariant)
                && E1BasisSafe(nonTarget)
                && E1BasisSafe(empty)
                && E1BasisSafe(allTargets)
                && E1BasisSafe(nullModule)
                && E1BasisSafe(missingSource)
                && E1BasisSafe(relativeSource)
                && E1BasisSafe(driveRelativeSource)
                && E1BasisSafe(rootRelativeSource)
                && E1BasisSafe(missingRoot)
                && E1BasisSafe(fileRoot)
                && E1BasisSafe(relativeRoot)
                && E1BasisSafe(driveRelativeRoot)
                && E1BasisSafe(rootRelativeRoot)
                && runnerE1Item != null
                && E1BasisSafe(runnerE1Item));
        }

        private static bool E1BasisSafe(CheckItem item)
        {
            return item.Basis.IndexOf("\\", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("/", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("dwmapi", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("winmm", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("XInput", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("OpenSteam", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("InvalidOperation", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("PID", StringComparison.Ordinal) < 0
                && item.Basis.IndexOf("User", StringComparison.OrdinalIgnoreCase) < 0
                && item.Basis.IndexOf("steam.exe", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static void DirectoryCountProbeChecks()
        {
            string fixtures = FixtureRoot();

            // 空目录无法用 Git fixture 表达；在仓库外临时根中创建纯虚构空目录验证 0。
            string emptyRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxCount-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(emptyRoot, "c3-empty", "config", "st-plug-in"));
            Directory.CreateDirectory(Path.Combine(emptyRoot, "c6-empty", "userdata"));
            var c3Empty = DirectoryCountProbe.ProbeC3(Path.Combine(emptyRoot, "c3-empty"));
            Check("C3 空目录 -> Present/Verified/0",
                c3Empty.Item.Result == CheckResult.Present
                && c3Empty.Item.Evi == Evidence.Verified
                && c3Empty.Count == 0);
            var c6Empty = DirectoryCountProbe.ProbeC6(Path.Combine(emptyRoot, "c6-empty"));
            Check("C6 空 userdata -> Absent/Verified/0",
                c6Empty.Item.Result == CheckResult.Absent
                && c6Empty.Item.Evi == Evidence.Verified
                && c6Empty.Count == 0);

            var c3Missing = DirectoryCountProbe.ProbeC3(Path.Combine(fixtures, "c3-missing"));
            Check("C3 目标目录缺失 -> Present/Verified/0",
                c3Missing.Item.Result == CheckResult.Present
                && c3Missing.Item.Evi == Evidence.Verified
                && c3Missing.Count == 0);
            Check("C3 目标缺失依据只写固定原因与数量",
                c3Missing.Item.Basis == "目录不存在，条目 0 个");

            var c3Multi = DirectoryCountProbe.ProbeC3(Path.Combine(fixtures, "c3-multi"));
            Check("C3 文件与子目录均计数 -> 2/Absent",
                c3Multi.Item.Result == CheckResult.Absent
                && c3Multi.Item.Evi == Evidence.Verified
                && c3Multi.Count == 2);
            Check("C3 多条目依据不输出真实名称",
                c3Multi.Item.Basis == "目录条目 2 个"
                && c3Multi.Item.Basis.IndexOf("a.txt", StringComparison.Ordinal) < 0
                && c3Multi.Item.Basis.IndexOf("sub", StringComparison.Ordinal) < 0);

            var c3TargetFile = DirectoryCountProbe.ProbeC3(
                Path.Combine(fixtures, "c3-target-file"));
            Check("C3 同名目标是文件 -> Unknown/Unknown",
                c3TargetFile.Item.Result == CheckResult.Unknown
                && c3TargetFile.Item.Evi == Evidence.Unknown
                && !c3TargetFile.Count.HasValue);
            Check("C3 同名文件依据说明目录不可用",
                c3TargetFile.Item.Basis.Contains("不是目录"));

            var c3ConfigFile = DirectoryCountProbe.ProbeC3(
                Path.Combine(fixtures, "c3-config-file"));
            Check("C3 config 是文件 -> Unknown",
                c3ConfigFile.Item.Result == CheckResult.Unknown
                && c3ConfigFile.Item.Evi == Evidence.Unknown
                && !c3ConfigFile.Count.HasValue);

            var c3MissingRoot = DirectoryCountProbe.ProbeC3(
                Path.Combine(fixtures, "c3-missing-root"));
            Check("C3 Steam 根不可用 -> Unknown",
                c3MissingRoot.Item.Result == CheckResult.Unknown
                && c3MissingRoot.Item.Evi == Evidence.Unknown
                && !c3MissingRoot.Count.HasValue);
            Check("C3 根不可用依据不伪装成 0",
                c3MissingRoot.Item.Basis.Contains("根目录不存在"));

            var c3RootFile = DirectoryCountProbe.ProbeC3(
                Path.Combine(fixtures, "k1-present", "XInput1_4.dll"));
            Check("C3 Steam 根是文件 -> Unknown",
                c3RootFile.Item.Result == CheckResult.Unknown
                && !c3RootFile.Count.HasValue);

            var c6Multi = DirectoryCountProbe.ProbeC6(Path.Combine(fixtures, "c6-multi"));
            Check("C6 纯数字直接子目录 -> 2/Present",
                c6Multi.Item.Result == CheckResult.Present
                && c6Multi.Item.Evi == Evidence.Verified
                && c6Multi.Count == 2);
            Check("C6 计数过滤非数字目录与数字文件",
                c6Multi.Count == 2);
            Check("C6 依据不输出账号目录名",
                c6Multi.Item.Basis == "数字账号目录 2 个"
                && c6Multi.Item.Basis.IndexOf("123", StringComparison.Ordinal) < 0
                && c6Multi.Item.Basis.IndexOf("456", StringComparison.Ordinal) < 0);

            var c6Missing = DirectoryCountProbe.ProbeC6(Path.Combine(fixtures, "c6-missing"));
            Check("C6 userdata 明确缺失 -> Absent/Verified/0",
                c6Missing.Item.Result == CheckResult.Absent
                && c6Missing.Item.Evi == Evidence.Verified
                && c6Missing.Count == 0);
            Check("C6 缺失依据只写数量与固定原因",
                c6Missing.Item.Basis == "userdata 不存在，数字账号目录 0 个");

            var c6File = DirectoryCountProbe.ProbeC6(Path.Combine(fixtures, "c6-file"));
            Check("C6 userdata 同名文件 -> Unknown/Unknown",
                c6File.Item.Result == CheckResult.Unknown
                && c6File.Item.Evi == Evidence.Unknown
                && !c6File.Count.HasValue);
            Check("C6 同名文件依据说明不是目录",
                c6File.Item.Basis.Contains("不是目录"));

            var c6MissingRoot = DirectoryCountProbe.ProbeC6(
                Path.Combine(fixtures, "c6-missing-root"));
            Check("C6 Steam 根不可用 -> Unknown",
                c6MissingRoot.Item.Result == CheckResult.Unknown
                && c6MissingRoot.Item.Evi == Evidence.Unknown
                && !c6MissingRoot.Count.HasValue);

            var c6RootFile = DirectoryCountProbe.ProbeC6(
                Path.Combine(fixtures, "k1-present", "XInput1_4.dll"));
            Check("C6 Steam 根是文件 -> Unknown",
                c6RootFile.Item.Result == CheckResult.Unknown
                && !c6RootFile.Count.HasValue);
        }

        private static void LandingDirectoryProbeChecks()
        {
            string fixtures = FixtureRoot();
            string validRoot = Path.Combine(fixtures, "c1c4-valid");

            CheckItem valid = LandingDirectoryProbe.ProbeS1(validRoot);
            Check("S1 虚构 fixture 目录结果已确定且证据为 Inferred",
                (valid.Result == CheckResult.Present || valid.Result == CheckResult.Absent)
                && valid.Evi == Evidence.Inferred
                && valid.Expected == null
                && valid.Basis.Contains("目录存在"));
            Check("S1 依据不含路径/SID/用户名/异常原文",
                valid.Basis.IndexOf(validRoot, StringComparison.OrdinalIgnoreCase) < 0
                && valid.Basis.IndexOf("S-1-", StringComparison.Ordinal) < 0
                && (Environment.UserName.Length == 0
                    || valid.Basis.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0)
                && valid.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0);

            CheckItem missing = LandingDirectoryProbe.ProbeS1(
                Path.Combine(fixtures, "c1-missing-root"));
            Check("S1 根缺失 -> Absent/Inferred",
                missing.Result == CheckResult.Absent
                && missing.Evi == Evidence.Inferred
                && missing.Basis.Contains("目录不存在"));

            CheckItem file = LandingDirectoryProbe.ProbeS1(
                Path.Combine(fixtures, "k1-present", "XInput1_4.dll"));
            Check("S1 同名文件 -> Absent/Inferred",
                file.Result == CheckResult.Absent
                && file.Evi == Evidence.Inferred
                && file.Basis.Contains("不是目录"));

            CheckItem empty = LandingDirectoryProbe.ProbeS1(string.Empty);
            Check("S1 空根 -> Unknown/Unknown",
                empty.Result == CheckResult.Unknown
                && empty.Evi == Evidence.Unknown);

            CheckItem invalid = LandingDirectoryProbe.ProbeS1("C:\\bad\0path");
            Check("S1 非法路径 -> Unknown/Unknown",
                invalid.Result == CheckResult.Unknown
                && invalid.Evi == Evidence.Unknown);

            string tempRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxS1-" + Guid.NewGuid().ToString("N"));
            string allowed = Path.Combine(tempRoot, "allowed");
            Directory.CreateDirectory(allowed);
            Check("S1 temp ACL 允许当前用户写入", TryAddCurrentUserAllow(allowed));
            SortedDictionary<string, FixtureEntry> before = CaptureFixtureTree(tempRoot);
            CheckItem allowedItem = LandingDirectoryProbe.ProbeS1(allowed);
            SortedDictionary<string, FixtureEntry> after = CaptureFixtureTree(tempRoot);
            Check("S1 temp 普通目录 ACL 推断可写",
                allowedItem.Result == CheckResult.Present
                && allowedItem.Evi == Evidence.Inferred
                && allowedItem.Basis.Contains("可写"));
            string allowedDiff = CompareFixtureSnapshots(before, after);
            Check("S1 temp 目录探测前后快照不变", allowedDiff == null, allowedDiff);

            string target = Path.Combine(tempRoot, "reparse-target");
            string link = Path.Combine(tempRoot, "reparse-link");
            Directory.CreateDirectory(target);
            if (TryCreateJunction(link, target))
            {
                SortedDictionary<string, FixtureEntry> beforeReparse =
                    CaptureFixtureTree(tempRoot);
                CheckItem reparse = LandingDirectoryProbe.ProbeS1(link);
                SortedDictionary<string, FixtureEntry> afterReparse =
                    CaptureFixtureTree(tempRoot);
                Check("S1 reparse 点 -> Unknown/Unknown",
                    reparse.Result == CheckResult.Unknown
                    && reparse.Evi == Evidence.Unknown
                    && reparse.Basis.Contains("重解析点"));
                string reparseDiff = CompareFixtureSnapshots(beforeReparse, afterReparse);
                Check("S1 reparse 点探测前后快照不变", reparseDiff == null, reparseDiff);
            }
        }

        private static bool TryAddCurrentUserAllow(string path)
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null || identity.User == null) return false;
                    DirectorySecurity security = Directory.GetAccessControl(path);
                    security.AddAccessRule(new FileSystemAccessRule(
                        identity.User,
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    Directory.SetAccessControl(path, security);
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryCreateJunction(string link, string target)
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (Process process = Process.Start(start))
                {
                    if (process == null) return false;
                    process.WaitForExit();
                    return process.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void StorageSpaceProbeChecks()
        {
            string fixtures = FixtureRoot();
            string validRoot = Path.Combine(fixtures, "c1c4-valid");

            var valid = StorageSpaceProbe.ProbeS2(validRoot);
            Check("S2 虚构 fixture 得到已核实数值",
                valid.Item.Result == CheckResult.Present
                && valid.Item.Evi == Evidence.Verified
                && valid.FreeBytes.HasValue
                && valid.FreeBytes.Value >= 0);
            Check("S2 依据只写字节数且不含绝对路径",
                valid.Item.Basis.Contains("字节")
                && valid.Item.Basis.IndexOf(validRoot, StringComparison.OrdinalIgnoreCase) < 0);

            var nullRoot = StorageSpaceProbe.ProbeS2(null);
            var emptyRoot = StorageSpaceProbe.ProbeS2(string.Empty);
            var whiteRoot = StorageSpaceProbe.ProbeS2("   ");
            var relativeRoot = StorageSpaceProbe.ProbeS2("relative-path");
            var driveRelativeRoot = StorageSpaceProbe.ProbeS2("C:relative-path");
            var rootedRelativeRoot = StorageSpaceProbe.ProbeS2(@"\relative-path");
            var malformedRoot = StorageSpaceProbe.ProbeS2("C:\\bad\0path");
            var uncRoot = StorageSpaceProbe.ProbeS2(@"\\server\share");

            Check("S2 null/空/相对/盘符相对/畸形/UNC 根均 Unknown/null",
                IsUnknownWithoutValue(nullRoot)
                && IsUnknownWithoutValue(emptyRoot)
                && IsUnknownWithoutValue(whiteRoot)
                && IsUnknownWithoutValue(relativeRoot)
                && IsUnknownWithoutValue(driveRelativeRoot)
                && IsUnknownWithoutValue(rootedRelativeRoot)
                && IsUnknownWithoutValue(malformedRoot)
                && IsUnknownWithoutValue(uncRoot));
            Check("S2 无效根不把失败当 0",
                !nullRoot.FreeBytes.HasValue
                && !emptyRoot.FreeBytes.HasValue
                && !relativeRoot.FreeBytes.HasValue
                && !driveRelativeRoot.FreeBytes.HasValue
                && !rootedRelativeRoot.FreeBytes.HasValue
                && !malformedRoot.FreeBytes.HasValue
                && !uncRoot.FreeBytes.HasValue);
            Check("S2 失败依据只写通用原因且不含绝对路径",
                HasGenericS2Failure(nullRoot)
                && HasGenericS2Failure(emptyRoot)
                && HasGenericS2Failure(whiteRoot)
                && HasGenericS2Failure(relativeRoot)
                && HasGenericS2Failure(driveRelativeRoot)
                && HasGenericS2Failure(rootedRelativeRoot)
                && HasGenericS2Failure(malformedRoot)
                && HasGenericS2Failure(uncRoot)
                && nullRoot.Item.Basis.IndexOf(fixtures, StringComparison.OrdinalIgnoreCase) < 0
                && nullRoot.Item.Basis.IndexOf(validRoot, StringComparison.OrdinalIgnoreCase) < 0);
        }

        private static bool IsUnknownWithoutValue(StorageSpaceResult result)
        {
            return result.Item.Result == CheckResult.Unknown
                && result.Item.Evi == Evidence.Unknown
                && !result.FreeBytes.HasValue;
        }

        private static bool HasGenericS2Failure(StorageSpaceResult result)
        {
            return result.Item.Basis.StartsWith(
                       "无法读取目标盘可用空间：", StringComparison.Ordinal)
                && result.Item.Basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && result.Item.Basis.IndexOf("\\", StringComparison.Ordinal) < 0;
        }

        private static void BackupStagingProbeChecks()
        {
            string fixtures = FixtureRoot();
            string steam = Path.Combine(fixtures, "c1c4-valid");
            string backup = Path.Combine(fixtures, "s3-backups");

            SortedDictionary<string, FixtureEntry> before = CaptureFixtureTree(backup);
            var present = BackupStagingProbe.ProbeS3(steam, backup);
            SortedDictionary<string, FixtureEntry> after = CaptureFixtureTree(backup);
            Check("S3 虚构 fixture 得到已核实 4 条 / 8 字节",
                present.Item.Result == CheckResult.Present
                && present.Item.Evi == Evidence.Verified
                && present.EntryCount == 4
                && present.TotalBytes == 8);
            Check("S3 依据保留精确字节且不含文件名/路径",
                present.Item.Basis == "备份暂存区条目 4 条，合计 8 字节"
                && S3BasisSafe(present.Item, steam, backup));
            string diff = CompareFixtureSnapshots(before, after);
            Check("S3 fixture 探测前后快照不变", diff == null, diff);

            var missing = BackupStagingProbe.ProbeS3(
                steam, Path.Combine(fixtures, "s3-missing"));
            Check("S3 备份目录缺失 -> Absent/Verified/0/0",
                missing.Item.Result == CheckResult.Absent
                && missing.Item.Evi == Evidence.Verified
                && missing.EntryCount == 0
                && missing.TotalBytes == 0);
            Check("S3 缺失目录明示 0 条 0 字节",
                missing.Item.Basis == "备份目录不存在，条目 0 条，合计 0 字节"
                && S3BasisSafe(missing.Item, steam, backup));

            string emptyRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxS3Empty-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(emptyRoot);
            try
            {
                var empty = BackupStagingProbe.ProbeS3(steam, emptyRoot);
                Check("S3 空备份目录 -> Present/Verified/0/0",
                    empty.Item.Result == CheckResult.Present
                    && empty.Item.Evi == Evidence.Verified
                    && empty.EntryCount == 0
                    && empty.TotalBytes == 0);
                Check("S3 空目录依据保留 0 字节",
                    empty.Item.Basis == "备份暂存区条目 0 条，合计 0 字节"
                    && S3BasisSafe(empty.Item, steam, emptyRoot));
            }
            finally
            {
                Directory.Delete(emptyRoot, false);
            }

            string linkTestRoot = Path.Combine(
                Path.GetTempPath(), "SteamToolboxS3Link-" + Guid.NewGuid().ToString("N"));
            string scanRoot = Path.Combine(linkTestRoot, "scan");
            string targetRoot = Path.Combine(linkTestRoot, "target");
            string link = Path.Combine(scanRoot, "linked");
            Directory.CreateDirectory(scanRoot);
            Directory.CreateDirectory(targetRoot);
            bool junctionCreated = false;
            try
            {
                junctionCreated = TryCreateJunction(link, targetRoot);
                if (junctionCreated)
                {
                    var linked = BackupStagingProbe.ProbeS3(steam, scanRoot);
                    Check("S3 备份目录内重解析点 -> Unknown 而非不完整的精确总量",
                        IsUnknownS3(linked)
                        && linked.Item.Basis.Contains("重解析点")
                        && S3BasisSafe(linked.Item, steam, scanRoot));
                }
            }
            finally
            {
                if (junctionCreated) Directory.Delete(link, false);
                Directory.Delete(scanRoot, false);
                Directory.Delete(targetRoot, false);
                Directory.Delete(linkTestRoot, false);
            }

            var fileRoot = BackupStagingProbe.ProbeS3(
                steam, Path.Combine(backup, "note.txt"));
            Check("S3 备份根是文件 -> Unknown/Unknown/无值",
                fileRoot.Item.Result == CheckResult.Unknown
                && fileRoot.Item.Evi == Evidence.Unknown
                && !fileRoot.EntryCount.HasValue
                && !fileRoot.TotalBytes.HasValue);
            Check("S3 文件根依据说明不是目录且不泄露名称",
                fileRoot.Item.Basis.Contains("不是目录")
                && S3BasisSafe(fileRoot.Item, steam, backup));

            var noRoot = BackupStagingProbe.ProbeS3(steam, null);
            var blankRoot = BackupStagingProbe.ProbeS3(steam, "   ");
            var relativeRoot = BackupStagingProbe.ProbeS3(steam, "relative-backup");
            Check("S3 无/空白/相对备份根 -> Unknown/Unknown/无值",
                IsUnknownS3(noRoot) && IsUnknownS3(blankRoot) && IsUnknownS3(relativeRoot));
            Check("S3 无备份根依据不伪装成 0",
                noRoot.Item.Basis == "无法统计备份暂存区：未提供备份根"
                && blankRoot.Item.Basis == "无法统计备份暂存区：未提供备份根"
                && relativeRoot.Item.Basis.Contains("完整绝对路径"));

            var sameRoot = BackupStagingProbe.ProbeS3(steam, steam);
            var insideSteam = BackupStagingProbe.ProbeS3(
                steam, Path.Combine(steam, "config"));
            var parentOfSteam = BackupStagingProbe.ProbeS3(steam, fixtures);
            Check("S3 备份根等于/位于/包含 Steam 根 -> 保守拒绝",
                IsUnknownS3(sameRoot) && IsUnknownS3(insideSteam) && IsUnknownS3(parentOfSteam));
            Check("S3 Steam 重叠依据明确且不含路径",
                sameRoot.Item.Basis.Contains("Steam 根")
                && S3BasisSafe(sameRoot.Item, steam, backup)
                && S3BasisSafe(insideSteam.Item, steam, backup)
                && S3BasisSafe(parentOfSteam.Item, steam, backup));

            var tooMany = BackupStagingProbe.ProbeS3(steam, backup, 2, 64);
            var tooDeep = BackupStagingProbe.ProbeS3(steam, backup, 100, 1);
            var badLimit = BackupStagingProbe.ProbeS3(steam, backup, -1, 64);
            Check("S3 条目/深度/参数上限 -> Unknown 而非 0",
                IsUnknownS3(tooMany) && IsUnknownS3(tooDeep) && IsUnknownS3(badLimit));
            Check("S3 限制依据说明上限类型且不含路径",
                tooMany.Item.Basis.Contains("条目数超过上限")
                && tooDeep.Item.Basis.Contains("嵌套深度超过上限")
                && tooMany.Item.Basis.IndexOf("payload", StringComparison.Ordinal) < 0
                && tooDeep.Item.Basis.IndexOf("snap", StringComparison.Ordinal) < 0);

            long total;
            Check("S3 大小累加溢出返回失败",
                !BackupStagingProbe.TryAddSize(long.MaxValue, 1, out total));
            Check("S3 大小累加边界允许恰好 long.MaxValue",
                BackupStagingProbe.TryAddSize(long.MaxValue - 1, 1, out total)
                && total == long.MaxValue);
            Check("S3 大小累加拒绝负数",
                !BackupStagingProbe.TryAddSize(0, -1, out total));

            CheckS3UnreadableDirectory(steam, fixtures);
        }

        private static bool IsUnknownS3(BackupStagingResult result)
        {
            return result.Item.Result == CheckResult.Unknown
                && result.Item.Evi == Evidence.Unknown
                && !result.EntryCount.HasValue
                && !result.TotalBytes.HasValue;
        }

        private static bool S3BasisSafe(CheckItem item, string steam, string backup)
        {
            string basis = item.Basis ?? string.Empty;
            return basis.IndexOf(steam, StringComparison.OrdinalIgnoreCase) < 0
                && basis.IndexOf(backup, StringComparison.OrdinalIgnoreCase) < 0
                && basis.IndexOf("payload", StringComparison.Ordinal) < 0
                && basis.IndexOf("note.txt", StringComparison.Ordinal) < 0
                && basis.IndexOf("alpha", StringComparison.Ordinal) < 0
                && basis.IndexOf("snap", StringComparison.Ordinal) < 0
                && basis.IndexOf("Exception", StringComparison.Ordinal) < 0
                && basis.IndexOf("Unauthorized", StringComparison.Ordinal) < 0
                && basis.IndexOf("\\", StringComparison.Ordinal) < 0
                && basis.IndexOf("/", StringComparison.Ordinal) < 0;
        }

        private static void CheckS3UnreadableDirectory(string steam, string fixtures)
        {
            string root = Path.Combine(
                Path.GetTempPath(), "SteamToolboxS3Acl-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(root, "payload");
            Directory.CreateDirectory(root);
            File.WriteAllText(file, "x");

            SecurityIdentifier user = null;
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    user = identity.User;
                }
            }
            catch (SecurityException)
            {
            }

            if (user == null)
            {
                File.Delete(file);
                Directory.Delete(root, false);
                Check("S3 ACL 测试用户可用", false);
                return;
            }

            var deny = new FileSystemAccessRule(
                user, FileSystemRights.ListDirectory, AccessControlType.Deny);
            try
            {
                DirectorySecurity security = Directory.GetAccessControl(root);
                security.AddAccessRule(deny);
                Directory.SetAccessControl(root, security);

                var denied = BackupStagingProbe.ProbeS3(steam, root);
                Check("S3 目录枚举权限拒绝 -> Unknown/Unknown/无值",
                    IsUnknownS3(denied));
                Check("S3 权限失败依据不冒充 0 且不含路径/异常",
                    denied.Item.Basis.Contains("无权限")
                    && S3BasisSafe(denied.Item, steam, fixtures));
            }
            finally
            {
                DirectorySecurity restored = Directory.GetAccessControl(root);
                restored.RemoveAccessRuleSpecific(deny);
                Directory.SetAccessControl(root, restored);
                File.Delete(file);
                Directory.Delete(root, false);
            }
        }

        private static void VdfParserLimitChecks()
        {
            int limit = ConfigFileProbe.MaxBytes;

            var exact = VdfParser.Parse(
                new StringReader(new string(' ', limit)), limit);
            Check("VDF 恰好达到字符上限仍可解析",
                exact.Status == VdfReadStatus.Ok);

            var longBare = VdfParser.Parse(
                new StringReader(new string('x', limit + 1)), limit);
            Check("VDF 超长裸词 -> TooLarge", longBare.Status == VdfReadStatus.TooLarge);

            var longComment = VdfParser.Parse(
                new StringReader("//" + new string('x', limit)), limit);
            Check("VDF 超长注释 -> TooLarge", longComment.Status == VdfReadStatus.TooLarge);

            var duplicateTime = VdfParser.Parse(new StringReader(
                "\"users\" { \"1001\" { \"MostRecent\" \"1\" "
                + "\"Timestamp\" \"1700000000\" \"Timestamp\" \"bad\" } }"), 4096);
            Check("A1 最近记录含重复或无效时间不建立可靠候选",
                duplicateTime.Status == VdfReadStatus.Ok
                && duplicateTime.MostRecentAccountCount == 1
                && duplicateTime.MostRecentWithoutTimestamp);
        }

        private static void DiagnosticsRunnerChecks()
        {
            const string expectedOrder =
                "P1,P2,P3,K1,K2,K3,K4,E1,E2,E3,C1,C2,C3,C4,C5,C6,A1,A2,A3,S1,S2,S3";
            string root = Path.Combine(FixtureRoot(), "c1c4-valid");
            string backupRoot = Path.Combine(FixtureRoot(), "s3-backups");
            CheckItem directS1 = LandingDirectoryProbe.ProbeS1(root);

            var catalog = DiagnosticCatalog.Items;
            int catalogKeys = 0;
            int catalogReal = 0;
            var catalogIds = new List<string>();
            var uniqueIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in catalog)
            {
                if (definition.Key) catalogKeys++;
                if (definition.IsRealProbe) catalogReal++;
                catalogIds.Add(definition.Id);
                uniqueIds.Add(definition.Id);
            }

            Check("Catalog 22 项", catalog.Count == 22);
            Check("Catalog 9 关键项", catalogKeys == 9);
            Check("Catalog 17 真实探测 / 5 占位",
                catalogReal == 17 && catalog.Count - catalogReal == 5);
            Check("Catalog ID 唯一", uniqueIds.Count == catalog.Count);
            Check("Catalog 顺序对齐 STATES",
                string.Join(",", catalogIds.ToArray()) == expectedOrder);
            DiagnosticDefinition catalogA1 = null;
            DiagnosticDefinition catalogA2 = null;
            foreach (var definition in catalog)
            {
                if (definition.Id == "A1") catalogA1 = definition;
                if (definition.Id == "A2") catalogA2 = definition;
            }
            Check("Catalog A1 已接入真实探测，A2 仍为占位",
                catalogA1 != null && catalogA1.Probe == DiagnosticProbeKind.A1
                && catalogA2 != null && catalogA2.Probe == DiagnosticProbeKind.None);
            DiagnosticDefinition catalogE2 = null;
            foreach (var definition in catalog)
                if (definition.Id == "E2") catalogE2 = definition;
            Check("Catalog E2 已接入真实探测",
                catalogE2 != null && catalogE2.Probe == DiagnosticProbeKind.E2);

            int defaultExecuted = CountExecutedDefinitions(catalog, false);
            int defaultPlaceholders = catalog.Count - defaultExecuted;
            var run = DiagnosticsRunner.Run(root, false);
            int defaultUnresolved = CountResult(run.Items, CheckResult.Pending)
                + CountResult(run.Items, CheckResult.Unknown);
            Check("Runner default 22 项", run.Items.Count == 22);
            Check("Runner default 9 关键项", CountKeys(run.Items) == 9);
            Check("Runner default 15 项真实定义 / 7 项占位",
                defaultExecuted == 15 && defaultPlaceholders == 7);
            Check("Runner default 10 项有确定结果 / P1/E1/E2 未注入 Unknown",
                run.Items.Count - defaultUnresolved == 10);
            Check("Runner default 顺序对齐 STATES",
                string.Join(",", JoinItemIds(run.Items).ToArray()) == expectedOrder);
            bool metadataAligned = true;
            for (int i = 0; i < catalog.Count; i++)
            {
                if (run.Items[i].Id != catalog[i].Id
                    || run.Items[i].Name != catalog[i].Name
                    || run.Items[i].Group != catalog[i].Group
                    || run.Items[i].Key != catalog[i].Key)
                {
                    metadataAligned = false;
                    break;
                }
            }
            Check("Runner 元数据来自 Catalog", metadataAligned);
            Check("Runner default Expected 全空", AllExpectedNull(run.Items));
            Check("Runner default 无 N/A", AllApplicable(run.Items));
            Check("Runner default 保留 K3 配对态",
                run.K3PairState == K3PairState.BothAbsent);
            Check("Runner default 其它全面项 Pending 且注明需全面诊断",
                FullOnlyState(run.Items, CheckResult.Pending, "需全面诊断"));
            Check("Runner default 仅 4 项 Pending", CountResult(run.Items, CheckResult.Pending) == 4);
            Check("Runner default 其余 8 项 Unknown（含 P1/E1/E2 未注入）",
                CountResult(run.Items, CheckResult.Unknown) == 8);
            CheckItem runnerP1 = FindItem(run.Items, "P1");
            Check("Runner default P1 不读取本机进程且 Unknown/Unknown",
                runnerP1 != null
                && runnerP1.Result == CheckResult.Unknown
                && runnerP1.Evi == Evidence.Unknown
                && runnerP1.Basis == "未注入进程事实来源"
                && runnerP1.Basis.IndexOf("StartTime 可读", StringComparison.Ordinal) < 0);
            CheckItem runnerE1 = FindItem(run.Items, "E1");
            Check("Runner default E1 未注入且 Unknown/Unknown",
                runnerE1 != null
                && runnerE1.Result == CheckResult.Unknown
                && runnerE1.Evi == Evidence.Unknown
                && runnerE1.Basis == "未注入模块事实来源"
                && runnerE1.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            CheckItem runnerE2 = FindItem(run.Items, "E2");
            Check("Runner default E2 未注入且 Unknown/Unknown，期望为空",
                runnerE2 != null
                && runnerE2.Result == CheckResult.Unknown
                && runnerE2.Evi == Evidence.Unknown
                && !runnerE2.Expected.HasValue
                && runnerE2.Basis == "未注入模块事实来源"
                && runnerE2.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            CheckItem runnerC1 = FindItem(run.Items, "C1");
            CheckItem runnerC2 = FindItem(run.Items, "C2");
            CheckItem runnerC3 = FindItem(run.Items, "C3");
            CheckItem runnerC4 = FindItem(run.Items, "C4");
            CheckItem runnerC5 = FindItem(run.Items, "C5");
            CheckItem runnerA3 = FindItem(run.Items, "A3");
            CheckItem runnerA1 = FindItem(run.Items, "A1");
            CheckItem runnerA2 = FindItem(run.Items, "A2");
            CheckItem runnerS1 = FindItem(run.Items, "S1");
            CheckItem runnerS2 = FindItem(run.Items, "S2");
            CheckItem runnerS3 = FindItem(run.Items, "S3");
            Check("Runner default C1/C3/C4/S2 已接入真实探测",
                runnerC1 != null && runnerC3 != null && runnerC4 != null
                && runnerS2 != null
                && runnerC1.Result == CheckResult.Present
                && runnerC1.Evi == Evidence.Verified
                && runnerC3.Result == CheckResult.Present
                && runnerC3.Evi == Evidence.Verified
                && runnerC4.Result == CheckResult.Present
                && runnerC4.Evi == Evidence.Verified
                && runnerS2.Result == CheckResult.Present
                && runnerS2.Evi == Evidence.Verified
                && runnerS2.Basis.Contains("字节"));
            Check("Runner default C5 未执行且为 Pending/需全面诊断",
                runnerC5 != null
                && runnerC5.Result == CheckResult.Pending
                && runnerC5.Evi == Evidence.Unknown
                && runnerC5.Basis.StartsWith("未执行", StringComparison.Ordinal)
                && runnerC5.Basis.IndexOf("未实现", StringComparison.Ordinal) < 0
                && runnerC5.Basis.Contains("需全面诊断"));
            Check("Runner default C2 已接入且为 Absent/Verified",
                runnerC2 != null
                && runnerC2.Result == CheckResult.Absent
                && runnerC2.Evi == Evidence.Verified
                && runnerC2.Basis == "未见注入痕迹（0 处）"
                && runnerC2.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            Check("Runner default S1 已接入且依据无路径",
                runnerS1 != null
                && runnerS1.Result == directS1.Result
                && runnerS1.Evi == Evidence.Inferred
                && runnerS1.Basis.Contains("目录存在")
                && runnerS1.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            Check("Runner default S2 强类型数值为已知非负值",
                run.S2FreeBytes.HasValue && run.S2FreeBytes.Value >= 0);
            Check("Runner default 无备份根参数时 S3 保守 Unknown",
                runnerS3 != null
                && runnerS3.Result == CheckResult.Unknown
                && runnerS3.Evi == Evidence.Unknown
                && runnerS3.Basis == "无法统计备份暂存区：未提供备份根"
                && !run.S3EntryCount.HasValue
                && !run.S3TotalBytes.HasValue);
            Check("Runner default C3 强类型计数为 0", run.C3Count == 0);
            DateTimeOffset expectedDefaultA3 = DateTimeOffset.FromUnixTimeSeconds(100);
            Check("Runner default A3 已接入且为历史时间 Present/Verified",
                runnerA3 != null
                && runnerA3.Result == CheckResult.Present
                && runnerA3.Evi == Evidence.Verified
                && run.A3LatestUtc.HasValue
                && run.A3LatestUtc.Value == expectedDefaultA3
                && runnerA3.Basis.Contains("最近历史登录时间"));
            Check("Runner default A1 已接入且无最近记录标识为 Unknown",
                runnerA1 != null
                && runnerA1.Result == CheckResult.Unknown
                && runnerA1.Evi == Evidence.Unknown
                && runnerA1.Basis == "没有最近记录标识");
            Check("Runner default A2 仍为 Unknown，不推断当前身份",
                runnerA2 != null && runnerA2.Result == CheckResult.Unknown
                && runnerA2.Evi == Evidence.Unknown);
            CheckItem runnerA1Candidate = FindItem(
                DiagnosticsRunner.Run(Path.Combine(FixtureRoot(), "a3-valid"), false).Items, "A1");
            Check("Runner A1 唯一候选 -> Present/Inferred，不升级为 Verified",
                runnerA1Candidate != null
                && runnerA1Candidate.Result == CheckResult.Present
                && runnerA1Candidate.Evi == Evidence.Inferred
                && runnerA1Candidate.Basis.Contains("不能证明当前会话身份"));
            CheckItem runnerC6 = FindItem(run.Items, "C6");
            Check("Runner default C6 未执行且不再写未实现",
                runnerC6 != null
                && runnerC6.Result == CheckResult.Pending
                && runnerC6.Basis.StartsWith("未执行", StringComparison.Ordinal)
                && runnerC6.Basis.IndexOf("未实现", StringComparison.Ordinal) < 0
                && runnerC6.Basis.Contains("需全面诊断"));
            Check("Runner default C6Count 保持未知", !run.C6Count.HasValue);
            Check("Runner default 无期望 -> L3 而非 L1",
                VerdictEvaluator.Evaluate(run.Items).Level == VerdictLevel.L3);

            int fullExecuted = CountExecutedDefinitions(catalog, true);
            int fullPlaceholders = catalog.Count - fullExecuted;
            var full = DiagnosticsRunner.Run(root, true);
            int fullUnresolved = CountResult(full.Items, CheckResult.Pending)
                + CountResult(full.Items, CheckResult.Unknown);
            Check("Runner full 22 项", full.Items.Count == 22);
            Check("Runner full 17 项真实定义 / 5 项占位",
                fullExecuted == 17 && fullPlaceholders == 5);
            Check("Runner full 12 项有确定结果 / P1/E1/E2 未注入 Unknown",
                full.Items.Count - fullUnresolved == 12);
            Check("Runner full 10 项 Unknown（含 P1/E1/E2 未注入）",
                CountResult(full.Items, CheckResult.Unknown) == 10);
            Check("Runner full 其它全面项 Unknown 且未实现",
                FullOnlyState(full.Items, CheckResult.Unknown, "未实现"));
            Check("Runner full 无 Pending", NoPending(full.Items));
            Check("Runner full Expected 全空", AllExpectedNull(full.Items));
            Check("Runner full 保留 K3 配对态",
                full.K3PairState == K3PairState.BothAbsent);
            CheckItem fullP1 = FindItem(full.Items, "P1");
            Check("Runner full P1 仍不读取本机进程且 Unknown/Unknown",
                fullP1 != null
                && fullP1.Result == CheckResult.Unknown
                && fullP1.Evi == Evidence.Unknown
                && fullP1.Basis == "未注入进程事实来源");
            CheckItem fullE1 = FindItem(full.Items, "E1");
            Check("Runner full E1 未注入且 Unknown/Unknown",
                fullE1 != null
                && fullE1.Result == CheckResult.Unknown
                && fullE1.Evi == Evidence.Unknown
                && fullE1.Basis == "未注入模块事实来源"
                && fullE1.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            CheckItem fullE2 = FindItem(full.Items, "E2");
            Check("Runner full E2 未注入且 Unknown/Unknown，期望为空",
                fullE2 != null
                && fullE2.Result == CheckResult.Unknown
                && fullE2.Evi == Evidence.Unknown
                && !fullE2.Expected.HasValue
                && fullE2.Basis == "未注入模块事实来源");
            CheckItem fullC2 = FindItem(full.Items, "C2");
            CheckItem fullC3 = FindItem(full.Items, "C3");
            CheckItem fullC5 = FindItem(full.Items, "C5");
            CheckItem fullA3 = FindItem(full.Items, "A3");
            CheckItem fullA1 = FindItem(full.Items, "A1");
            CheckItem fullA2 = FindItem(full.Items, "A2");
            CheckItem fullC6 = FindItem(full.Items, "C6");
            CheckItem fullS1 = FindItem(full.Items, "S1");
            CheckItem fullS2 = FindItem(full.Items, "S2");
            CheckItem fullS3 = FindItem(full.Items, "S3");
            Check("Runner full C3/C6/S2 已实际探测",
                fullC3 != null && fullC6 != null && fullS2 != null
                && fullC3.Result == CheckResult.Present
                && fullC3.Evi == Evidence.Verified
                && fullC6.Result == CheckResult.Absent
                && fullC6.Evi == Evidence.Verified
                && fullS2.Result == CheckResult.Present
                && fullS2.Evi == Evidence.Verified
                && fullS2.Basis.Contains("字节"));
            Check("Runner full C2 已接入且为 Absent/Verified",
                fullC2 != null
                && fullC2.Result == CheckResult.Absent
                && fullC2.Evi == Evidence.Verified
                && fullC2.Basis == "未见注入痕迹（0 处）"
                && fullC2.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            Check("Runner full S1 已接入且依据无路径",
                fullS1 != null
                && fullS1.Result == directS1.Result
                && fullS1.Evi == Evidence.Inferred
                && fullS1.Basis.Contains("目录存在")
                && fullS1.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            Check("Runner full S2 强类型数值为已知非负值",
                full.S2FreeBytes.HasValue && full.S2FreeBytes.Value >= 0);
            Check("Runner full 无备份根参数时 S3 保守 Unknown",
                fullS3 != null
                && fullS3.Result == CheckResult.Unknown
                && fullS3.Evi == Evidence.Unknown
                && fullS3.Basis == "无法统计备份暂存区：未提供备份根"
                && !full.S3EntryCount.HasValue
                && !full.S3TotalBytes.HasValue);
            Check("Runner full C3/C6 强类型计数均为 0",
                full.C3Count == 0 && full.C6Count == 0);
            Check("Runner full A3 已接入且为历史时间 Present/Verified",
                fullA3 != null
                && fullA3.Result == CheckResult.Present
                && fullA3.Evi == Evidence.Verified
                && full.A3LatestUtc.HasValue
                && full.A3LatestUtc.Value == expectedDefaultA3
                && fullA3.Basis.Contains("最近历史登录时间"));
            Check("Runner full A1 已接入且无最近记录标识为 Unknown",
                fullA1 != null
                && fullA1.Result == CheckResult.Unknown
                && fullA1.Evi == Evidence.Unknown
                && fullA1.Basis == "没有最近记录标识");
            Check("Runner full A2 仍为 Unknown，不推断当前身份",
                fullA2 != null && fullA2.Result == CheckResult.Unknown
                && fullA2.Evi == Evidence.Unknown);
            Check("Runner full C6 依据为明确缺失而非未实现",
                fullC6.Basis.Contains("0 个")
                && fullC6.Basis.IndexOf("未实现", StringComparison.Ordinal) < 0);
            Check("Runner full C5 已真实探测且缺失为 Absent/Verified",
                fullC5 != null
                && fullC5.Result == CheckResult.Absent
                && fullC5.Evi == Evidence.Verified
                && fullC5.Basis == "未发现 RememberedMachineID 记录"
                && fullC5.Basis.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0);
            var c5FullRun = DiagnosticsRunner.Run(
                Path.Combine(FixtureRoot(), "c5-valid"), true);
            CheckItem c5FullItem = FindItem(c5FullRun.Items, "C5");
            Check("Runner full C5 记录为 Present/Inferred 且依据脱敏",
                c5FullItem != null
                && c5FullItem.Result == CheckResult.Present
                && c5FullItem.Evi == Evidence.Inferred
                && c5FullItem.Basis.Contains("记录 4 条")
                && c5FullItem.Basis.Contains("有效性未联网验证"));
            Check("Runner full 无期望 -> L3 而非 L1",
                VerdictEvaluator.Evaluate(full.Items).Level == VerdictLevel.L3);

            var defaultWithBackup = DiagnosticsRunner.Run(root, false, backupRoot);
            Check("Runner default 显式备份根 -> S3 Present/Verified/4 条/8 字节",
                FindItem(defaultWithBackup.Items, "S3").Result == CheckResult.Present
                && FindItem(defaultWithBackup.Items, "S3").Evi == Evidence.Verified
                && defaultWithBackup.S3EntryCount == 4
                && defaultWithBackup.S3TotalBytes == 8
                && FindItem(defaultWithBackup.Items, "S3").Basis
                    == "备份暂存区条目 4 条，合计 8 字节");

            var fullWithBackup = DiagnosticsRunner.Run(root, true, backupRoot);
            Check("Runner full 显式备份根 -> S3 Present/Verified/4 条/8 字节",
                FindItem(fullWithBackup.Items, "S3").Result == CheckResult.Present
                && FindItem(fullWithBackup.Items, "S3").Evi == Evidence.Verified
                && fullWithBackup.S3EntryCount == 4
                && fullWithBackup.S3TotalBytes == 8);

            var settings = new AppSettings
            {
                SteamRoot = root,
                DataRoot = Path.GetTempPath(),
                BackupRoot = backupRoot
            };
            var firstWithSettings = DiagnosticsRunner.Run(
                settings.SteamRoot, false, settings.ResolvedBackupRoot);
            settings.BackupRoot = Path.Combine(FixtureRoot(), "s3-missing");
            var secondWithSettings = DiagnosticsRunner.Run(
                settings.SteamRoot, false, settings.ResolvedBackupRoot);
            Check("Runner 每次调用按最新 ResolvedBackupRoot 探测",
                firstWithSettings.S3EntryCount == 4
                && secondWithSettings.S3EntryCount == 0
                && FindItem(secondWithSettings.Items, "S3").Result == CheckResult.Absent);

            var first = run.Items[0];
            first.Result = CheckResult.Present;
            first.Basis = "mutated";
            var again = DiagnosticsRunner.Run(root, false);
            Check("Runner 跨次列表独立", !object.ReferenceEquals(run.Items, again.Items));
            Check("Runner 跨次项独立",
                again.Items[0].Result == CheckResult.Unknown
                && again.Items[0].Basis != "mutated");
        }

        private static int CountKeys(List<CheckItem> items)
        {
            int count = 0;
            foreach (var item in items) if (item.Key) count++;
            return count;
        }

        private static int CountExecutedDefinitions(
            IReadOnlyList<DiagnosticDefinition> catalog, bool full)
        {
            int count = 0;
            foreach (var definition in catalog)
            {
                if (definition.IsRealProbe && (full || !definition.FullOnly)) count++;
            }
            return count;
        }

        private static int CountResult(List<CheckItem> items, CheckResult result)
        {
            int count = 0;
            foreach (var item in items) if (item.Result == result) count++;
            return count;
        }

        private static bool AllExpectedNull(List<CheckItem> items)
        {
            foreach (var item in items) if (item.Expected.HasValue) return false;
            return true;
        }

        private static bool AllApplicable(List<CheckItem> items)
        {
            foreach (var item in items) if (item.App != Applicability.Applicable) return false;
            return true;
        }

        private static bool NoPending(List<CheckItem> items)
        {
            foreach (var item in items) if (item.Result == CheckResult.Pending) return false;
            return true;
        }

        private static bool FullOnlyState(
            List<CheckItem> items, CheckResult expected, string basisPart)
        {
            // C5/C6 已接入真实探测，仅由 Runner 的 full-only 分支单独校验。
            string[] ids = { "K4", "E3" };
            foreach (string id in ids)
            {
                CheckItem item = FindItem(items, id);
                if (item == null
                    || item.Result != expected
                    || item.Basis.IndexOf(basisPart, StringComparison.Ordinal) < 0)
                {
                    return false;
                }
            }
            return true;
        }

        private static CheckItem FindItem(List<CheckItem> items, string id)
        {
            foreach (var item in items) if (item.Id == id) return item;
            return null;
        }

        private static List<string> JoinItemIds(List<CheckItem> items)
        {
            var ids = new List<string>();
            foreach (var item in items) ids.Add(item.Id);
            return ids;
        }

        private static string FixtureRoot()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "steam-mock");
        }

        internal static SortedDictionary<string, FixtureEntry> CaptureFixtureTree(string root)
        {
            var entries = new SortedDictionary<string, FixtureEntry>(StringComparer.Ordinal);
            AddFixtureEntry(entries, root, ".");
            foreach (string path in Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                string relative = path.Substring(root.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                AddFixtureEntry(entries, path, relative);
            }
            return entries;
        }

        private static void AddFixtureEntry(
            SortedDictionary<string, FixtureEntry> entries, string path, string relative)
        {
            FileAttributes attributes = File.GetAttributes(path);
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            FileSystemInfo info;
            if (isDirectory)
            {
                info = new DirectoryInfo(path);
            }
            else
            {
                info = new FileInfo(path);
            }

            entries[relative] = new FixtureEntry
            {
                IsDirectory = isDirectory,
                Size = isDirectory ? 0 : ((FileInfo)info).Length,
                LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks,
                Sha256 = isDirectory ? string.Empty : ComputeSha256(path)
            };
        }

        private static string ComputeSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
            }
        }

        internal static string CompareFixtureSnapshots(
            SortedDictionary<string, FixtureEntry> before,
            SortedDictionary<string, FixtureEntry> after)
        {
            foreach (var pair in before)
            {
                FixtureEntry current;
                if (!after.TryGetValue(pair.Key, out current))
                {
                    return "删除：" + pair.Key;
                }

                FixtureEntry baseline = pair.Value;
                if (baseline.IsDirectory != current.IsDirectory)
                {
                    return "类型变化：" + pair.Key;
                }
                if (!baseline.IsDirectory && baseline.Size != current.Size)
                {
                    return "大小变化：" + pair.Key;
                }
                if (baseline.LastWriteUtcTicks != current.LastWriteUtcTicks)
                {
                    return "mtime 变化：" + pair.Key;
                }
                if (!baseline.IsDirectory
                    && !string.Equals(baseline.Sha256, current.Sha256, StringComparison.Ordinal))
                {
                    return "内容变化：" + pair.Key;
                }
            }

            foreach (var key in after.Keys)
            {
                if (!before.ContainsKey(key)) return "新增：" + key;
            }
            return null;
        }

        private static SortedDictionary<string, FixtureEntry> CloneSnapshot(
            SortedDictionary<string, FixtureEntry> source)
        {
            var copy = new SortedDictionary<string, FixtureEntry>(StringComparer.Ordinal);
            foreach (var pair in source)
            {
                copy[pair.Key] = new FixtureEntry
                {
                    IsDirectory = pair.Value.IsDirectory,
                    Size = pair.Value.Size,
                    LastWriteUtcTicks = pair.Value.LastWriteUtcTicks,
                    Sha256 = pair.Value.Sha256
                };
            }
            return copy;
        }

        private static FixtureEntry Entry(bool isDirectory, long size, long ticks, string sha256)
        {
            return new FixtureEntry
            {
                IsDirectory = isDirectory,
                Size = size,
                LastWriteUtcTicks = ticks,
                Sha256 = sha256
            };
        }

        private static void FixtureSnapshotComparatorChecks()
        {
            var baseline = new SortedDictionary<string, FixtureEntry>(StringComparer.Ordinal);
            baseline["."] = Entry(true, 0, 100, string.Empty);
            baseline["a.txt"] = Entry(false, 3, 200, "AAA");
            baseline["sub"] = Entry(true, 0, 300, string.Empty);

            Check("fixture 比较器：无变化",
                CompareFixtureSnapshots(baseline, CloneSnapshot(baseline)) == null);

            var added = CloneSnapshot(baseline);
            added["new.txt"] = Entry(false, 1, 400, "NEW");
            Check("fixture 比较器：发现新增",
                CompareFixtureSnapshots(baseline, added) == "新增：new.txt");

            var deleted = CloneSnapshot(baseline);
            deleted.Remove("a.txt");
            Check("fixture 比较器：发现删除",
                CompareFixtureSnapshots(baseline, deleted) == "删除：a.txt");

            var resized = CloneSnapshot(baseline);
            resized["a.txt"].Size++;
            Check("fixture 比较器：发现大小变化",
                CompareFixtureSnapshots(baseline, resized) == "大小变化：a.txt");

            var touched = CloneSnapshot(baseline);
            touched["a.txt"].LastWriteUtcTicks++;
            Check("fixture 比较器：发现 mtime 变化",
                CompareFixtureSnapshots(baseline, touched) == "mtime 变化：a.txt");

            var changed = CloneSnapshot(baseline);
            changed["a.txt"].Sha256 = "BBB";
            Check("fixture 比较器：发现内容变化",
                CompareFixtureSnapshots(baseline, changed) == "内容变化：a.txt");

            var typeChanged = CloneSnapshot(baseline);
            typeChanged["sub"] = Entry(false, 0, 300, string.Empty);
            Check("fixture 比较器：发现类型变化",
                CompareFixtureSnapshots(baseline, typeChanged) == "类型变化：sub");
        }

        private static void SettingsDefaults()
        {
            var d = AppSettings.DefaultDataRoot();
            Check("数据根非空", !string.IsNullOrWhiteSpace(d));
            Check("数据根为绝对路径", Path.IsPathRooted(d));
            Check("默认数据根属于当前用户",
                d == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamToolbox"));
            var settings = new AppSettings();
            Check("首次使用不假设 Steam 安装盘符", string.IsNullOrEmpty(settings.SteamRoot));
            Check("默认备份根跟随数据根", settings.ResolvedBackupRoot == Path.Combine(d, "backups"));
            var customBackup = new AppSettings
            {
                DataRoot = d,
                BackupRoot = Path.Combine(d, "snapshots")
            };
            Check("显式配置备份根优先于默认 backups",
                customBackup.ResolvedBackupRoot == Path.Combine(d, "snapshots"));
        }

        internal sealed class FixtureEntry
        {
            public bool IsDirectory;
            public long Size;
            public long LastWriteUtcTicks;
            public string Sha256;
        }

        private sealed class FakeProcessFactSource : IProcessFactSource
        {
            private readonly ProcessFactResult _result;

            public FakeProcessFactSource(ProcessFactResult result)
            {
                _result = result;
            }

            public ProcessFactResult Read()
            {
                return _result;
            }
        }

        private sealed class ThrowingProcessFactSource : IProcessFactSource
        {
            public ProcessFactResult Read()
            {
                throw new InvalidOperationException("must not leak");
            }
        }

        private sealed class FakeModuleFactSource : IModuleFactSource
        {
            private readonly ModuleFactResult _result;

            public FakeModuleFactSource(ModuleFactResult result)
            {
                _result = result;
            }

            public ModuleFactResult Read()
            {
                return _result;
            }
        }

        private sealed class ThrowingModuleFactSource : IModuleFactSource
        {
            public ModuleFactResult Read()
            {
                throw new InvalidOperationException("must not leak");
            }
        }

        private sealed class CountingModuleFactSource : IModuleFactSource
        {
            private readonly ModuleFactResult _result;

            public int Reads { get; private set; }

            public CountingModuleFactSource(ModuleFactResult result)
            {
                _result = result;
            }

            public ModuleFactResult Read()
            {
                Reads++;
                return _result;
            }
        }

        private static CheckItem It(string id, bool key, CheckResult result, CheckResult? expected, Evidence evi)
        {
            var i = new CheckItem(id, id, "g", key);
            i.Result = result;
            i.Expected = expected;
            i.Evi = evi;
            i.Basis = "selftest";
            return i;
        }

        private static bool NoVerdictWord(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("通过", StringComparison.Ordinal) < 0
                   && s.IndexOf("一致", StringComparison.Ordinal) < 0
                   && s.IndexOf("正常", StringComparison.Ordinal) < 0
                   && s.IndexOf("干净", StringComparison.Ordinal) < 0;
        }

        private static int CountOccurrences(string text, string needle)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }
            return count;
        }

        internal static void Check(string name, bool ok)
        {
            Check(name, ok, null);
        }

        internal static void Check(string name, bool ok, string detail)
        {
            _total++;
            if (!ok) _failures++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name
                + (!ok && !string.IsNullOrEmpty(detail) ? "：" + detail : string.Empty));
        }
    }
}
