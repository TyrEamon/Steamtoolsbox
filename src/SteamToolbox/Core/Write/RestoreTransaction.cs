using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Write
{
    /// <summary>
    /// 只写 dataRoot\txn 的事务记录。计划、journal 与校验和均保留绝对路径/哈希，
    /// 不写 payload 原文；普通 oplog 由调用方另行写脱敏摘要。
    /// </summary>
    internal sealed class RestoreTransaction
    {
        public const string Schema = "steamtoolbox-restore-txn/1";
        public const string PlanFileName = "plan.json";
        public const string JournalFileName = "journal.jsonl";
        public const string ChecksumsFileName = "checksums.txt";

        private readonly string _directory;
        private readonly string _planPath;
        private readonly string _journalPath;
        private readonly string _checksumsPath;
        private readonly Dictionary<string, object> _plan;

        public RestoreTransaction(
            string dataRoot,
            string txnId,
            string objectName,
            string targetPath,
            string stagingPath,
            string originalPath,
            string sourceSnapshotId,
            string sourceSha256,
            long sourceBytes,
            string beforeSha256,
            long beforeBytes,
            string preRestoreSnapshotId)
        {
            _directory = Path.Combine(Path.Combine(dataRoot, "txn"), txnId);
            _planPath = Path.Combine(_directory, PlanFileName);
            _journalPath = Path.Combine(_directory, JournalFileName);
            _checksumsPath = Path.Combine(_directory, ChecksumsFileName);

            _plan = new Dictionary<string, object>(StringComparer.Ordinal);
            _plan["schema"] = Schema;
            _plan["txnId"] = txnId;
            _plan["objectName"] = objectName;
            _plan["sourceSnapshotId"] = sourceSnapshotId;
            _plan["sourceSha256"] = sourceSha256;
            _plan["sourceBytes"] = sourceBytes;
            _plan["targetPath"] = targetPath;
            _plan["targetBeforeSha256"] = beforeSha256;
            _plan["targetBeforeBytes"] = beforeBytes;
            _plan["stagingPath"] = stagingPath;
            _plan["originalPath"] = originalPath;
            _plan["preRestoreSnapshotId"] = preRestoreSnapshotId;
            _plan["createdUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        public string DirectoryPath { get { return _directory; } }
        public string PlanPath { get { return _planPath; } }
        public string JournalPath { get { return _journalPath; } }
        public string ChecksumsPath { get { return _checksumsPath; } }

        public void Create()
        {
            if (Directory.Exists(_directory))
                throw new RestoreTransactionException("事务目录已存在");

            Directory.CreateDirectory(_directory);
            WriteNewFile(_planPath, Serialize(_plan));
            Append("planned", "事务计划已落盘");
        }

        public void Append(string state, string detail)
        {
            Append(state, detail, null, null);
        }

        public void Append(
            string state,
            string detail,
            string extraKey,
            string extraValue)
        {
            var entry = new Dictionary<string, object>(StringComparer.Ordinal);
            entry["tsUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            entry["state"] = state;
            entry["detail"] = detail;
            entry["sourceSha256"] = _plan["sourceSha256"];
            entry["targetBeforeSha256"] = _plan["targetBeforeSha256"];
            if (!string.IsNullOrEmpty(extraKey))
                entry[extraKey] = extraValue;

            byte[] json = Serialize(entry);
            byte[] newline = Encoding.UTF8.GetBytes(Environment.NewLine);
            using (var stream = new FileStream(
                _journalPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read))
            {
                stream.Write(json, 0, json.Length);
                stream.Write(newline, 0, newline.Length);
                stream.Flush(true);
            }
        }

        public void WriteChecksums()
        {
            string planSha = Sha256(File.ReadAllBytes(_planPath));
            string journalSha = Sha256(File.ReadAllBytes(_journalPath));
            string text = PlanFileName + " " + planSha + "\n"
                + JournalFileName + " " + journalSha + "\n";
            WriteNewFile(_checksumsPath, new UTF8Encoding(false).GetBytes(text));
        }

        private static byte[] Serialize(IDictionary<string, object> value)
        {
            try
            {
                return new UTF8Encoding(false).GetBytes(
                    new JavaScriptSerializer().Serialize(value));
            }
            catch (Exception)
            {
                throw new RestoreTransactionException("事务 JSON 生成失败");
            }
        }

        private static void WriteNewFile(string path, byte[] bytes)
        {
            try
            {
                using (var stream = new FileStream(
                    path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
            }
            catch (Exception)
            {
                throw new RestoreTransactionException("事务文件写入失败");
            }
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
    }

    internal sealed class RestoreTransactionException : Exception
    {
        public RestoreTransactionException(string message) : base(message)
        {
        }
    }
}
