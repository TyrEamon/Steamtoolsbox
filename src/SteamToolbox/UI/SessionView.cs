using System;
using System.Collections.Generic;
using System.Globalization;
using SteamToolbox.Core;

namespace SteamToolbox.UI
{
    /// <summary>页面共享的只读视图数据。页面只读，不写真实目录。</summary>
    public sealed class SessionView
    {
        public AppSettings Settings;
        public OpLog Log;
        public List<CheckItem> Items;
        public long? S2FreeBytes;
        public VerdictSummary Verdict;
        public string ProfileName;
        public string DiagnosticRoot;
        public string LatestDiagnosticLog;
        public string DiagnosticLogError;

        public string ResultText(CheckItem item)
        {
            if (item.App == Applicability.NotApplicable) return "—";
            if (item.Id == "S2" && item.Result == CheckResult.Present
                && S2FreeBytes.HasValue)
            {
                long bytes = S2FreeBytes.Value;
                if (bytes >= 1024L * 1024 * 1024)
                    return (bytes / (1024d * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GiB";
                if (bytes >= 1024L * 1024)
                    return (bytes / (1024d * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
                if (bytes >= 1024)
                    return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }
            return CheckItem.ResultText(item.Result);
        }
    }
}
