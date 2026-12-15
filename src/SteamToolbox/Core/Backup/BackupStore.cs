using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Backup
{
    public enum BackupFailureKind
    {
        InvalidArgument,
        InvalidObject,
        InvalidPath,
        PathOverlap,
        ReparsePoint,
        SourceMissing,
        SourceUnreadable,
        SourceInvalid,
        SourceTooLarge,
        SourceChanged,
        BackupWriteFailed,
        PayloadMismatch,
        ManifestMissing,
        ManifestChecksumMismatch,
        ManifestInvalid,
        PayloadDamaged
    }

    /// <summary>备份失败时的通用错误；消息不携带绝对路径或底层异常文本。</summary>
    public sealed class BackupException : Exception
    {
        public BackupException(BackupFailureKind kind, string message)
            : base(message)
        {
            Kind = kind;
        }

        public BackupFailureKind Kind { get; private set; }
    }

    /// <summary>
    /// 单个配置文件的只读快照与可校验备份。
    /// 只接受 config.vdf / loginusers.vdf；源路径固定为 steamRoot/config/&lt;对象名&gt;。
    /// 写入仅发生在 backupRoot 下，所有新文件均使用 CreateNew，不覆盖已有文件。
    /// </summary>
    public static class BackupStore
    {
        public const string ConfigFileName = "config.vdf";
        public const string LoginUsersFileName = "loginusers.vdf";
        public const string PayloadFileName = "payload";
        public const string ManifestFileName = "manifest.json";
        public const string ManifestChecksumFileName = "manifest.sha256";
        public const string ManifestSchema = "steamtoolbox-file-snapshot/1";

        // 与现有配置探测的 4 MiB 上限保持分离：快照需要完整原始字节，但仍设硬上限防止失控读取。
        public const int MaxSourceBytes = 64 * 1024 * 1024;

        private const string ManifestSchemaKey = "schema";
        private const string ManifestObjectKey = "objectName";
        private const string ManifestBytesKey = "originalBytes";
        private const string ManifestShaKey = "sha256";
        private const string ManifestSnapshotKey = "snapshotId";
        private const string ManifestCreatedKey = "createdUtc";
        private const string ManifestPayloadKey = "payloadFile";

        public static bool IsSupportedObject(string objectName)
        {
            return string.Equals(objectName, ConfigFileName, StringComparison.Ordinal)
                || string.Equals(objectName, LoginUsersFileName, StringComparison.Ordinal);
        }

        /// <summary>
        /// 从 steamRoot/config/&lt;objectName&gt; 读取完整原始字节，写入 backupRoot 下新快照。
        /// 成功后返回已经过 payload 字节/哈希比对的 BackupRef；失败不生成 manifest。
        /// </summary>
        public static BackupRef Take(string steamRoot, string backupRoot, string objectName)
        {
            ValidateObjectName(objectName);
            string steamPath = NormalizeDirectory(steamRoot, "Steam 根");
            string backupPath = NormalizeDirectory(backupRoot, "备份根");

            if (IsSameOrInside(backupPath, steamPath)
                || IsSameOrInside(steamPath, backupPath))
            {
                throw Fail(BackupFailureKind.PathOverlap, "备份根与 Steam 根重叠");
            }

            EnsureNoReparseInExistingChain(
                steamPath, BackupFailureKind.ReparsePoint, "Steam 根路径包含重解析点");
            EnsureNoReparseInExistingChain(
                backupPath, BackupFailureKind.ReparsePoint, "备份根路径包含重解析点");

            SourceSnapshot source = null;
            try
            {
                source = ReadSource(steamPath, objectName);
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.SourceUnreadable, "源文件不可读");
            }

            SnapshotLocation location = null;
            try
            {
                location = CreateSnapshotDirectory(backupPath, objectName);
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.BackupWriteFailed, "无法创建快照目录");
            }

            try
            {
                string payloadPath = Path.Combine(location.Directory, PayloadFileName);
                WriteNewFile(payloadPath, source.Bytes);

                byte[] written = ReadRegularFile(
                    payloadPath,
                    MaxSourceBytes,
                    BackupFailureKind.PayloadMismatch,
                    "payload 读取失败",
                    FileShare.Read);
                if (!BytesEqual(written, source.Bytes)
                    || !string.Equals(Sha256(written), source.Sha256, StringComparison.Ordinal))
                {
                    throw Fail(BackupFailureKind.PayloadMismatch, "payload 与源文件不一致");
                }

                DateTime utc = DateTime.UtcNow;
                byte[] manifestBytes = BuildManifest(
                    objectName, source.Length, source.Sha256, location.Id, utc);
                string manifestSha = Sha256(manifestBytes);

                // checksum 先落盘；manifest 最后落盘。manifest 中途失败时，校验方仍会拒绝。
                string checksumPath = Path.Combine(
                    location.Directory, ManifestChecksumFileName);
                WriteNewFile(
                    checksumPath,
                    Encoding.UTF8.GetBytes(manifestSha));

                string manifestPath = Path.Combine(location.Directory, ManifestFileName);
                WriteNewFile(manifestPath, manifestBytes);

                // 成功签发前再次从磁盘读取三件套；只校验内存中的 manifest 不足以证明落盘完整。
                return VerifyDirectory(backupPath, objectName, location.Id, location.Directory);
            }
            catch (BackupException)
            {
                // 保留已创建的目录/文件作为失败现场，不删除任何内容。
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.BackupWriteFailed, "备份写入失败");
            }
        }

        /// <summary>
        /// 重新校验一个已签发引用。manifest 自身 checksum、字段、payload 字节数/SHA256
        /// 任一不符都拒绝；返回的仍是同一不可伪造引用类型。
        /// </summary>
        public static BackupRef Verify(BackupRef reference)
        {
            if (reference == null)
                throw Fail(BackupFailureKind.InvalidArgument, "备份引用为空");

            if (!IsSupportedObject(reference.ObjectName)
                || !IsSafeSnapshotId(reference.SnapshotId)
                || string.IsNullOrWhiteSpace(reference.BackupRoot)
                || string.IsNullOrWhiteSpace(reference.SnapshotDirectory)
                || !IsSameOrInside(reference.SnapshotDirectory, reference.BackupRoot)
                || !string.Equals(
                    Path.GetFileName(reference.SnapshotDirectory),
                    reference.SnapshotId,
                    StringComparison.Ordinal))
            {
                throw Fail(BackupFailureKind.InvalidArgument, "备份引用无效");
            }

            return VerifyDirectory(
                reference.BackupRoot,
                reference.ObjectName,
                reference.SnapshotId,
                reference.SnapshotDirectory);
        }

        /// <summary>
        /// 按 backupRoot/objectName/snapshotId 校验并签发引用。路径只能落在 backupRoot 内，
        /// 不接受报告路径或任意文件路径。
        /// </summary>
        public static BackupRef VerifyAt(
            string backupRoot, string objectName, string snapshotId)
        {
            ValidateObjectName(objectName);
            if (!IsSafeSnapshotId(snapshotId))
                throw Fail(BackupFailureKind.InvalidArgument, "快照 ID 无效");

            string backupPath = NormalizeDirectory(backupRoot, "备份根");
            string snapshotDirectory = Path.Combine(
                Path.Combine(backupPath, objectName), snapshotId);
            if (!IsSameOrInside(snapshotDirectory, backupPath))
                throw Fail(BackupFailureKind.InvalidPath, "快照路径无效");

            return VerifyDirectory(
                backupPath, objectName, snapshotId, snapshotDirectory);
        }

        /// <summary>
        /// 只列出 backupRoot/objectName 下具有本产品 manifest 格式的安全快照 ID。
        /// 校验清单自身 checksum 和字段，但不在列举阶段读取 payload；损坏的 payload
        /// 仍可被选择，随后由 VerifyAt 明确拒绝。
        /// </summary>
        public static IList<string> ListSnapshots(string backupRoot, string objectName)
        {
            SnapshotListResult result = ListSnapshotsDetailed(backupRoot, objectName);
            // 旧调用方只能拿到 ID，不能表达根状态；不可读仍按原有错误语义拒绝。
            if (result.RootState == BackupRootState.Unreadable)
                throw Fail(BackupFailureKind.InvalidPath, "备份根不可读");
            return result.SnapshotIds;
        }

        /// <summary>
        /// 与 ListSnapshots 相同的安全边界，但把根状态和被跳过的候选数一并返回。
        /// 仍只把 manifest 可安全读取的快照放入 SnapshotIds；不会在列举阶段读取 payload。
        /// </summary>
        public static SnapshotListResult ListSnapshotsDetailed(
            string backupRoot, string objectName)
        {
            ValidateObjectName(objectName);
            string backupPath = NormalizeDirectory(backupRoot, "备份根");

            FileAttributes rootAttributes;
            try
            {
                rootAttributes = File.GetAttributes(backupPath);
            }
            catch (FileNotFoundException)
            {
                EnsureNoReparseInExistingChain(
                    backupPath, BackupFailureKind.ReparsePoint, "备份根路径包含重解析点");
                return new SnapshotListResult(
                    new List<string>(), 0, BackupRootState.Missing);
            }
            catch (DirectoryNotFoundException)
            {
                EnsureNoReparseInExistingChain(
                    backupPath, BackupFailureKind.ReparsePoint, "备份根路径包含重解析点");
                return new SnapshotListResult(
                    new List<string>(), 0, BackupRootState.Missing);
            }
            catch (Exception)
            {
                // 根存在但属性不可读；不把它伪装成“没有快照”。
                return new SnapshotListResult(
                    new List<string>(), 0, BackupRootState.Unreadable);
            }

            if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                throw Fail(BackupFailureKind.ReparsePoint, "备份根是重解析点");
            if ((rootAttributes & FileAttributes.Directory) == 0)
                throw Fail(BackupFailureKind.InvalidPath, "备份根不是目录");

            EnsureNoReparseInExistingChain(
                backupPath, BackupFailureKind.ReparsePoint, "备份根路径包含重解析点");

            // 属性可读不等于目录可枚举；根目录无列举权限时也要明确为不可读。
            try
            {
                Directory.GetDirectories(backupPath);
            }
            catch (Exception)
            {
                return new SnapshotListResult(
                    new List<string>(), 0, BackupRootState.Unreadable);
            }

            string objectPath = Path.Combine(backupPath, objectName);
            EnsureNoReparseInExistingChain(
                objectPath, BackupFailureKind.ReparsePoint, "备份对象目录包含重解析点");
            FileAttributes objectAttributes;
            if (!TryGetAttributes(
                objectPath,
                BackupFailureKind.InvalidPath,
                "备份对象目录不可读",
                out objectAttributes))
            {
                return new SnapshotListResult(
                    new List<string>(), 0, BackupRootState.Present);
            }
            if ((objectAttributes & FileAttributes.ReparsePoint) != 0)
                throw Fail(BackupFailureKind.ReparsePoint, "备份对象目录是重解析点");
            if ((objectAttributes & FileAttributes.Directory) == 0)
                throw Fail(BackupFailureKind.InvalidPath, "备份对象路径不是目录");

            string[] directories;
            try
            {
                directories = Directory.GetDirectories(objectPath);
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.InvalidPath, "无法读取备份对象目录");
            }

            var ids = new List<string>();
            int skippedCandidates = 0;
            foreach (string directory in directories)
            {
                string id = Path.GetFileName(directory);
                if (!IsSafeSnapshotId(id))
                    continue;
                try
                {
                    ReadManifest(backupPath, objectName, id, directory);
                    ids.Add(id);
                }
                catch (BackupException)
                {
                    // 目录名安全但 manifest 不可安全读取：只计数，不列入可选列表。
                    if (HasSnapshotArtifacts(directory)) skippedCandidates++;
                }
                catch (Exception)
                {
                    // 单个候选不可读不应阻塞其他快照；候选不可读也计入跳过。
                    if (HasSnapshotArtifacts(directory)) skippedCandidates++;
                }
            }

            ids.Sort(StringComparer.Ordinal);
            ids.Reverse();
            return new SnapshotListResult(ids, skippedCandidates, BackupRootState.Present);
        }

        /// <summary>
        /// 判断候选目录是否带有本产品快照文件痕迹。用于区分“损坏快照”和
        /// 普通 Markdown/临时目录；无法判断时保守地视为候选。
        /// </summary>
        private static bool HasSnapshotArtifacts(string directory)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return true;

                foreach (string entry in Directory.GetFileSystemEntries(directory))
                {
                    string name = Path.GetFileName(entry);
                    if (string.Equals(name, PayloadFileName, StringComparison.Ordinal)
                        || string.Equals(name, ManifestFileName, StringComparison.Ordinal)
                        || string.Equals(
                            name, ManifestChecksumFileName, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static SourceSnapshot ReadSource(string steamPath, string objectName)
        {
            string configPath = Path.Combine(steamPath, "config");
            EnsureDirectory(
                steamPath,
                BackupFailureKind.SourceMissing,
                "Steam 根目录不存在",
                BackupFailureKind.SourceInvalid,
                "Steam 根不是目录");
            EnsureDirectory(
                configPath,
                BackupFailureKind.SourceMissing,
                "config 目录不存在",
                BackupFailureKind.SourceInvalid,
                "config 不是目录");

            string sourcePath = Path.Combine(configPath, objectName);
            if (!IsSameOrInside(sourcePath, configPath))
                throw Fail(BackupFailureKind.InvalidPath, "源文件必须位于 config 目录内");
            EnsureNoReparseInExistingChain(
                sourcePath, BackupFailureKind.ReparsePoint, "源文件路径包含重解析点");

            FileAttributes attributes;
            if (!TryGetAttributes(
                sourcePath,
                BackupFailureKind.SourceUnreadable,
                "源文件不可读",
                out attributes))
            {
                throw Fail(BackupFailureKind.SourceMissing, "源文件不存在");
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw Fail(BackupFailureKind.ReparsePoint, "源文件是重解析点");
            if ((attributes & FileAttributes.Directory) != 0)
                throw Fail(BackupFailureKind.SourceInvalid, "源路径不是普通文件");

            FileInfo before;
            try
            {
                before = new FileInfo(sourcePath);
                if (before.Length > MaxSourceBytes)
                    throw Fail(BackupFailureKind.SourceTooLarge, "源文件超过快照上限");
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.SourceUnreadable, "源文件不可读");
            }

            DateTime beforeWrite = before.LastWriteTimeUtc;
            long beforeLength = before.Length;
            byte[] bytes = ReadRegularFile(
                sourcePath,
                MaxSourceBytes,
                BackupFailureKind.SourceUnreadable,
                "源文件不可读",
                FileShare.ReadWrite);

            try
            {
                var after = new FileInfo(sourcePath);
                if (after.Length != beforeLength
                    || after.Length != bytes.Length
                    || after.LastWriteTimeUtc != beforeWrite)
                {
                    throw Fail(
                        BackupFailureKind.SourceChanged,
                        "源文件在读取期间发生变化");
                }
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.SourceUnreadable, "源文件不可读");
            }

            return new SourceSnapshot
            {
                Bytes = bytes,
                Length = bytes.Length,
                Sha256 = Sha256(bytes)
            };
        }

        private static SnapshotLocation CreateSnapshotDirectory(
            string backupPath, string objectName)
        {
            EnsureNoReparseInExistingChain(
                backupPath, BackupFailureKind.ReparsePoint, "备份根路径包含重解析点");

            FileAttributes rootAttributes;
            if (TryGetAttributes(
                backupPath,
                BackupFailureKind.BackupWriteFailed,
                "备份根不可用",
                out rootAttributes))
            {
                if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                    throw Fail(BackupFailureKind.ReparsePoint, "备份根是重解析点");
                if ((rootAttributes & FileAttributes.Directory) == 0)
                    throw Fail(BackupFailureKind.InvalidPath, "备份根不是目录");
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(backupPath);
                }
                catch (Exception)
                {
                    throw Fail(BackupFailureKind.BackupWriteFailed, "无法创建备份根");
                }
            }

            string objectPath = Path.Combine(backupPath, objectName);
            EnsureNoReparseInExistingChain(
                objectPath, BackupFailureKind.ReparsePoint, "备份对象目录包含重解析点");

            FileAttributes objectAttributes;
            if (TryGetAttributes(
                objectPath,
                BackupFailureKind.BackupWriteFailed,
                "备份对象目录不可用",
                out objectAttributes))
            {
                if ((objectAttributes & FileAttributes.ReparsePoint) != 0)
                    throw Fail(BackupFailureKind.ReparsePoint, "备份对象目录是重解析点");
                if ((objectAttributes & FileAttributes.Directory) == 0)
                    throw Fail(BackupFailureKind.InvalidPath, "备份对象路径不是目录");
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(objectPath);
                }
                catch (Exception)
                {
                    throw Fail(BackupFailureKind.BackupWriteFailed, "无法创建备份对象目录");
                }
            }

            for (int attempt = 0; attempt < 8; attempt++)
            {
                DateTime utc = DateTime.UtcNow;
                string id = utc.ToString(
                        "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                string directory = Path.Combine(objectPath, id);

                FileAttributes existing;
                if (TryGetAttributes(
                    directory,
                    BackupFailureKind.BackupWriteFailed,
                    "备份目录不可用",
                    out existing))
                {
                    if ((existing & FileAttributes.ReparsePoint) != 0)
                        throw Fail(BackupFailureKind.ReparsePoint, "备份目录是重解析点");
                    continue;
                }

                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception)
                {
                    throw Fail(BackupFailureKind.BackupWriteFailed, "无法创建快照目录");
                }

                EnsureNoReparseInExistingChain(
                    directory, BackupFailureKind.ReparsePoint, "快照目录包含重解析点");
                return new SnapshotLocation(id, directory);
            }

            throw Fail(BackupFailureKind.BackupWriteFailed, "无法生成唯一快照目录");
        }

        private static BackupRef VerifyDirectory(
            string backupRoot,
            string objectName,
            string snapshotId,
            string snapshotDirectory)
        {
            ManifestInfo manifest = ReadManifest(
                backupRoot, objectName, snapshotId, snapshotDirectory);

            string payloadPath = Path.Combine(
                snapshotDirectory, PayloadFileName);
            byte[] payload = ReadRegularFile(
                payloadPath,
                MaxSourceBytes,
                BackupFailureKind.PayloadDamaged,
                "备份已损坏",
                FileShare.Read);
            if (payload.LongLength != manifest.Bytes)
                throw Fail(BackupFailureKind.PayloadDamaged, "备份已损坏");

            string actualPayloadSha = Sha256(payload);
            if (!string.Equals(
                actualPayloadSha, manifest.Sha256, StringComparison.Ordinal))
            {
                throw Fail(BackupFailureKind.PayloadDamaged, "备份已损坏");
            }

            return BackupRef.CreateVerified(
                backupRoot,
                objectName,
                snapshotId,
                manifest.Bytes,
                manifest.Sha256,
                snapshotDirectory);
        }

        /// <summary>
        /// 只校验快照目录、清单自身 checksum 与清单字段，不读取 payload。
        /// 供 VerifyDirectory 和“只列出产品格式快照”的目录列举复用。
        /// </summary>
        private static ManifestInfo ReadManifest(
            string backupRoot,
            string objectName,
            string snapshotId,
            string snapshotDirectory)
        {
            if (!IsSameOrInside(snapshotDirectory, backupRoot))
                throw Fail(BackupFailureKind.InvalidPath, "快照目录不在备份根内");

            EnsureNoReparseInExistingChain(
                snapshotDirectory, BackupFailureKind.ReparsePoint, "快照目录包含重解析点");
            EnsureDirectory(
                snapshotDirectory,
                BackupFailureKind.ManifestMissing,
                "快照目录不存在",
                BackupFailureKind.ManifestInvalid,
                "快照路径不是目录");

            string checksumPath = Path.Combine(
                snapshotDirectory, ManifestChecksumFileName);
            string manifestPath = Path.Combine(
                snapshotDirectory, ManifestFileName);

            byte[] checksumBytes = ReadRegularFile(
                checksumPath,
                256,
                BackupFailureKind.ManifestMissing,
                "manifest checksum 不存在或不可读",
                FileShare.Read);
            string expectedManifestSha = ParseChecksum(checksumBytes);

            byte[] manifestBytes = ReadRegularFile(
                manifestPath,
                64 * 1024,
                BackupFailureKind.ManifestMissing,
                "manifest 不存在或不可读",
                FileShare.Read);
            string actualManifestSha = Sha256(manifestBytes);
            if (!string.Equals(
                expectedManifestSha, actualManifestSha, StringComparison.Ordinal))
            {
                throw Fail(
                    BackupFailureKind.ManifestChecksumMismatch,
                    "manifest 自身 checksum 校验失败");
            }

            ManifestInfo manifest = ParseManifest(manifestBytes);
            if (!string.Equals(manifest.ObjectName, objectName, StringComparison.Ordinal)
                || !string.Equals(manifest.SnapshotId, snapshotId, StringComparison.Ordinal))
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 对象或快照 ID 不符");
            }
            if (!string.Equals(
                manifest.PayloadFile, PayloadFileName, StringComparison.Ordinal))
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest payload 文件名无效");
            }
            if (manifest.Bytes < 0 || manifest.Bytes > MaxSourceBytes)
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 字节数无效");

            return manifest;
        }

        private static ManifestInfo ParseManifest(byte[] manifestBytes)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(manifestBytes);
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 编码无效");
            }

            object parsed;
            try
            {
                parsed = new JavaScriptSerializer().DeserializeObject(text);
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest JSON 无效");
            }

            var map = parsed as Dictionary<string, object>;
            if (map == null)
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 不是对象");

            string schema = RequireString(map, ManifestSchemaKey);
            string objectName = RequireString(map, ManifestObjectKey);
            string sha256 = RequireString(map, ManifestShaKey);
            string snapshotId = RequireString(map, ManifestSnapshotKey);
            string payloadFile = RequireString(map, ManifestPayloadKey);
            RequireString(map, ManifestCreatedKey);

            long bytes;
            if (!TryGetInt64(map, ManifestBytesKey, out bytes)
                || bytes < 0
                || bytes > MaxSourceBytes
                || !IsHex(sha256, 64))
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 字段无效");
            }
            if (!string.Equals(schema, ManifestSchema, StringComparison.Ordinal))
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest schema 不支持");

            return new ManifestInfo
            {
                ObjectName = objectName,
                Bytes = bytes,
                Sha256 = sha256.ToLowerInvariant(),
                SnapshotId = snapshotId,
                PayloadFile = payloadFile
            };
        }

        private static string RequireString(
            IDictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value)
                || !(value is string)
                || string.IsNullOrEmpty((string)value))
            {
                throw Fail(BackupFailureKind.ManifestInvalid, "manifest 缺少字段");
            }
            return (string)value;
        }

        private static bool TryGetInt64(
            IDictionary<string, object> map, string key, out long value)
        {
            value = 0;
            object raw;
            if (!map.TryGetValue(key, out raw)) return false;

            if (raw is int)
            {
                value = (int)raw;
                return true;
            }
            if (raw is long)
            {
                value = (long)raw;
                return true;
            }
            if (raw is short)
            {
                value = (short)raw;
                return true;
            }
            if (raw is byte)
            {
                value = (byte)raw;
                return true;
            }
            if (raw is decimal)
            {
                decimal d = (decimal)raw;
                if (d != decimal.Truncate(d)
                    || d < long.MinValue || d > long.MaxValue) return false;
                value = (long)d;
                return true;
            }
            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d) || double.IsInfinity(d)
                    || d != Math.Truncate(d)
                    || d < long.MinValue || d > long.MaxValue) return false;
                value = (long)d;
                return true;
            }
            return false;
        }

        private static string ParseChecksum(byte[] checksumBytes)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(checksumBytes);
            }
            catch (Exception)
            {
                throw Fail(
                    BackupFailureKind.ManifestChecksumMismatch,
                    "manifest checksum 无效");
            }

            if (text.EndsWith("\r\n", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 2);
            else if (text.EndsWith("\n", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);

            if (!IsHex(text, 64))
                throw Fail(
                    BackupFailureKind.ManifestChecksumMismatch,
                    "manifest checksum 无效");
            return text.ToLowerInvariant();
        }

        private static byte[] BuildManifest(
            string objectName,
            long bytes,
            string sha256,
            string snapshotId,
            DateTime utc)
        {
            var manifest = new Dictionary<string, object>(StringComparer.Ordinal);
            manifest[ManifestSchemaKey] = ManifestSchema;
            manifest[ManifestObjectKey] = objectName;
            manifest[ManifestBytesKey] = bytes;
            manifest[ManifestShaKey] = sha256;
            manifest[ManifestSnapshotKey] = snapshotId;
            manifest[ManifestCreatedKey] = utc.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            manifest[ManifestPayloadKey] = PayloadFileName;

            try
            {
                string json = new JavaScriptSerializer().Serialize(manifest);
                return new UTF8Encoding(false).GetBytes(json);
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.BackupWriteFailed, "manifest 生成失败");
            }
        }

        private static byte[] ReadRegularFile(
            string path,
            long maxBytes,
            BackupFailureKind failure,
            string message,
            FileShare share)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0
                    || (attributes & FileAttributes.Directory) != 0)
                {
                    throw Fail(failure, message);
                }

                using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, share))
                using (var memory = new MemoryStream())
                {
                    if (stream.Length > maxBytes)
                        throw Fail(failure, message);

                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (memory.Length > maxBytes - read)
                            throw Fail(failure, message);
                        memory.Write(buffer, 0, read);
                    }
                    return memory.ToArray();
                }
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(failure, message);
            }
        }

        private static void WriteNewFile(string path, byte[] bytes)
        {
            try
            {
                using (var stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.BackupWriteFailed, "无法写入备份文件");
            }
        }

        private static void EnsureDirectory(
            string path,
            BackupFailureKind missingKind,
            string missingMessage,
            BackupFailureKind invalidKind,
            string invalidMessage)
        {
            FileAttributes attributes;
            if (!TryGetAttributes(path, invalidKind, invalidMessage, out attributes))
                throw Fail(missingKind, missingMessage);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw Fail(BackupFailureKind.ReparsePoint, "路径是重解析点");
            if ((attributes & FileAttributes.Directory) == 0)
                throw Fail(invalidKind, invalidMessage);
        }

        private static bool TryGetAttributes(
            string path,
            BackupFailureKind failure,
            string message,
            out FileAttributes attributes)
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
                throw Fail(failure, message);
            }
        }

        private static void EnsureNoReparseInExistingChain(
            string path,
            BackupFailureKind failure,
            string message)
        {
            string current = path;
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw Fail(failure, message);
                }
                catch (BackupException)
                {
                    throw;
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (Exception)
                {
                    throw Fail(failure, message);
                }

                DirectoryInfo parent;
                try
                {
                    parent = Directory.GetParent(current);
                }
                catch (Exception)
                {
                    throw Fail(failure, message);
                }
                if (parent == null
                    || string.Equals(
                        parent.FullName, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent.FullName;
            }
        }

        private static string NormalizeDirectory(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw Fail(BackupFailureKind.InvalidArgument, label + "为空");

            bool absolute;
            try
            {
                absolute = IsAbsolutePath(path);
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.InvalidPath, label + "无效");
            }
            if (!absolute)
                throw Fail(
                    BackupFailureKind.InvalidArgument,
                    label + "必须是完整绝对路径");

            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root))
                    throw Fail(BackupFailureKind.InvalidPath, label + "没有有效根");
                if (full.Length > root.Length)
                    full = full.TrimEnd('\\', '/');
                return full;
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Fail(BackupFailureKind.InvalidPath, label + "无效");
            }
        }

        private static bool IsAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                return false;
            if (path.Length > 1 && path[1] == ':')
                return path.Length > 2 && (path[2] == '\\' || path[2] == '/');
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                return true;
            string prefix = root;
            if (!prefix.EndsWith("\\", StringComparison.Ordinal)
                && !prefix.EndsWith("/", StringComparison.Ordinal))
            {
                prefix += Path.DirectorySeparatorChar;
            }
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeSnapshotId(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)
                || snapshotId.Length > 80
                || snapshotId == "."
                || snapshotId == "..")
            {
                return false;
            }
            foreach (char c in snapshotId)
            {
                if (!((c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || c == '-'))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsHex(string value, int length)
        {
            if (value == null || value.Length != length) return false;
            foreach (char c in value)
            {
                if (!((c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'f')
                    || (c >= 'A' && c <= 'F')))
                {
                    return false;
                }
            }
            return true;
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i]) return false;
            }
            return true;
        }

        private static void ValidateObjectName(string objectName)
        {
            if (!IsSupportedObject(objectName))
                throw Fail(BackupFailureKind.InvalidObject, "对象名不受支持");
        }

        private static BackupException Fail(BackupFailureKind kind, string message)
        {
            return new BackupException(kind, message);
        }

        private sealed class SourceSnapshot
        {
            public byte[] Bytes;
            public long Length;
            public string Sha256;
        }

        private sealed class SnapshotLocation
        {
            public SnapshotLocation(string id, string directory)
            {
                Id = id;
                Directory = directory;
            }

            public string Id { get; private set; }
            public string Directory { get; private set; }
        }

        private sealed class ManifestInfo
        {
            public string ObjectName;
            public long Bytes;
            public string Sha256;
            public string SnapshotId;
            public string PayloadFile;
        }
    }
}
