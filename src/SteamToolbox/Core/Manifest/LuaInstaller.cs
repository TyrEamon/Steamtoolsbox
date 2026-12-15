using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SteamToolbox.Core.Switching;

namespace SteamToolbox.Core.Manifest
{
    public sealed class LuaInstallResult
    {
        public bool Ok;
        public string RelativePath = string.Empty;
        public string FullPath = string.Empty;
        public string BackupPath = string.Empty;
        public string Message = string.Empty;
        public readonly List<string> Steps = new List<string>();
    }

    /// <summary>
    /// 把一份清单脚本按后端形态写进 Steam 目录。只碰 lua 文件本身：
    /// 不动加载器、不动 config.vdf、不动进程。写入前留副本，写入后回读校验。
    /// </summary>
    public static class LuaInstaller
    {
        /// <summary>目标相对目录：ST 优先 st-plug-in（SteamTools 自己写这个），OST 是 config\lua。</summary>
        public static string ResolveRelative(string steamRoot, LuaBackend backend)
        {
            return backend == LuaBackend.OpenSteamTool
                ? SwitchOperationPlanner.OstLuaRelative
                : SwitchOperationPlanner.ResolveStLuaRelative(steamRoot);
        }

        /// <summary>按目录里的加载器猜后端；两套都不在就是 null（让用户自己选）。</summary>
        public static LuaBackend? Detect(string steamRoot)
        {
            if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot)) return null;

            if (File.Exists(Path.Combine(steamRoot, "bin", "dwmapi.dll")) ||
                File.Exists(Path.Combine(steamRoot, "OpenSteamTool.dll")) ||
                File.Exists(Path.Combine(steamRoot, "winmm.dll")))
            {
                return LuaBackend.OpenSteamTool;
            }

            if (File.Exists(Path.Combine(steamRoot, EnvironmentState.InjectorName)) ||
                File.Exists(Path.Combine(steamRoot, @"config\_st_parked", EnvironmentState.InjectorName)))
            {
                return LuaBackend.SteamTools;
            }

            return null;
        }

        public static LuaInstallResult Install(
            string steamRoot,
            string backupRoot,
            int appId,
            string text,
            LuaBackend backend,
            bool overwrite)
        {
            var result = new LuaInstallResult();

            if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            {
                result.Message = "Steam 目录不存在：" + (steamRoot ?? "(空)");
                return result;
            }
            if (!File.Exists(Path.Combine(steamRoot, "steam.exe")))
            {
                result.Message = "这个目录里没有 steam.exe，先选对 Steam 根目录";
                return result;
            }

            LuaScript script;
            string parseMessage;
            if (!LuaScript.TryParse(text, out script, out parseMessage))
            {
                result.Message = "脚本解析失败：" + parseMessage;
                return result;
            }
            if (script.IsPlaceholder)
            {
                result.Message = "这份脚本是空壳（没有清单号），不写";
                return result;
            }

            string rendered = script.Render(backend);
            string relative = ResolveRelative(steamRoot, backend);
            string directory = Path.Combine(steamRoot, relative);
            string name = appId.ToString(CultureInfo.InvariantCulture) + ".lua";
            string full = Path.Combine(directory, name);

            result.RelativePath = Path.Combine(relative, name);
            result.FullPath = full;

            try
            {
                Directory.CreateDirectory(directory);
                result.Steps.Add("目标目录：" + relative);
            }
            catch (Exception ex)
            {
                result.Message = "建目录失败：" + ex.Message;
                return result;
            }

            if (File.Exists(full))
            {
                if (!overwrite)
                {
                    result.Message = "已经有 " + name + "，没勾覆盖就停下";
                    return result;
                }

                string backup = Path.Combine(
                    backupRoot ?? string.Empty,
                    "lua",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + name);
                try
                {
                    string backupDir = Path.GetDirectoryName(backup);
                    if (!string.IsNullOrEmpty(backupDir)) Directory.CreateDirectory(backupDir);
                    File.Copy(full, backup, true);
                    result.BackupPath = backup;
                    result.Steps.Add("旧文件已备份：" + backup);
                }
                catch (Exception ex)
                {
                    result.Message = "备份旧文件失败，未覆盖：" + ex.Message;
                    return result;
                }
            }

            try
            {
                // Steam 读 lua 不认 BOM，必须无 BOM 的 UTF-8。
                File.WriteAllText(full, rendered, new UTF8Encoding(false));
                result.Steps.Add("已写入 " + rendered.Split('\n').Length + " 行");
            }
            catch (Exception ex)
            {
                result.Message = "写入失败：" + ex.Message;
                return result;
            }

            try
            {
                string check = File.ReadAllText(full, Encoding.UTF8);
                if (check.IndexOf("addappid(", StringComparison.Ordinal) < 0)
                {
                    result.Message = "回读校验失败：文件里没有 addappid";
                    return result;
                }
                result.Ok = true;
                result.Steps.Add("回读校验通过");
            }
            catch (Exception ex)
            {
                result.Message = "回读校验失败：" + ex.Message;
                return result;
            }

            result.Message = "写好了。重启 Steam 才会读到它。";
            return result;
        }
    }
}
