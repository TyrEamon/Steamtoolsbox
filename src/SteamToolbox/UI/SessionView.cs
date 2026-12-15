using System;
using System.Collections.Generic;
using System.Globalization;
using SteamToolbox.App;
using SteamToolbox.Core;
using SteamToolbox.Core.State;

namespace SteamToolbox.UI
{
    /// <summary>页面共享的视图数据。诊断只读；备份页只按用户确认写入备份根。</summary>
    public sealed class SessionView
    {
        public AppSettings Settings;
        public OpLog Log;
        public bool IsSimulation;
        // 模拟模式由启动参数固定；备份页不得因设置页的临时修改而改读其他目录。
        public string SimulationSteamRoot;
        public string SimulationDataRoot;
        public string SimulationBackupRoot;
        public List<CheckItem> Items;
        public long? S2FreeBytes;
        public int? S3EntryCount;
        public long? S3TotalBytes;
        public DateTimeOffset? A3LatestUtc;
        public VerdictSummary Verdict;
        public ExpectedProfile ExpectedProfile;
        public ExpectedProfileReadStatus ExpectedProfileStatus;
        public string DiagnosticRoot;
        public string LatestDiagnosticLog;
        public string DiagnosticLogError;

        /// <summary>期望 profile 的显示名；实际值只来自 state.json，不是本次探测结果。</summary>
        public string ProfileName
        {
            get { return ExpectedProfiles.Display(ExpectedProfile); }
            set
            {
                ExpectedProfile parsed;
                if (ExpectedProfiles.TryParse(value, out parsed)) ExpectedProfile = parsed;
            }
        }

        /// <summary>从当前数据根重新读取 state.json；缺失、损坏或未知值一律回退未设置。</summary>
        public void ReloadExpectedProfile()
        {
            try
            {
                if (Settings != null)
                    LaunchOptions.ValidateDataRoot(Settings.SteamRoot, Settings.DataRoot);
            }
            catch (Exception)
            {
                ExpectedProfile = ExpectedProfile.Unset;
                ExpectedProfileStatus = ExpectedProfileReadStatus.InvalidRoot;
                return;
            }
            ExpectedProfileReadResult result = ExpectedProfileStore.Load(
                Settings == null ? null : Settings.DataRoot);
            ExpectedProfile = result.Profile;
            ExpectedProfileStatus = result.Status;
        }

        public string ResultText(CheckItem item)
        {
            if (item.App == Applicability.NotApplicable) return "—";
            if (item.Id == "A3" && item.Result == CheckResult.Present
                && item.Evi == Evidence.Verified && A3LatestUtc.HasValue)
            {
                return A3LatestUtc.Value.ToLocalTime()
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (item.Id == "S2" && item.Result == CheckResult.Present
                && S2FreeBytes.HasValue)
            {
                return FormatByteQuantity(S2FreeBytes.Value);
            }
            if (item.Id == "S3"
                && (item.Result == CheckResult.Present || item.Result == CheckResult.Absent)
                && S3EntryCount.HasValue && S3TotalBytes.HasValue)
            {
                return S3EntryCount.Value.ToString(CultureInfo.InvariantCulture)
                    + " 条 · " + FormatByteQuantity(S3TotalBytes.Value);
            }
            if (item.Id == "E2")
            {
                if (item.Result == CheckResult.Present) return "一致";
                if (item.Result == CheckResult.Absent) return "偏离";
            }
            return CheckItem.ResultText(item.Result);
        }

        private static string FormatByteQuantity(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024)
                return (bytes / (1024d * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GiB";
            if (bytes >= 1024L * 1024)
                return (bytes / (1024d * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
            if (bytes >= 1024)
                return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        /// <summary>
        /// A1 的首页摘要只说明是否存在“最近记录中的身份候选”，不声称当前会话就是该身份。
        /// </summary>
        public string AccountCandidateSummary(CheckItem item)
        {
            if (item == null) return "未知（尚未诊断）";
            if (item.App == Applicability.NotApplicable) return "未知（身份候选不可用）";
            if (item.Result == CheckResult.Pending) return "检测中";
            if (item.Result == CheckResult.Unknown || item.Evi != Evidence.Inferred)
                return "未知（最近记录候选无法确认）";
            if (item.Result == CheckResult.Present)
                return "存在最近记录候选（推断；未验证当前会话）";
            if (item.Result == CheckResult.Absent)
                return "未发现最近记录候选";
            return "未知（最近记录候选无法确认）";
        }

        /// <summary>
        /// E1 的首页摘要只回答“已知目标模块是否来自所选根”，不推断整体安全或 E2 一致。
        /// </summary>
        public string LoadedModuleSummary(CheckItem item)
        {
            if (item == null) return "未知（尚无加载结果）";
            if (item.App == Applicability.NotApplicable) return "不适用（Steam 未运行）";
            if (item.Result == CheckResult.Pending) return "检测中";
            if (item.Result == CheckResult.Unknown || item.Evi != Evidence.Verified)
                return "未知（模块来源无法确认）";
            if (item.Result == CheckResult.Present)
                return "命中：已知目标模块来自所选 Steam 根";
            if (item.Result == CheckResult.Absent)
                return "未命中：未发现已知目标模块来自所选 Steam 根";
            return "未知（模块来源无法确认）";
        }
    }
}
