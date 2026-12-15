using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SteamToolbox.Core.Manifest
{
    /// <summary>ZIP 里的一个清单文件，文件名就是 depotcache 能直接认的 &lt;depot&gt;_&lt;gid&gt;.manifest。</summary>
    public sealed class HubcapManifestFile
    {
        public string FileName = string.Empty;
        public int DepotId;
        public string ManifestId = string.Empty;
        public byte[] Bytes;
    }

    /// <summary>
    /// Hubcap Manifest 的清单包：GET /api/v1/manifest/&lt;appid&gt; 返回的 ZIP，
    /// 内含一份带钉版本的 lua 和若干 &lt;depot&gt;_&lt;gid&gt;.manifest。
    /// </summary>
    public sealed class HubcapPackage
    {
        public int AppId;
        public string LuaText = string.Empty;
        public string LuaEntryName = string.Empty;
        public readonly List<HubcapManifestFile> Manifests = new List<HubcapManifestFile>();
        public int TotalBytes;

        public static bool TryOpen(int appId, byte[] zipBytes, out HubcapPackage package, out string message)
        {
            package = new HubcapPackage { AppId = appId };
            message = string.Empty;

            if (zipBytes == null || zipBytes.Length == 0)
            {
                message = "包是空的";
                return false;
            }

            try
            {
                using (var stream = new MemoryStream(zipBytes, false))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                        string name = Path.GetFileName(entry.FullName);

                        if (name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        {
                            package.LuaEntryName = name;
                            package.LuaText = ReadText(entry);
                            continue;
                        }

                        if (!name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;

                        var file = new HubcapManifestFile { FileName = name };
                        ParseManifestName(name, file);
                        file.Bytes = ReadBytes(entry);
                        if (file.Bytes.Length > 0) package.Manifests.Add(file);
                    }
                }
            }
            catch (InvalidDataException)
            {
                message = "不是有效的 ZIP（可能是错误页或被截断）";
                return false;
            }
            catch (Exception ex)
            {
                message = "解包失败：" + ex.Message;
                return false;
            }

            if (package.LuaText.Length == 0)
            {
                message = "包里没有 lua";
                return false;
            }

            LuaScript script;
            string parseMessage;
            if (!LuaScript.TryParse(package.LuaText, out script, out parseMessage))
            {
                message = "包里的 lua 解析失败：" + parseMessage;
                return false;
            }
            if (script.DeclaredAppId > 0 && script.DeclaredAppId != appId)
            {
                message = "包里的 lua 属于 " + script.DeclaredAppId.ToString(CultureInfo.InvariantCulture) + "，不是 " +
                          appId.ToString(CultureInfo.InvariantCulture);
                return false;
            }

            long total = 0;
            for (int i = 0; i < package.Manifests.Count; i++) total += package.Manifests[i].Bytes.Length;
            package.TotalBytes = total > int.MaxValue ? int.MaxValue : (int)total;
            return true;
        }

        public string Summary()
        {
            return "lua " + LuaEntryName + " + " + Manifests.Count.ToString(CultureInfo.InvariantCulture) +
                   " 个清单（" + (TotalBytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB）";
        }

        private static void ParseManifestName(string name, HubcapManifestFile file)
        {
            string stem = name.Substring(0, name.Length - ".manifest".Length);
            int cut = stem.IndexOf('_');
            if (cut <= 0) return;

            int depot;
            if (int.TryParse(stem.Substring(0, cut), NumberStyles.Integer, CultureInfo.InvariantCulture, out depot))
            {
                file.DepotId = depot;
            }
            file.ManifestId = stem.Substring(cut + 1);
        }

        private static string ReadText(ZipArchiveEntry entry)
        {
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8, true))
            {
                return reader.ReadToEnd();
            }
        }

        private static byte[] ReadBytes(ZipArchiveEntry entry)
        {
            using (var memory = new MemoryStream())
            using (var source = entry.Open())
            {
                source.CopyTo(memory);
                return memory.ToArray();
            }
        }
    }

    public sealed class HubcapInstallResult
    {
        public bool Ok;
        public string Message = string.Empty;
        public string LuaRelativePath = string.Empty;
        public int ManifestsWritten;
        public int ManifestsSkipped;
        public readonly List<string> Steps = new List<string>();
    }

    /// <summary>
    /// 把 hubcap 的清单包落进 Steam：lua 按后端重排写进 lua 目录，
    /// manifest 写进 depotcache。同名清单一律跳过（内容寻址，同名即同内容）。
    /// </summary>
    public static class HubcapInstaller
    {
        /// <summary>Steam 的清单缓存目录；相对 Steam 根。</summary>
        public const string DepotCacheRelative = "depotcache";

        public static HubcapInstallResult Install(
            string steamRoot,
            string backupRoot,
            int appId,
            HubcapPackage package,
            LuaBackend backend,
            bool overwriteLua)
        {
            var result = new HubcapInstallResult();
            if (package == null)
            {
                result.Message = "没有清单包";
                return result;
            }

            LuaInstallResult lua = LuaInstaller.Install(steamRoot, backupRoot, appId, package.LuaText, backend, overwriteLua);
            if (!lua.Ok)
            {
                result.Message = "lua 没写成：" + lua.Message;
                return result;
            }

            result.LuaRelativePath = lua.RelativePath;
            for (int i = 0; i < lua.Steps.Count; i++) result.Steps.Add(lua.Steps[i]);

            string cacheDir = Path.Combine(steamRoot, DepotCacheRelative);
            try
            {
                Directory.CreateDirectory(cacheDir);
            }
            catch (Exception ex)
            {
                result.Message = "lua 已写入，但建 depotcache 失败：" + ex.Message;
                return result;
            }

            for (int i = 0; i < package.Manifests.Count; i++)
            {
                HubcapManifestFile file = package.Manifests[i];
                string target = Path.Combine(cacheDir, file.FileName);

                if (File.Exists(target))
                {
                    result.ManifestsSkipped++;
                    continue;
                }

                try
                {
                    File.WriteAllBytes(target, file.Bytes);
                    result.ManifestsWritten++;
                }
                catch (Exception ex)
                {
                    result.Message = "lua 已写入，但清单 " + file.FileName + " 失败：" + ex.Message;
                    return result;
                }
            }

            result.Steps.Add("清单：新写 " + result.ManifestsWritten.ToString(CultureInfo.InvariantCulture) +
                             " 个，已存在跳过 " + result.ManifestsSkipped.ToString(CultureInfo.InvariantCulture) + " 个");
            result.Ok = true;
            result.Message = "写好了。重启 Steam 才会读到它。";
            return result;
        }
    }
}
