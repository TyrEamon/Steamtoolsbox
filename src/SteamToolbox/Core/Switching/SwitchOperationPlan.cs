using System;
using System.Collections.Generic;
using System.IO;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 单个切换动作。所有路径均为相对于 Steam 根目录的相对路径，
    /// 绝对路径只在执行器内部拼接，避免进入普通日志。
    /// </summary>
    public sealed class SwitchOperation
    {
        internal SwitchOperation(
            int index,
            SwitchArea area,
            SwitchOpKind kind,
            string sourceRelative,
            string targetRelative,
            bool required,
            string note)
        {
            Index = index;
            Area = area;
            Kind = kind;
            SourceRelative = sourceRelative;
            TargetRelative = targetRelative;
            Required = required;
            Note = note;
        }

        public int Index { get; private set; }

        public SwitchArea Area { get; private set; }

        public SwitchOpKind Kind { get; private set; }

        public string SourceRelative { get; private set; }

        public string TargetRelative { get; private set; }

        public bool Required { get; private set; }

        public string Note { get; private set; }

        public string Text
        {
            get
            {
                return (Kind == SwitchOpKind.Move ? "移动 " : "复制 ")
                    + SourceRelative + " → " + TargetRelative;
            }
        }
    }

    public enum SwitchOpKind
    {
        Move,
        Copy
    }

    /// <summary>计划中明确不执行的动作及其原因（不是失败）。</summary>
    public sealed class SwitchSkippedAction
    {
        internal SwitchSkippedAction(string area, string reason)
        {
            Area = area;
            Reason = reason;
        }

        public string Area { get; private set; }

        public string Reason { get; private set; }
    }

    /// <summary>
    /// 把三预设计划解析成逐文件动作。解析在**任何写入之前**完成：
    /// manifest 白名单依赖 lua 原文，必须在 lua 被搬走之前读取。
    /// </summary>
    public sealed class SwitchOperationPlan
    {
        private readonly List<SwitchOperation> _operations = new List<SwitchOperation>();
        private readonly List<SwitchSkippedAction> _skipped = new List<SwitchSkippedAction>();
        private readonly List<string> _conflicts = new List<string>();

        internal SwitchOperationPlan(SwitchPreset preset, string steamRoot)
        {
            Preset = preset;
            SteamRoot = steamRoot;
        }

        public SwitchPreset Preset { get; private set; }

        public string SteamRoot { get; private set; }

        public IList<SwitchOperation> Operations { get { return _operations; } }

        public IList<SwitchSkippedAction> Skipped { get { return _skipped; } }

        /// <summary>阻断项。存在任何一条时执行器在写入前拒绝。</summary>
        public IList<string> Conflicts { get { return _conflicts; } }

        public bool HasConflicts { get { return _conflicts.Count > 0; } }

        internal void Add(SwitchOperation operation)
        {
            _operations.Add(operation);
        }

        internal void Skip(string area, string reason)
        {
            _skipped.Add(new SwitchSkippedAction(area, reason));
        }

        internal void Conflict(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return;
            for (int i = 0; i < _conflicts.Count; i++)
                if (string.Equals(_conflicts[i], reason, StringComparison.Ordinal)) return;
            _conflicts.Add(reason);
        }
    }

    /// <summary>
    /// 只读解析器：把预设展开为逐文件动作，不移动、不复制、不改名。
    /// 只做存在性判断与 lua→manifest 的白名单匹配。
    /// </summary>
    public static class SwitchOperationPlanner
    {
        public const string ConfigRelative = "config";
        public const string StLuaRelative = @"config\st-plug-in";
        // 旧脚本与真实 Steam 目录用的是不带连字符的 stplug-in；两种都要认。
        public const string AlternateStLuaRelative = @"config\stplug-in";
        public const string OstLuaRelative = @"config\lua";
        public const string ParkLuaRelative = @"config\_st_parked\lua";
        public const string ParkMainManifestRelative = @"config\_st_parked\manifest_main";
        public const string ParkCfgManifestRelative = @"config\_st_parked\manifest_cfg";
        public const string ParkOstRelative = @"config\_st_parked\ost";
        public const string ParkOstLuaRelative = @"config\_st_parked\ost\lua";
        public const string ParkInjectorRelative = @"config\_st_parked\XInput1_4.dll";
        public const string ConfigVdfRelative = @"config\config.vdf";
        public const string InjectorName = "XInput1_4.dll";
        public const string TomlName = "opensteamtool.toml";
        public const string TomlOffName = "opensteamtool.toml.off";

        public static readonly string[] OstFiles =
        {
            @"bin\dwmapi.dll",
            "winmm.dll",
            "OpenSteamTool.dll"
        };

        public static SwitchOperationPlan Build(
            SwitchPreset preset,
            string steamRoot,
            string ostSourceRoot)
        {
            string root;
            string reason;
            var plan = new SwitchOperationPlan(preset, null);
            if (!TryNormalizeDirectory(steamRoot, out root, out reason))
            {
                plan.Conflict("Steam 根目录无效：" + reason);
                return plan;
            }

            plan = new SwitchOperationPlan(preset, root);
            if (!Directory.Exists(root))
            {
                plan.Conflict("Steam 根目录不存在");
                return plan;
            }
            if (!Directory.Exists(Path.Combine(root, ConfigRelative)))
            {
                plan.Conflict("config 目录不存在，无法创建目录级快照");
                return plan;
            }

            if (preset == SwitchPreset.Main)
            {
                BuildMain(plan, root);
            }
            else if (preset == SwitchPreset.AltSt)
            {
                BuildAltSt(plan, root);
            }
            else
            {
                BuildAltOst(plan, root, ostSourceRoot);
            }

            DetectDuplicateTargets(plan);
            return plan;
        }

        /// <summary>
        /// 解析 ST lua 目录的真实相对路径：优先本地实际存在的那个，
        /// 都不存在时按 docs 的 st-plug-in 返回（后续步骤会以“目录不存在、无可搬”跳过）。
        /// </summary>
        public static string ResolveStLuaRelative(string steamRoot)
        {
            try
            {
                if (!string.IsNullOrEmpty(steamRoot))
                {
                    if (Directory.Exists(Path.Combine(steamRoot, StLuaRelative))) return StLuaRelative;
                    if (Directory.Exists(Path.Combine(steamRoot, AlternateStLuaRelative))) return AlternateStLuaRelative;
                }
            }
            catch (Exception)
            {
                // 路径不可探测时退回默认值，由后续步骤给出具体跳过原因。
            }

            return StLuaRelative;
        }

        private static void BuildMain(SwitchOperationPlan plan, string root)
        {
            AddMoveOrSkip(plan, root, InjectorName, ParkInjectorRelative,
                SwitchArea.StInjector, false, "XInput1_4.dll 移入暂存区",
                "根目录没有 XInput1_4.dll，按现状跳过");

            AddLuaMoves(plan, root, SwitchArea.StLua, ResolveStLuaRelative(root), ParkLuaRelative, "ST lua 移出");
            AddManifestMoves(plan, root);
            AddOstTripletMoves(plan, root);
            AddLuaMoves(plan, root, SwitchArea.OstLua, OstLuaRelative, ParkOstLuaRelative, "OST lua 移出");
            AddTomlDisable(plan, root);

            plan.Skip("配置痕迹",
                "切大号时在准备阶段摘掉假入库 appid 对应的 config.vdf 条目（不占文件动作表）");
        }

        private static void BuildAltSt(SwitchOperationPlan plan, string root)
        {
            AddMoveOrSkip(plan, root, ParkInjectorRelative, InjectorName,
                SwitchArea.StInjector, false, "XInput1_4.dll 放回根目录",
                "暂存区没有 XInput1_4.dll");

            AddLuaMoves(plan, root, SwitchArea.StLua, ParkLuaRelative, ResolveStLuaRelative(root), "ST lua 放回");

            AddFileMoves(plan, SwitchArea.Manifest, root, ParkMainManifestRelative, "depotcache",
                "main 假入库清单放回");
            AddFileMoves(plan, SwitchArea.Manifest, root, ParkCfgManifestRelative, @"config\depotcache",
                "config 假入库清单放回");

            AddOstTripletMoves(plan, root);
            AddTomlDisable(plan, root);

            plan.Skip("配置痕迹",
                "切小号时在准备阶段用小号快照覆盖 config.vdf（不占文件动作表）");
        }

        private static void BuildAltOst(SwitchOperationPlan plan, string root, string ostSourceRoot)
        {
            AddMoveOrSkip(plan, root, InjectorName, ParkInjectorRelative,
                SwitchArea.StInjector, false, "XInput1_4.dll 移入暂存区",
                "根目录没有 XInput1_4.dll，按现状跳过");

            string ostRoot = null;
            string reason;
            if (!string.IsNullOrWhiteSpace(ostSourceRoot))
            {
                if (!TryNormalizeDirectory(ostSourceRoot, out ostRoot, out reason))
                {
                    plan.Conflict("OST 注入源目录无效：" + reason);
                    ostRoot = null;
                }
                else if (!Directory.Exists(ostRoot))
                {
                    plan.Conflict("OST 注入源目录不存在或不可读");
                }
            }

            foreach (string target in OstFiles)
            {
                AddOstCopy(plan, root, ostRoot, target);
            }

            AddTomlEnable(plan, root);
            AddOstLuaCopies(plan, root);

            plan.Skip("配置痕迹", "OST 模式不动 config.vdf，与大号 / 小号 ST 互不干扰");
        }

        private static void AddOstCopy(
            SwitchOperationPlan plan,
            string root,
            string ostRoot,
            string targetRelative)
        {
            string leaf = Path.GetFileName(targetRelative);
            string targetFull = Path.Combine(root, targetRelative);
            if (File.Exists(targetFull))
            {
                plan.Skip("OST 三件套", leaf + " 目标已存在，保持现状");
                return;
            }

            string park = Path.Combine(root, ParkOstRelative + @"\" + leaf);
            if (File.Exists(park))
            {
                AddCopy(plan, SwitchArea.OstTriplet, ParkOstRelative + @"\" + leaf, targetRelative,
                    true, "从暂存区投放 " + leaf);
                return;
            }

            if (!string.IsNullOrEmpty(ostRoot)
                && File.Exists(Path.Combine(ostRoot, targetRelative)))
            {
                plan.Add(new SwitchOperation(
                    plan.Operations.Count,
                    SwitchArea.OstTriplet,
                    SwitchOpKind.Copy,
                    ExternalSourceLabel(ostRoot, targetRelative),
                    targetRelative,
                    true,
                    "从配置的 OST 源投放 " + leaf));
                return;
            }

            plan.Conflict("OST 必需源缺失：" + leaf);
        }

        /// <summary>
        /// 外部源不在 Steam 根内，用绝对路径作为源标签；只有执行器会拼接真实路径。
        /// </summary>
        internal const string ExternalPrefix = "ost-source:";

        private static string ExternalSourceLabel(string ostRoot, string relative)
        {
            return ExternalPrefix + Path.Combine(ostRoot, relative);
        }

        private static void AddOstLuaCopies(SwitchOperationPlan plan, string root)
        {
            string[] sources = { ResolveStLuaRelative(root), ParkLuaRelative, ParkOstLuaRelative };

            // 与旧脚本一致：三个来源按顺序 Copy-Force，同名时后来源覆盖前来源。
            // 所以这里只记“谁最终胜出”，不把同名当阻断项。
            var winners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var overridden = new List<string>();
            for (int i = 0; i < sources.Length; i++)
            {
                string directory = Path.Combine(root, sources[i]);
                string[] files = EnumerateLua(directory);
                for (int f = 0; f < files.Length; f++)
                {
                    string leaf = Path.GetFileName(files[f]);
                    if (winners.ContainsKey(leaf))
                        overridden.Add(leaf + " ← " + sources[i]);
                    winners[leaf] = i;
                }
            }

            var leaves = new List<string>(winners.Keys);
            leaves.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < leaves.Count; i++)
            {
                string leaf = leaves[i];
                string source = sources[winners[leaf]];
                AddCopy(plan, SwitchArea.OstLua, source + @"\" + leaf,
                    OstLuaRelative + @"\" + leaf, false, "复制 lua 到 config\\lua");
            }

            if (leaves.Count == 0)
            {
                plan.Skip("OST lua", "三个来源目录都没有 lua 文件");
                return;
            }

            if (overridden.Count > 0)
            {
                var note = new System.Text.StringBuilder();
                note.Append(overridden.Count).Append(" 份同名 lua 以后来源为准：");
                int shown = Math.Min(3, overridden.Count);
                for (int i = 0; i < shown; i++)
                {
                    if (i > 0) note.Append("；");
                    note.Append(overridden[i]);
                }
                if (overridden.Count > shown) note.Append(" 等");
                plan.Skip("OST lua", note.ToString());
            }
        }

        private static void AddManifestMoves(SwitchOperationPlan plan, string root)
        {
            ManifestCandidateScanResult scan;
            try
            {
                scan = ManifestCandidateScanner.Scan(root);
            }
            catch (Exception)
            {
                plan.Conflict("manifest 候选扫描失败，拒绝按白名单搬移");
                return;
            }

            if (scan == null)
            {
                plan.Conflict("manifest 候选扫描没有结果，拒绝按白名单搬移");
                return;
            }

            if (scan.Diagnostics != null && scan.Diagnostics.Count > 0)
            {
                // 只有“读不懂 / 不安全”的诊断才阻断；「lua 引用了不存在的清单」
                // 属于用户的真实状态，按信息记录，不阻断其它逐文件动作。
                for (int d = 0; d < scan.Diagnostics.Count; d++)
                {
                    string diagnostic = scan.Diagnostics[d];
                    if (IsBlockingDiagnostic(diagnostic))
                    {
                        plan.Conflict("manifest 扫描存在未决诊断：" + diagnostic);
                        return;
                    }
                }
            }

            if (scan.Candidates == null || scan.Candidates.Count == 0)
            {
                plan.Skip("manifest", "lua 未引用任何可定位清单；无 manifest 可搬");
                return;
            }

            int added = 0;
            for (int i = 0; i < scan.Candidates.Count; i++)
            {
                ManifestCandidate candidate = scan.Candidates[i];
                if (candidate == null || string.IsNullOrEmpty(candidate.RelativePath)) continue;

                string relative = candidate.RelativePath.Replace('/', '\\');
                string leaf = Path.GetFileName(relative);
                if (StartsWith(relative, "depotcache\\")
                    || string.Equals(relative, "depotcache", StringComparison.OrdinalIgnoreCase))
                {
                    AddMove(plan, SwitchArea.Manifest, relative,
                        ParkMainManifestRelative + @"\" + leaf, true,
                        "逐文件白名单：lua 引用 " + candidate.SourceBasis);
                    added++;
                }
                else if (StartsWith(relative, @"config\depotcache\"))
                {
                    AddMove(plan, SwitchArea.Manifest, relative,
                        ParkCfgManifestRelative + @"\" + leaf, true,
                        "逐文件白名单：lua 引用 " + candidate.SourceBasis);
                    added++;
                }
            }

            if (added == 0)
                plan.Skip("manifest", "候选不在 depotcache 目录内；无 manifest 可搬");
        }

        /// <summary>
        /// 扫描诊断分两类：读不懂、越界、越权属于阻断；「未找到 manifest」这类
        /// 只反映用户目录现状，不阻断其余动作。
        /// </summary>
        private static bool IsBlockingDiagnostic(string diagnostic)
        {
            if (string.IsNullOrEmpty(diagnostic)) return false;
            return diagnostic.StartsWith("无法枚举", StringComparison.Ordinal)
                || diagnostic.StartsWith("manifest 路径逃逸", StringComparison.Ordinal)
                || diagnostic.StartsWith("manifest 相对路径无效", StringComparison.Ordinal)
                || diagnostic.StartsWith("lua 路径逃逸", StringComparison.Ordinal)
                || diagnostic.StartsWith("lua 相对路径无效", StringComparison.Ordinal)
                || diagnostic.StartsWith("扫描根目录", StringComparison.Ordinal)
                || diagnostic.StartsWith("根目录", StringComparison.Ordinal);
        }

        private static void AddOstTripletMoves(SwitchOperationPlan plan, string root)
        {
            for (int i = 0; i < OstFiles.Length; i++)
            {
                string relative = OstFiles[i];
                string leaf = Path.GetFileName(relative);
                AddMoveOrSkip(plan, root, relative, ParkOstRelative + @"\" + leaf,
                    SwitchArea.OstTriplet, false, "移出 " + leaf,
                    "未发现 " + leaf + "，按现状跳过");
            }
        }

        private static void AddTomlDisable(SwitchOperationPlan plan, string root)
        {
            string toml = Path.Combine(root, TomlName);
            string off = Path.Combine(root, TomlOffName);
            if (File.Exists(toml) && File.Exists(off))
            {
                plan.Conflict("opensteamtool.toml 与 .off 同时存在，开关状态不明");
                return;
            }
            if (File.Exists(toml))
            {
                AddMove(plan, SwitchArea.TomlSwitch, TomlName, TomlOffName, false,
                    "停用 toml，改判 SteamTools");
                return;
            }
            if (File.Exists(off))
            {
                plan.Skip("TomlSwitch", "toml 已停用，保持现状");
                return;
            }
            plan.Skip("TomlSwitch", "未发现 toml 或 .off；不猜测默认判定");
        }

        private static void AddTomlEnable(SwitchOperationPlan plan, string root)
        {
            string toml = Path.Combine(root, TomlName);
            string off = Path.Combine(root, TomlOffName);
            if (File.Exists(toml) && File.Exists(off))
            {
                plan.Conflict("opensteamtool.toml 与 .off 同时存在，开关状态不明");
                return;
            }
            if (File.Exists(toml))
            {
                plan.Skip("TomlSwitch", "toml 已开启，保持现状");
                return;
            }
            if (File.Exists(off))
            {
                AddMove(plan, SwitchArea.TomlSwitch, TomlOffName, TomlName, false,
                    "从 .off 恢复开启");
                return;
            }
            plan.Conflict("未发现 opensteamtool.toml 或 .off，OST 开关来源缺失");
        }

        private static void AddLuaMoves(
            SwitchOperationPlan plan,
            string root,
            SwitchArea area,
            string sourceRelative,
            string targetRelative,
            string note)
        {
            string directory = Path.Combine(root, sourceRelative);
            string[] files = EnumerateLua(directory);
            if (files.Length == 0)
            {
                plan.Skip(sourceRelative, "没有 lua 文件可搬");
                return;
            }
            for (int i = 0; i < files.Length; i++)
            {
                string leaf = Path.GetFileName(files[i]);
                AddMove(plan, area, sourceRelative + @"\" + leaf,
                    targetRelative + @"\" + leaf, false, note);
            }
        }

        private static void AddFileMoves(
            SwitchOperationPlan plan,
            SwitchArea area,
            string root,
            string sourceRelative,
            string targetDirectory,
            string note)
        {
            string sourceDirectory = Path.Combine(root, sourceRelative);
            if (!Directory.Exists(sourceDirectory))
            {
                plan.Skip(sourceRelative, "暂存目录不存在，无文件可搬");
                return;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(sourceDirectory, "*.manifest", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                plan.Conflict("无法枚举暂存 manifest 目录：" + sourceRelative);
                return;
            }
            if (files.Length == 0)
            {
                plan.Skip(sourceRelative, "暂存目录没有 manifest");
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                string leaf = Path.GetFileName(files[i]);
                AddMove(plan, area, sourceRelative + @"\" + leaf, targetDirectory + @"\" + leaf,
                    true, note);
            }
        }

        private static void AddMoveOrSkip(
            SwitchOperationPlan plan,
            string root,
            string sourceRelative,
            string targetRelative,
            SwitchArea area,
            bool required,
            string note,
            string skipReason)
        {
            string full;
            if (!TryResolve(root, sourceRelative, out full) || !File.Exists(full))
            {
                plan.Skip(area.ToString(), skipReason);
                return;
            }
            AddMove(plan, area, sourceRelative, targetRelative, required, note);
        }

        private static void AddMove(
            SwitchOperationPlan plan,
            SwitchArea area,
            string sourceRelative,
            string targetRelative,
            bool required,
            string note)
        {
            plan.Add(new SwitchOperation(plan.Operations.Count, area, SwitchOpKind.Move,
                sourceRelative, targetRelative, required, note));
        }

        private static void AddCopy(
            SwitchOperationPlan plan,
            SwitchArea area,
            string sourceRelative,
            string targetRelative,
            bool required,
            string note)
        {
            plan.Add(new SwitchOperation(plan.Operations.Count, area, SwitchOpKind.Copy,
                sourceRelative, targetRelative, required, note));
        }

        private static void DetectDuplicateTargets(SwitchOperationPlan plan)
        {
            var targets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sources = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < plan.Operations.Count; i++)
            {
                SwitchOperation op = plan.Operations[i];
                if (targets.ContainsKey(op.TargetRelative))
                {
                    plan.Conflict("多个动作写入同一目标：" + op.TargetRelative);
                }
                else
                {
                    targets[op.TargetRelative] = i;
                }

                if (op.Kind == SwitchOpKind.Move)
                {
                    if (sources.ContainsKey(op.SourceRelative))
                        plan.Conflict("多个动作移动同一源：" + op.SourceRelative);
                    else
                        sources[op.SourceRelative] = i;
                }
            }
        }

        private static string[] EnumerateLua(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return new string[0];
                string[] files = Directory.GetFiles(directory, "*.lua", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                return files;
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        internal static bool TryResolve(string root, string relative, out string full)
        {
            full = null;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(relative)) return false;
            try
            {
                string combined = Path.Combine(root, relative.Replace('/', '\\'));
                string normalized = Path.GetFullPath(combined);
                if (!IsSameOrInside(normalized, root)) return false;
                full = normalized;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool StartsWith(string value, string prefix)
        {
            return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool TryNormalizeDirectory(
            string value,
            out string fullPath,
            out string reason)
        {
            fullPath = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                reason = "路径为空";
                return false;
            }
            try
            {
                if (!Path.IsPathRooted(value))
                {
                    reason = "不是绝对路径";
                    return false;
                }
                string inputRoot = Path.GetPathRoot(value);
                string full = Path.GetFullPath(value);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root)
                    || !string.Equals(inputRoot, root, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "不是完整绝对路径";
                    return false;
                }
                if (full.Length > root.Length)
                    full = full.TrimEnd(
                        Path.DirectorySeparatorChar,
                        Path.AltDirectorySeparatorChar);
                fullPath = full;
                return true;
            }
            catch (Exception)
            {
                reason = "路径格式无效";
                return false;
            }
        }

        internal static bool IsSameOrInside(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            string fullPath;
            string fullRoot;
            try
            {
                fullPath = Path.GetFullPath(path);
                fullRoot = Path.GetFullPath(root);
            }
            catch (Exception)
            {
                return false;
            }
            if (string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = fullRoot;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsOverlapping(string left, string right)
        {
            return IsSameOrInside(left, right) || IsSameOrInside(right, left);
        }

        internal static bool HasReparsePointInChain(string path)
        {
            string current = path;
            try
            {
                while (!string.IsNullOrEmpty(current))
                {
                    FileAttributes attributes;
                    if (TryGetAttributes(current, out attributes)
                        && (attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                    DirectoryInfo parent = Directory.GetParent(current);
                    if (parent == null
                        || string.Equals(parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    current = parent.FullName;
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        internal static bool TryGetAttributes(string path, out FileAttributes attributes)
        {
            attributes = 0;
            try
            {
                attributes = File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
