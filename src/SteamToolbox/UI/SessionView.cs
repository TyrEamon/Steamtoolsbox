using System;
using System.Collections.Generic;
using SteamToolbox.Core;

namespace SteamToolbox.UI
{
    /// <summary>页面共享的只读视图数据。页面只读，不写真实目录。</summary>
    public sealed class SessionView
    {
        public AppSettings Settings;
        public OpLog Log;
        public List<CheckItem> Items;
        public VerdictSummary Verdict;
        public string ProfileName;
        public string DiagnosticRoot;
        public string LatestDiagnosticLog;
        public string DiagnosticLogError;
    }
}
