using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SteamToolbox.Core.Switching
{
    /// <summary>
    /// 切换事务的私有记录。plan.json 可以保存 K1 的绝对路径和哈希；
    /// journal.jsonl 只保存状态、摘要和事务标识，不写文件内容。
    /// </summary>
    internal sealed class SwitchTransaction
    {
        public const string Schema = "steamtoolbox-switch-txn/1";
        public const string PlanFileName = "plan.json";
        public const string JournalFileName = "journal.jsonl";
        public const string ChecksumsFileName = "checksums.txt";
        public const string PreservedFileName = "k1-before.bin";

        private readonly string _directory;
        private readonly string _planPath;
        private readonly string _journalPath;
        private readonly string _checksumsPath;
        private readonly string _preservedPath;
        private readonly Dictionary<string, object> _plan;

        public SwitchTransaction(
            string dataRoot,
            string txnId,
            SwitchPreset preset,
            string sourcePath,
            string targetPath,
            string sourceBeforeSha256,
            long sourceBeforeBytes)
        {
            _directory = Path.Combine(Path.Combine(dataRoot, "txn"), txnId);
            _planPath = Path.Combine(_directory, PlanFileName);
            _journalPath = Path.Combine(_directory, JournalFileName);
            _checksumsPath = Path.Combine(_directory, ChecksumsFileName);
            _preservedPath = Path.Combine(_directory, PreservedFileName);

            _plan = new Dictionary<string, object>(StringComparer.Ordinal);
            _plan["schema"] = Schema;
            _plan["txnId"] = txnId;
            _plan["preset"] = preset.ToString();
            _plan["simulation"] = true;
            _plan["objectName"] = SwitchExecutionService.InjectorFileName;
            _plan["sourcePath"] = sourcePath;
            _plan["targetPath"] = targetPath;
            _plan["sourceBeforeSha256"] = sourceBeforeSha256;
            _plan["sourceBeforeBytes"] = sourceBeforeBytes;
            _plan["targetBeforeExists"] = false;
            _plan["preservedPath"] = _preservedPath;
            _plan["createdUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        public string DirectoryPath { get { return _directory; } }
        public string PlanPath { get { return _planPath; } }
        public string JournalPath { get { return _journalPath; } }
        public string ChecksumsPath { get { return _checksumsPath; } }
        public string PreservedPath { get { return _preservedPath; } }

        public void Create()
        {
            if (Directory.Exists(_directory))
                throw new SwitchTransactionException("切换事务目录已存在");

            try
            {
                Directory.CreateDirectory(_directory);
                WriteNewFile(_planPath, Serialize(_plan));
            }
            catch (SwitchTransactionException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new SwitchTransactionException("切换事务计划写入失败");
            }

            Append("planned", "事务计划已落盘");
        }

        public void WritePreserved(byte[] bytes)
        {
            if (bytes == null)
                throw new SwitchTransactionException("K1 原字节为空");
            WriteNewFile(_preservedPath, bytes);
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
            entry["sourceBeforeSha256"] = _plan["sourceBeforeSha256"];
            entry["targetBeforeExists"] = false;
            if (!string.IsNullOrEmpty(extraKey))
                entry[extraKey] = extraValue;

            byte[] json = Serialize(entry);
            byte[] newline = Encoding.UTF8.GetBytes(Environment.NewLine);
            try
            {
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
            catch (Exception)
            {
                throw new SwitchTransactionException("切换事务 journal 写入失败");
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
                throw new SwitchTransactionException("切换事务 JSON 生成失败");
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
                throw new SwitchTransactionException("切换事务文件写入失败");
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

    internal sealed class SwitchTransactionException : Exception
    {
        public SwitchTransactionException(string message) : base(message)
        {
        }
    }
}
