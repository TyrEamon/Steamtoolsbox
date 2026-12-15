using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using SteamToolbox.Core;
using SteamToolbox.Core.Backup;
using SteamToolbox.Core.Write;

namespace SteamToolbox.UI.Pages
{
    /// <summary>
    /// 备份恢复：手动创建、校验快照；恢复只在显式模拟目录开放。
    /// 页面不自动读取目录、不自动创建或恢复快照。
    /// </summary>
    public sealed class BackupPage : PageBase
    {
        private readonly SessionView _v;
        private readonly ComboBox _object = new ComboBox();
        private readonly ComboBox _snapshot = new ComboBox();
        private readonly Label _source = new Label();
        private readonly Label _root = new Label();
        private readonly Label _mode = new Label();
        private readonly Label _result = new Label();
        private readonly Label _status = new Label();
        private readonly FlatButton _create = new FlatButton();
        private readonly FlatButton _verify = new FlatButton();
        private readonly FlatButton _refresh = new FlatButton();
        private readonly FlatButton _restore = new FlatButton();
        private readonly BackupPageFeedback _feedback = new BackupPageFeedback();
        private bool _busy;
        private bool _suppressSelectionReset;
        private int _generation;

        public BackupPage(SessionView view)
        {
            _v = view;

            var stack = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Theme.Bg
            };
            stack.Controls.Add(Theme.Title("备份恢复"));
            stack.Controls.Add(Theme.Sub(
                "手动创建/校验单文件快照；恢复仅在模拟目录验证模式开放。"
                + "页面不会自动执行快照、恢复或其他写入。"));

            stack.Controls.Add(OperationCard());
            stack.Controls.Add(Card("单文件快照范围", new[]
            {
                "只接受 config.vdf 与 loginusers.vdf，源对象固定为 Steam 根下的 config 目录。",
                "创建前显示对象与备份根，并要求点击确认；不会自动创建快照。",
                "快照包含完整原始字节和 manifest 校验信息；页面只显示元数据，不显示文件原文或 token。",
                "备份只写入备份根；不修改 Steam 目录，也不删除已有文件。"
            }));

            stack.Controls.Add(Card("从备份恢复", new[]
            {
                "仅模拟目录可执行；正常模式保持禁用。先校验所选快照，再单独确认恢复。",
                "模拟根需有 .steamtoolbox-simulation-root 标记，且不得存在 steam.exe。",
                "恢复前强制创建 pre-restore 快照；失败即中止，没有强制继续或跳过校验入口。",
                "崩溃后的恢复事务处理仍保持“显式选择”口径：重启后由用户选择回滚或丢弃并保留现场，默认不自动执行。",
                "脱敏诊断报告不是备份，不能作为恢复来源。"
            }));

            stack.Controls.Add(Card("报告与备份的区别", new[]
            {
                "脱敏诊断报告：给人看、可上传，不含可恢复的原始字节。",
                "配置快照：只保存在备份根内，可校验；本页不显示文件内容。"
            }));

            Controls.Add(stack);
            RefreshView();
        }

        public override void RefreshView()
        {
            UpdatePaths();
            if (!_busy)
            {
                _generation++;
                ClearSnapshots();
                _feedback.ResetText(
                    "尚未创建或校验。点击上方按钮开始；页面不会自动读取目录。",
                    "等待手动操作；不会自动创建快照。");
                ApplyFeedback(Theme.TextSub);
            }
            UpdateButtonState();
        }

        private Control OperationCard()
        {
            var p = new Panel
            {
                Width = 880,
                Height = 330,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12),
                BorderStyle = BorderStyle.FixedSingle
            };
            var body = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Width = 840
            };

            body.Controls.Add(new Label
            {
                Text = "手动操作",
                Font = Theme.H2,
                ForeColor = Theme.Text,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            });
            _mode.Font = Theme.Body;
            _mode.ForeColor = Theme.TextSub;
            _mode.AutoSize = true;
            _mode.MaximumSize = new Size(820, 0);
            _mode.Margin = new Padding(0, 0, 0, 6);
            body.Controls.Add(_mode);

            _object.DropDownStyle = ComboBoxStyle.DropDownList;
            _object.Width = 220;
            _object.Font = Theme.Body;
            _object.Items.Add(BackupStore.ConfigFileName);
            _object.Items.Add(BackupStore.LoginUsersFileName);
            _object.SelectedIndex = 0;
            _object.SelectedIndexChanged += delegate
            {
                if (_busy) return;
                _generation++;
                ClearSnapshots();
                UpdateSourceText();
                _feedback.ResetForSelection(null);
                ApplyFeedback(Theme.TextSub);
                UpdateButtonState();
            };

            var objectRow = Row();
            objectRow.Controls.Add(InlineLabel("对象："));
            objectRow.Controls.Add(_object);
            objectRow.Controls.Add(InlineLabel("源：Steam 根/config"));
            body.Controls.Add(objectRow);

            _source.Font = Theme.Body;
            _source.ForeColor = Theme.TextSub;
            _source.AutoSize = true;
            _source.MaximumSize = new Size(820, 0);
            _source.Margin = new Padding(0, 0, 0, 4);
            body.Controls.Add(_source);

            var rootRow = Row();
            rootRow.Controls.Add(InlineLabel("备份根："));
            _root.Font = Theme.Body;
            _root.ForeColor = Theme.TextSub;
            _root.AutoSize = true;
            _root.MaximumSize = new Size(650, 0);
            _root.Margin = new Padding(0, 2, 0, 2);
            rootRow.Controls.Add(_root);
            body.Controls.Add(rootRow);

            var snapshotRow = Row();
            snapshotRow.Controls.Add(InlineLabel("快照 ID："));
            _snapshot.DropDownStyle = ComboBoxStyle.DropDownList;
            _snapshot.Width = 430;
            _snapshot.Font = Theme.Body;
            _snapshot.Margin = new Padding(0, 0, 8, 0);
            _snapshot.SelectedIndexChanged += delegate
            {
                if (_feedback.ShouldResetForSelection(_busy, _suppressSelectionReset))
                {
                    _feedback.ResetForSelection(_snapshot.SelectedItem as string);
                    ApplyFeedback(Theme.TextSub);
                }
                UpdateButtonState();
            };
            snapshotRow.Controls.Add(_snapshot);
            _refresh.Text = "刷新快照列表";
            _refresh.Width = 120;
            _refresh.Margin = new Padding(0, 0, 0, 0);
            _refresh.Click += RefreshClicked;
            snapshotRow.Controls.Add(_refresh);
            body.Controls.Add(snapshotRow);

            var actionRow = Row();
            _create.Text = "创建配置快照（需确认）";
            _create.Width = 190;
            _create.Click += CreateClicked;
            actionRow.Controls.Add(_create);

            _verify.Text = "校验所选备份";
            _verify.Width = 120;
            _verify.Click += VerifyClicked;
            actionRow.Controls.Add(_verify);

            _restore.Text = _v.IsSimulation
                ? "模拟恢复所选备份（需确认）"
                : "从备份恢复（未开放）";
            _restore.Width = 205;
            _restore.Enabled = false;
            _restore.BackColor = Color.FromArgb(0xF0, 0xF1, 0xF3);
            _restore.ForeColor = Theme.TextSub;
            _restore.Click += RestoreClicked;
            actionRow.Controls.Add(_restore);
            body.Controls.Add(actionRow);

            _result.Font = Theme.Body;
            _result.ForeColor = Theme.TextSub;
            _result.AutoSize = true;
            _result.MaximumSize = new Size(820, 0);
            _result.Margin = new Padding(0, 10, 0, 4);
            body.Controls.Add(_result);

            _status.Font = Theme.Body;
            _status.ForeColor = Theme.TextSub;
            _status.AutoSize = true;
            _status.MaximumSize = new Size(820, 0);
            _status.Margin = new Padding(0, 0, 0, 0);
            body.Controls.Add(_status);

            p.Controls.Add(body);
            return p;
        }

        private void UpdatePaths()
        {
            string backupRoot = FixedOrSettingsBackupRoot();
            _mode.Text = _v.IsSimulation
                ? "模拟模式：目录由 --simulation-root 与 --simulation-data-root/backups 固定。"
                : "正常模式：只有点击下方按钮后才读取所选目录。";
            _root.Text = string.IsNullOrWhiteSpace(backupRoot)
                ? "未设置"
                : backupRoot;
            UpdateSourceText();
        }

        private void UpdateSourceText()
        {
            _source.Text = "源对象：" + SelectedObject()
                + "（仅创建时读取 Steam 根/config，绝不修改源目录）";
        }

        private bool TryGetBackupRoot(out string backupRoot, out string error)
        {
            backupRoot = FixedOrSettingsBackupRoot();
            error = null;
            if (string.IsNullOrWhiteSpace(backupRoot))
            {
                error = "备份根未设置；请先在设置中配置备份根。";
                return false;
            }
            return true;
        }

        private bool TryGetRoots(
            out string steamRoot, out string backupRoot, out string error)
        {
            steamRoot = FixedOrSettingsSteamRoot();
            backupRoot = FixedOrSettingsBackupRoot();
            error = null;
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                error = "Steam 根未设置；请先在设置中选择 Steam 安装目录。";
                return false;
            }
            if (string.IsNullOrWhiteSpace(backupRoot))
            {
                error = "备份根未设置；请先在设置中配置备份根。";
                return false;
            }
            return true;
        }

        private string FixedOrSettingsSteamRoot()
        {
            if (_v.IsSimulation) return _v.SimulationSteamRoot;
            return _v.Settings == null ? null : _v.Settings.SteamRoot;
        }

        private string FixedOrSettingsBackupRoot()
        {
            if (_v.IsSimulation) return _v.SimulationBackupRoot;
            return _v.Settings == null ? null : _v.Settings.ResolvedBackupRoot;
        }

        private string SelectedObject()
        {
            string value = _object.SelectedItem as string;
            return string.IsNullOrEmpty(value) ? BackupStore.ConfigFileName : value;
        }

        private async void CreateClicked(object sender, EventArgs e)
        {
            if (_busy) return;

            string steamRoot, backupRoot, error;
            if (!TryGetRoots(out steamRoot, out backupRoot, out error))
            {
                ShowInputError(error);
                return;
            }
            string objectName = SelectedObject();
            if (!BackupStore.IsSupportedObject(objectName))
            {
                ShowInputError("对象名不受支持；只能选择 config.vdf 或 loginusers.vdf。");
                return;
            }

            _feedback.ResetForOperation("等待确认创建配置快照…");
            ApplyFeedback(Theme.TextSub);

            string confirm = "即将创建配置快照：\r\n\r\n"
                + "源对象：" + objectName + "\r\n"
                + "备份根：" + backupRoot + "\r\n\r\n"
                + "只会读取源对象并在备份根创建新快照；不会修改 Steam 目录，"
                + "不会自动执行恢复。\r\n\r\n确认创建？";
            if (MessageBox.Show(
                this,
                confirm,
                "确认创建配置快照",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _feedback.ResetText(
                    "已取消创建；未读取或写入任何文件。",
                    "已取消创建；未读取或写入任何文件。");
                ApplyFeedback(Theme.TextSub);
                return;
            }

            int generation = ++_generation;
            SetBusy(true, "正在后台创建并校验快照…");
            try
            {
                BackupRef reference = await Task.Run(() =>
                {
                    BackupRef created = BackupStore.Take(steamRoot, backupRoot, objectName);
                    return BackupStore.Verify(created);
                });
                if (IsDisposed || generation != _generation) return;

                AddOrSelectSnapshot(reference.SnapshotId);
                _feedback.MarkVerified(
                    "对象：" + reference.ObjectName + "\r\n"
                    + "快照 ID：" + reference.SnapshotId + "\r\n"
                    + "字节数：" + BackupPageText.FormatBytes(reference.PayloadBytes)
                    + "（" + reference.PayloadBytes.ToString(CultureInfo.InvariantCulture) + " B）\r\n"
                    + "校验结果：通过（manifest、payload 字节数与 SHA256 一致）",
                    "创建完成；未修改 Steam 目录。");
                ApplyFeedback(Theme.Ok);
                UpdateButtonState();
                Log("backup.create",
                    "object", reference.ObjectName,
                    "snapshotId", reference.SnapshotId,
                    "bytes", reference.PayloadBytes.ToString(CultureInfo.InvariantCulture),
                    "result", "verified");
            }
            catch (BackupException ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowFailure("创建未完成", ex, "backup.create", objectName, null);
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowUnexpected("创建未完成", ex, "backup.create", objectName, null);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false, null);
            }
        }

        private async void VerifyClicked(object sender, EventArgs e)
        {
            if (_busy) return;

            string backupRoot, error;
            if (!TryGetBackupRoot(out backupRoot, out error))
            {
                ShowInputError(error);
                return;
            }
            string objectName = SelectedObject();
            string snapshotId = _snapshot.SelectedItem as string;
            if (!BackupStore.IsSupportedObject(objectName)
                || string.IsNullOrEmpty(snapshotId)
                || _snapshot.Items.IndexOf(snapshotId) < 0)
            {
                ShowInputError("请先从当前备份根列出的快照中选择一个对象和快照 ID。");
                return;
            }

            SetBusy(true, "正在后台校验所选备份…");
            try
            {
                BackupRef reference = await Task.Run(
                    () => BackupStore.VerifyAt(backupRoot, objectName, snapshotId));
                if (IsDisposed) return;

                _feedback.MarkVerified(
                    "对象：" + reference.ObjectName + "\r\n"
                    + "快照 ID：" + reference.SnapshotId + "\r\n"
                    + "字节数：" + BackupPageText.FormatBytes(reference.PayloadBytes)
                    + "（" + reference.PayloadBytes.ToString(CultureInfo.InvariantCulture) + " B）\r\n"
                    + "校验结果：通过（manifest、payload 字节数与 SHA256 一致）",
                    "校验通过；未修改任何文件。");
                ApplyFeedback(Theme.Ok);
                UpdateButtonState();
                Log("backup.verify",
                    "object", reference.ObjectName,
                    "snapshotId", reference.SnapshotId,
                    "bytes", reference.PayloadBytes.ToString(CultureInfo.InvariantCulture),
                    "result", "verified");
            }
            catch (BackupException ex)
            {
                if (IsDisposed) return;
                ShowFailure("校验拒绝", ex, "backup.verify", objectName, snapshotId);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                ShowUnexpected("校验未完成", ex, "backup.verify", objectName, snapshotId);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false, null);
            }
        }

        private async void RestoreClicked(object sender, EventArgs e)
        {
            if (_busy || !_v.IsSimulation || !_feedback.IsVerified) return;

            string steamRoot, backupRoot, error;
            if (!TryGetRoots(out steamRoot, out backupRoot, out error))
            {
                ShowInputError(error);
                return;
            }
            string dataRoot = _v.SimulationDataRoot;
            string objectName = SelectedObject();
            string snapshotId = _snapshot.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(dataRoot)
                || !BackupStore.IsSupportedObject(objectName)
                || string.IsNullOrEmpty(snapshotId)
                || _snapshot.Items.IndexOf(snapshotId) < 0)
            {
                ShowInputError("模拟目录或所选快照无效；请重新校验备份。");
                return;
            }
            if (!SimulationRootGuard.IsMarked(steamRoot))
            {
                ShowInputError("模拟根缺少 .steamtoolbox-simulation-root 标记，或发现 steam.exe；恢复未开始。");
                return;
            }

            string target = System.IO.Path.Combine(steamRoot, "config", objectName);
            string confirm = "仅在模拟目录执行恢复：\r\n\r\n"
                + "目标：" + target + "\r\n"
                + "快照 ID：" + snapshotId + "\r\n\r\n"
                + "将先重新校验备份并创建还原前快照，然后替换模拟目标文件。"
                + "若快照或校验失败，操作会中止；不会修改真实 Steam 目录。\r\n\r\n确认恢复？";
            if (MessageBox.Show(
                this, confirm, "确认模拟恢复", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _feedback.ResetForSelection(snapshotId);
                ApplyFeedback(Theme.TextSub);
                UpdateButtonState();
                return;
            }

            int generation = ++_generation;
            SetBusy(true, "正在模拟目录中恢复并校验…");
            try
            {
                RestoreResult result = await Task.Run(() =>
                {
                    BackupRef reference = BackupStore.VerifyAt(
                        backupRoot, objectName, snapshotId);
                    return RestoreService.Restore(
                        reference, steamRoot, dataRoot, true);
                });
                if (IsDisposed || generation != _generation) return;

                if (result.Succeeded)
                {
                    _feedback.ResetText(
                        "模拟恢复完成；目标已与所选快照校验一致。\r\n"
                        + "还原前快照 ID：" + result.PreRestoreSnapshotId + "\r\n"
                        + "事务 ID：" + result.TransactionId,
                        "仅模拟目录已恢复；真实目录未修改。");
                    ApplyFeedback(Theme.Ok);
                }
                else
                {
                    _feedback.ResetText(
                        "模拟恢复未完成：" + result.Message + "\r\n"
                        + "状态：" + result.Status,
                        result.SafeHalt
                            ? "已进入 SAFE_HALT；保留事务现场，停止后续写入。"
                            : "未提交恢复；检查备份与事务记录后再操作。");
                    ApplyFeedback(Theme.Bad);
                    if (result.SafeHalt)
                    {
                        MessageBox.Show(this,
                            "模拟恢复回滚失败，保留现场。请停止写入并检查以下本地路径：\r\n"
                            + string.Join("\r\n", result.SafeHaltPaths),
                            "SAFE_HALT", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                Log("backup.restore.simulation",
                    "object", objectName,
                    "snapshotId", snapshotId,
                    "result", result.Status.ToString());
            }
            catch (BackupException ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowFailure("模拟恢复被拒绝", ex,
                    "backup.restore.simulation", objectName, snapshotId);
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowUnexpected("模拟恢复未完成", ex,
                    "backup.restore.simulation", objectName, snapshotId);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false, null);
            }
        }

        private async void RefreshClicked(object sender, EventArgs e)
        {
            if (_busy) return;

            string backupRoot, error;
            if (!TryGetBackupRoot(out backupRoot, out error))
            {
                ShowInputError(error);
                return;
            }
            string objectName = SelectedObject();
            if (!BackupStore.IsSupportedObject(objectName))
            {
                ShowInputError("对象名不受支持；只能选择 config.vdf 或 loginusers.vdf。");
                return;
            }

            int generation = ++_generation;
            SetBusy(true, "正在后台列出符合本产品格式的快照…");
            try
            {
                SnapshotListResult listing = await Task.Run(
                    () => BackupStore.ListSnapshotsDetailed(backupRoot, objectName));
                if (IsDisposed || generation != _generation) return;

                ReplaceSnapshots(listing.SnapshotIds);
                _feedback.ResetText(
                    BackupPageText.SnapshotListStatus(listing),
                    ListStatusText(listing));
                ApplyFeedback(ListResultColor(listing));
                Log("backup.list",
                    "object", objectName,
                    "count", listing.SnapshotIds.Count.ToString(CultureInfo.InvariantCulture),
                    "skipped", listing.SkippedCandidates.ToString(CultureInfo.InvariantCulture),
                    "rootState", listing.RootState.ToString(),
                    "result", "ok");
            }
            catch (BackupException ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowFailure("无法列出快照", ex, "backup.list", objectName, null);
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _generation) return;
                ShowUnexpected("无法列出快照", ex, "backup.list", objectName, null);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false, null);
            }
        }

        private void AddOrSelectSnapshot(string snapshotId)
        {
            _suppressSelectionReset = true;
            try
            {
                int index = _snapshot.Items.IndexOf(snapshotId);
                if (index < 0)
                {
                    _snapshot.Items.Insert(0, snapshotId);
                    index = 0;
                }
                _snapshot.SelectedIndex = index;
            }
            finally
            {
                _suppressSelectionReset = false;
            }
            UpdateButtonState();
        }

        private void ReplaceSnapshots(IList<string> snapshotIds)
        {
            _suppressSelectionReset = true;
            try
            {
                _snapshot.Items.Clear();
                if (snapshotIds != null)
                {
                    foreach (string id in snapshotIds) _snapshot.Items.Add(id);
                }
                if (_snapshot.Items.Count > 0) _snapshot.SelectedIndex = 0;
            }
            finally
            {
                _suppressSelectionReset = false;
            }
            UpdateButtonState();
        }

        private void ClearSnapshots()
        {
            _snapshot.Items.Clear();
            _snapshot.SelectedIndex = -1;
            UpdateButtonState();
        }

        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            _object.Enabled = !busy;
            _snapshot.Enabled = !busy;
            _refresh.Enabled = !busy;
            _create.Enabled = !busy;
            _restore.Enabled = false;
            _verify.Enabled = !busy && _snapshot.SelectedIndex >= 0;
            if (busy)
            {
                _feedback.ResetForOperation(status);
                ApplyFeedback(Theme.TextSub);
            }
            else if (status != null)
            {
                _status.Text = status;
            }
            if (!busy) UpdateButtonState();
        }

        private void UpdateButtonState()
        {
            _verify.Enabled = !_busy && _snapshot.SelectedIndex >= 0;
            _restore.Enabled = !_busy && _v.IsSimulation
                && _feedback.IsVerified && _snapshot.SelectedIndex >= 0;
        }

        private void ApplyFeedback(Color color)
        {
            _result.Text = _feedback.ResultText;
            _result.ForeColor = color;
            _status.Text = _feedback.StatusText;
        }

        private static string ListStatusText(SnapshotListResult result)
        {
            if (result.RootState == BackupRootState.Missing)
                return "备份根不存在；未修改任何文件。";
            if (result.RootState == BackupRootState.Unreadable)
                return "备份根不可读；未修改任何文件。";
            return "快照列表已更新；未修改任何文件。";
        }

        private static Color ListResultColor(SnapshotListResult result)
        {
            if (result.RootState == BackupRootState.Unreadable) return Theme.Bad;
            if (result.RootState == BackupRootState.Missing
                || result.SkippedCandidates > 0)
            {
                return Theme.Undetermined;
            }
            return Theme.TextSub;
        }

        private void ShowInputError(string message)
        {
            _feedback.ResetText(message, "操作未开始。");
            ApplyFeedback(Theme.Bad);
            MessageBox.Show(this, message, "无法执行", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void ShowFailure(
            string title,
            BackupException ex,
            string eventName,
            string objectName,
            string snapshotId)
        {
            string explanation = BackupPageText.Explain(ex.Kind);
            _feedback.ResetText(
                title + "\r\n" + explanation,
                title + "；没有强制继续入口。");
            ApplyFeedback(Theme.Bad);
            LogFailure(eventName, "rejected", ex.Kind.ToString(), objectName, snapshotId);
        }

        private void ShowUnexpected(
            string title,
            Exception ex,
            string eventName,
            string objectName,
            string snapshotId)
        {
            _feedback.ResetText(
                title + "\r\n操作失败；请检查路径、权限和可用空间后重试。",
                title + "；没有自动重试或强制继续。");
            ApplyFeedback(Theme.Bad);
            LogFailure(
                eventName,
                "error",
                ex == null ? "unknown" : ex.GetType().Name,
                objectName,
                snapshotId);
        }

        private void LogFailure(
            string eventName,
            string result,
            string kind,
            string objectName,
            string snapshotId)
        {
            if (_v.Log == null) return;
            if (string.IsNullOrEmpty(snapshotId))
            {
                _v.Log.Write(eventName,
                    "object", objectName ?? string.Empty,
                    "result", result,
                    "kind", kind);
            }
            else
            {
                _v.Log.Write(eventName,
                    "object", objectName ?? string.Empty,
                    "snapshotId", snapshotId,
                    "result", result,
                    "kind", kind);
            }
        }

        private void Log(string eventName, params string[] keyValues)
        {
            if (_v.Log != null) _v.Log.Write(eventName, keyValues);
        }

        private static FlowLayoutPanel Row()
        {
            return new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 3, 0, 3)
            };
        }

        private static Label InlineLabel(string text)
        {
            return new Label
            {
                Text = text,
                Font = Theme.Body,
                ForeColor = Theme.TextSub,
                AutoSize = true,
                Margin = new Padding(0, 5, 6, 0)
            };
        }

        private static Control Card(string title, string[] lines)
        {
            var p = new Panel
            {
                Width = 880,
                Height = 72 + lines.Length * 35,
                BackColor = Theme.Card,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0, 0, 0, 12),
                BorderStyle = BorderStyle.FixedSingle
            };
            var body = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Width = 840
            };
            body.Controls.Add(new Label
            {
                Text = title,
                Font = Theme.H2,
                ForeColor = Theme.Text,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            });
            foreach (var line in lines)
            {
                body.Controls.Add(new Label
                {
                    Text = "· " + line,
                    Font = Theme.Body,
                    ForeColor = Theme.TextSub,
                    AutoSize = true,
                    MaximumSize = new Size(840, 0),
                    Margin = new Padding(0, 0, 0, 4)
                });
            }
            p.Controls.Add(body);
            return p;
        }
    }
}
