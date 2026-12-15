namespace SteamToolbox.UI.Pages
{
    /// <summary>
    /// 备份页结果区的纯状态：只决定旧校验结果何时失效，不读写目录、不包含路径。
    /// 页面把 SelectedIndexChanged 的程序性选择标成 programmatic，避免成功结果被覆盖。
    /// </summary>
    public sealed class BackupPageFeedback
    {
        public string ResultText { get; private set; }
        public string StatusText { get; private set; }
        public bool IsVerified { get; private set; }

        public bool ShouldResetForSelection(bool busy, bool programmatic)
        {
            return !busy && !programmatic;
        }

        public void ResetText(string resultText, string statusText)
        {
            IsVerified = false;
            ResultText = resultText ?? string.Empty;
            StatusText = statusText ?? string.Empty;
        }

        public void ResetForSelection(string snapshotId)
        {
            IsVerified = false;
            if (string.IsNullOrEmpty(snapshotId))
            {
                ResultText = "对象已切换；请先刷新快照列表，再选择要校验的备份。";
                StatusText = "等待手动操作；旧校验结果已清除。";
            }
            else
            {
                ResultText = "已选择快照：" + snapshotId + "；尚未校验当前选择。";
                StatusText = "等待手动校验；旧校验结果已清除。";
            }
        }

        public void ResetForOperation(string statusText)
        {
            IsVerified = false;
            ResultText = "操作进行中；尚未校验当前选择。";
            StatusText = statusText ?? "操作进行中。";
        }

        public void MarkVerified(string resultText, string statusText)
        {
            IsVerified = true;
            ResultText = resultText ?? string.Empty;
            StatusText = statusText ?? string.Empty;
        }
    }
}
