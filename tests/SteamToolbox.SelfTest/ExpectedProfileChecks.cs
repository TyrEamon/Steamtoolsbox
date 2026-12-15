using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SteamToolbox.App;
using SteamToolbox.Core;
using SteamToolbox.Core.Diag;
using SteamToolbox.Core.State;
using SteamToolbox.UI;

namespace SteamToolbox.SelfTest
{
    internal static class ExpectedProfileChecks
    {
        public static void Run(Action<string, bool> check, string fixtureRoot)
        {
            string temp = Path.Combine(
                Path.GetTempPath(),
                "SteamToolbox-state-check-" + Guid.NewGuid().ToString("N"));
            try
            {
                StateFileChecks(check, temp);
                ProfileMappingChecks(check, fixtureRoot, temp);
            }
            finally
            {
                TryDeleteDirectory(temp);
            }
        }

        private static void StateFileChecks(Action<string, bool> check, string temp)
        {
            string dataA = Path.Combine(temp, "data-a");
            string dataB = Path.Combine(temp, "data-b");
            string dataC = Path.Combine(temp, "data-c");

            ExpectedProfileReadResult invalid = ExpectedProfileStore.Load("relative-data-root");
            check("相对数据根 -> 未设置/InvalidRoot",
                invalid.Profile == ExpectedProfile.Unset
                && invalid.Status == ExpectedProfileReadStatus.InvalidRoot);

            ExpectedProfileReadResult missing = ExpectedProfileStore.Load(dataA);
            check("state.json 缺失 -> 未设置/Missing，且读取不创建目录",
                missing.Profile == ExpectedProfile.Unset
                && missing.Status == ExpectedProfileReadStatus.Missing
                && !Directory.Exists(dataA));

            check("state.json 显式保存大号", ExpectedProfileStore.Save(dataA, ExpectedProfile.Main));
            ExpectedProfileReadResult main = ExpectedProfileStore.Load(dataA);
            check("state.json 回读大号",
                main.Profile == ExpectedProfile.Main
                && main.Status == ExpectedProfileReadStatus.Ok);
            string savedState = File.ReadAllText(StatePath(dataA), Encoding.UTF8);
            check("state.json 只保存稳定 token，不写临时路径",
                savedState.Contains("\"expectedProfile\":\"main\"")
                && !savedState.Contains(temp));

            check("state.json 可覆盖保存小号-ST",
                ExpectedProfileStore.Save(dataA, ExpectedProfile.AltSt));
            check("state.json 覆盖后回读小号-ST",
                ExpectedProfileStore.Load(dataA).Profile == ExpectedProfile.AltSt);

            check("state.json 可显式保存未设置",
                ExpectedProfileStore.Save(dataA, ExpectedProfile.Unset));
            check("state.json 未设置是有效值而非损坏",
                ExpectedProfileStore.Load(dataA).Status == ExpectedProfileReadStatus.Ok
                && ExpectedProfileStore.Load(dataA).Profile == ExpectedProfile.Unset);

            WriteState(dataA, "{");
            ExpectedProfileReadResult corrupt = ExpectedProfileStore.Load(dataA);
            check("state.json 损坏 -> 未设置/Corrupt",
                corrupt.Profile == ExpectedProfile.Unset
                && corrupt.Status == ExpectedProfileReadStatus.Corrupt);
            check("损坏的 state.json 不被 profile 保存覆盖",
                !ExpectedProfileStore.Save(dataA, ExpectedProfile.Main)
                && File.ReadAllText(StatePath(dataA), Encoding.UTF8) == "{");

            WriteState(dataA, "{\"version\":1,\"expectedProfile\":\"not-a-profile\"}");
            ExpectedProfileReadResult unknown = ExpectedProfileStore.Load(dataA);
            check("state.json 未知 profile -> 未设置/Unsupported",
                unknown.Profile == ExpectedProfile.Unset
                && unknown.Status == ExpectedProfileReadStatus.Unsupported);

            WriteState(dataA, "{\"version\":2,\"expectedProfile\":\"main\"}");
            check("state.json 未知版本 -> 未设置/Unsupported",
                ExpectedProfileStore.Load(dataA).Status == ExpectedProfileReadStatus.Unsupported);
            check("未知版本的 state.json 不被 profile 保存覆盖",
                !ExpectedProfileStore.Save(dataA, ExpectedProfile.AltSt)
                && File.ReadAllText(StatePath(dataA), Encoding.UTF8).Contains("\"version\":2"));

            WriteState(dataA, "{\"version\":1}");
            ExpectedProfileReadResult noField = ExpectedProfileStore.Load(dataA);
            check("state.json 缺少期望字段 -> 未设置/Missing",
                noField.Profile == ExpectedProfile.Unset
                && noField.Status == ExpectedProfileReadStatus.Missing);

            // 已有未知顶层字段必须保留，避免本切片保存 profile 时覆盖未来状态。
            WriteState(dataB, "{\"version\":1,\"expectedProfile\":\"main\",\"keep\":\"value\"}");
            check("state.json 保存保留其它顶层字段",
                ExpectedProfileStore.Save(dataB, ExpectedProfile.AltOst)
                && ExpectedProfileStore.Load(dataB).Profile == ExpectedProfile.AltOst
                && File.ReadAllText(StatePath(dataB), Encoding.UTF8).Contains("\"keep\"")
                && File.ReadAllText(StatePath(dataB), Encoding.UTF8).Contains("\"value\""));

            check("数据根变化后不从旧根回退",
                ExpectedProfileStore.Load(dataC).Status == ExpectedProfileReadStatus.Missing
                && ExpectedProfileStore.Load(dataC).Profile == ExpectedProfile.Unset
                && ExpectedProfileStore.Load(dataB).Profile == ExpectedProfile.AltOst);

            var view = new SessionView { Settings = new AppSettings { DataRoot = dataB } };
            view.ReloadExpectedProfile();
            check("SessionView 从当前数据根显示期望 profile",
                view.ExpectedProfile == ExpectedProfile.AltOst
                && view.ProfileName == "小号-OST");
            view.Settings.DataRoot = dataC;
            view.ReloadExpectedProfile();
            check("SessionView 数据根变化后回退未设置",
                view.ExpectedProfile == ExpectedProfile.Unset
                && view.ProfileName == "未设置"
                && view.ExpectedProfileStatus == ExpectedProfileReadStatus.Missing);

            string notDirectory = Path.Combine(temp, "not-a-directory");
            File.WriteAllText(notDirectory, "x", Encoding.UTF8);
            check("state.json 保存失败返回 false 而不抛出",
                !ExpectedProfileStore.Save(notDirectory, ExpectedProfile.Main));

            // 模拟数据根只使用调用方显式传入的路径；这里只写临时目录。
            string simSteam = Path.Combine(temp, "sim-steam");
            string simData = Path.Combine(temp, "sim-data");
            LaunchOptions options = LaunchOptions.Parse(new[]
            {
                "--simulation-root", simSteam,
                "--simulation-data-root", simData
            });
            AppSettings simulation = options.CreateSettings();
            check("模拟模式 profile 使用 --simulation-data-root",
                !simulation.PersistSettings
                && simulation.DataRoot == simData
                && ExpectedProfileStore.Save(simulation.DataRoot, ExpectedProfile.AltSt)
                && ExpectedProfileStore.Load(simulation.DataRoot).Profile == ExpectedProfile.AltSt
                && File.Exists(StatePath(simData)));
        }

        private static void ProfileMappingChecks(
            Action<string, bool> check, string fixtureRoot, string temp)
        {
            string root = Path.Combine(fixtureRoot, "a3-valid");
            CheckMapping(check, root, ExpectedProfile.Main,
                CheckResult.Absent, CheckResult.Absent);
            CheckMapping(check, root, ExpectedProfile.AltSt,
                CheckResult.Present, CheckResult.Absent);
            CheckMapping(check, root, ExpectedProfile.AltOst,
                CheckResult.Absent, CheckResult.Present);

            DiagnosticsRun plain = DiagnosticsRunner.Run(root, false);
            DiagnosticsRun mapped = DiagnosticsRunner.Run(root, false, ExpectedProfile.Main);
            CheckItem plainK1 = Find(plain.Items, "K1");
            CheckItem mappedK1 = Find(mapped.Items, "K1");
            CheckItem plainK2 = Find(plain.Items, "K2");
            CheckItem mappedK2 = Find(mapped.Items, "K2");
            check("profile 只写 Expected，不改变 K1/K2 实际结果与证据",
                plainK1 != null && mappedK1 != null
                && plainK2 != null && mappedK2 != null
                && plainK1.Result == mappedK1.Result
                && plainK1.Evi == mappedK1.Evi
                && plainK2.Result == mappedK2.Result
                && plainK2.Evi == mappedK2.Evi);
            check("profile 映射不会在 K3/E 等未判定时声称 L1",
                VerdictEvaluator.Evaluate(mapped.Items).Level != VerdictLevel.L1);

            DiagnosticsRun unset = DiagnosticsRunner.Run(root, false, ExpectedProfile.Unset);
            check("未设置 profile 时 K1/K2 期望为空", AllExpectedNull(unset.Items));

            DiagnosticsRun legacy = DiagnosticsRunner.Run(root, false);
            check("旧 DiagnosticsRunner 重载不改变 Expected", AllExpectedNull(legacy.Items));

            DiagnosticsRun withBackup = DiagnosticsRunner.Run(
                root, false, (string)null, ExpectedProfile.Main);
            CheckItem backupK1 = Find(withBackup.Items, "K1");
            check("无备份根的 profile 重载保留旧参数语义",
                backupK1 != null
                && backupK1.Expected == CheckResult.Absent
                && !withBackup.S3EntryCount.HasValue);

            // 诊断只读：传入 profile 不得读取或改写 state.json。
            string data = Path.Combine(temp, "read-only-data");
            WriteState(data, "{\"version\":1,\"expectedProfile\":\"main\"}");
            string statePath = StatePath(data);
            byte[] beforeBytes = File.ReadAllBytes(statePath);
            DateTime beforeWrite = File.GetLastWriteTimeUtc(statePath);
            DiagnosticsRunner.Run(root, false, ExpectedProfile.AltSt);
            byte[] afterBytes = File.ReadAllBytes(statePath);
            check("诊断传 profile 不改写 state.json",
                SameBytes(beforeBytes, afterBytes)
                && File.GetLastWriteTimeUtc(statePath) == beforeWrite);
        }

        private static void CheckMapping(
            Action<string, bool> check,
            string root,
            ExpectedProfile profile,
            CheckResult expectedK1,
            CheckResult expectedK2)
        {
            DiagnosticsRun run = DiagnosticsRunner.Run(root, false, profile);
            CheckItem k1 = Find(run.Items, "K1");
            CheckItem k2 = Find(run.Items, "K2");
            CheckItem e2 = Find(run.Items, "E2");
            bool otherExpected = false;
            foreach (CheckItem item in run.Items)
            {
                if (item.Id == "K1" || item.Id == "K2" || item.Id == "E2") continue;
                if (item.Expected.HasValue) otherExpected = true;
            }
            check("profile " + ExpectedProfiles.Display(profile) + " 只映射 K1/K2/E2 期望",
                k1 != null && k1.Expected == expectedK1
                && k2 != null && k2.Expected == expectedK2
                && e2 != null
                && e2.Expected == (profile == ExpectedProfile.Main
                    ? CheckResult.Present
                    : (CheckResult?)null)
                && !otherExpected);
        }

        private static CheckItem Find(IList<CheckItem> items, string id)
        {
            foreach (CheckItem item in items) if (item.Id == id) return item;
            return null;
        }

        private static bool AllExpectedNull(IList<CheckItem> items)
        {
            foreach (CheckItem item in items) if (item.Expected.HasValue) return false;
            return true;
        }

        private static bool SameBytes(byte[] left, byte[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }

        private static string StatePath(string dataRoot)
        {
            return Path.Combine(dataRoot, ExpectedProfileStore.StateFileName);
        }

        private static void WriteState(string dataRoot, string content)
        {
            Directory.CreateDirectory(dataRoot);
            File.WriteAllText(StatePath(dataRoot), content, new UTF8Encoding(false));
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception) { }
        }
    }
}
