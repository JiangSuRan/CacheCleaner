namespace CacheCleaner.Presentation;

/// <summary>
/// 一行缓存项的可绑定包装（持原始 <see cref="CacheItem"/>）。
/// 只读报告项（<see cref="CacheScanner.CanClean"/> 为 false）的 <see cref="IsChecked"/> 恒为 false。
/// </summary>
public sealed class CleanItemRow : ObservableObject
{
    private ItemOutcome _outcome;
    private string _outcomeText;
    private string _outcomeDetail;
    private bool _isChecked;

    public CleanItemRow(CacheItem item, bool isAutoDiscovered = false)
    {
        Item = item;
        IsAutoDiscovered = isAutoDiscovered;
        _isChecked = item.Checked && CanClean;
        _outcomeText = CanClean ? "待处理" : "只读报告";
        _outcomeDetail = item.SizeIncomplete ? "部分子目录无法读取，当前大小为可读取部分。" : "";
    }

    public CacheItem Item { get; }

    /// <summary>自动发现/项目扫描的行，显示名带「[自动发现]」前缀（与旧界面一致）。</summary>
    public bool IsAutoDiscovered { get; }

    public string Name => Item.Name;
    public string DisplayName => IsAutoDiscovered ? "[自动发现] " + Item.Name : Item.Name;
    public string Category => Item.Category;
    public string Path => Item.Path;
    public string Desc => Item.Desc;
    public RiskLevel Risk => Item.Risk;
    public string RiskText => Risk switch { RiskLevel.Safe => "安全", RiskLevel.Warn => "注意", _ => "危险" };

    public bool IsReadOnly => !CacheScanner.CanClean(Item);
    private bool CanClean => CacheScanner.CanClean(Item);

    public bool NeverAutoCheck => Item.NeverAutoCheck || AppSettings.NeverAutoCheckNames.Contains(Item.Name);

    public long SizeBytes => Item.SizeBytes;
    public bool SizeIncomplete => Item.SizeIncomplete;
    public string SizeText => SizeFormat.Adaptive(Item.SizeBytes, Item.SizeIncomplete);

    /// <summary>守卫进程提示，无守卫时为空串。</summary>
    public string GuardHint => Item.GuardProcesses is { Count: > 0 } guards
        ? "守卫进程：" + string.Join("、", guards) + "（运行中时自动跳过）"
        : "";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (IsReadOnly) value = false;
            if (!SetProperty(ref _isChecked, value)) return;
            Item.Checked = value;
        }
    }

    public ItemOutcome Outcome { get => _outcome; private set => SetProperty(ref _outcome, value); }
    public string OutcomeText { get => _outcomeText; private set => SetProperty(ref _outcomeText, value); }
    public string OutcomeDetail
    {
        get => _outcomeDetail;
        private set
        {
            if (SetProperty(ref _outcomeDetail, value)) OnPropertyChanged(nameof(HasOutcomeDetail));
        }
    }
    public bool HasOutcomeDetail => !string.IsNullOrEmpty(_outcomeDetail);

    /// <summary>尚未产生结果（新行或被中断）。</summary>
    public bool IsPending => Outcome == ItemOutcome.None;

    /// <summary>已成功收尾（清理完成/已跳过/已安排重启删除），再次清理时不再重复处理。</summary>
    public bool IsSettled => Outcome is ItemOutcome.Cleaned or ItemOutcome.Executed or ItemOutcome.Skipped or ItemOutcome.RebootPending;

    /// <summary>把一次清理结果映射为 <see cref="Outcome"/> 与中文说明。</summary>
    public void ApplyResult(CleanResult result, bool isPreview)
    {
        ItemOutcome outcome;
        string text;
        if (isPreview)
        {
            outcome = ItemOutcome.Cleaned;
            text = "预览完成";
        }
        else if (result.ExecutedCount > 0 && result.TotalFailures == 0)
        {
            outcome = ItemOutcome.Executed;
            text = "已执行";
        }
        else if (result.SkippedCount > 0)
        {
            outcome = ItemOutcome.Skipped;
            text = "已跳过";
        }
        else if (result.TotalFailures > 0)
        {
            if (result.FreedBytes > 0 || result.DeletedCount > 0)
            {
                outcome = ItemOutcome.Partial;
                text = "部分清理";
            }
            else if (result.LockedCount > 0)
            {
                outcome = ItemOutcome.Locked;
                text = "被占用";
            }
            else if (result.PermissionDeniedCount > 0)
            {
                outcome = ItemOutcome.Denied;
                text = "权限不足";
            }
            else
            {
                outcome = ItemOutcome.Failed;
                text = "清理失败";
            }
        }
        else if (result.PendingRebootCount > 0)
        {
            outcome = ItemOutcome.RebootPending;
            text = "等待重启";
        }
        else if (Item.SizeBytes > 0)
        {
            outcome = ItemOutcome.Cleaned;
            text = "仍有保留项";
        }
        else
        {
            outcome = ItemOutcome.Cleaned;
            text = "已清理";
        }

        Outcome = outcome;
        OutcomeText = text;
        OutcomeDetail = !string.IsNullOrWhiteSpace(result.Detail) ? result.Detail : Describe(result);

        if (!isPreview)
        {
            // 引擎在清理后会把实测残留写回 Item.SizeBytes，行显示随之刷新
            OnPropertyChanged(nameof(SizeBytes));
            OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>引擎没给说明时，用结构化计数自己写一句。</summary>
    private string Describe(CleanResult result)
    {
        if (result.TotalFailures > 0)
        {
            string counts = $"占用 {result.LockedCount}，权限 {result.PermissionDeniedCount}，失败 {result.OtherFailureCount}，待重启 {result.PendingRebootCount}";
            return result.RebootScheduleFailedCount > 0
                ? $"{counts}；其中 {result.RebootScheduleFailedCount} 个登记重启后删除被拒（需要管理员权限）"
                : counts;
        }
        if (result.PendingRebootCount > 0)
            return $"已登记 {result.PendingRebootCount} 个文件在重启后删除";

        var kept = new List<string>(4);
        if (result.ReadOnlyDeletedCount > 0) kept.Add($"已处理只读文件 {result.ReadOnlyDeletedCount} 个");
        if (result.ProtectedKeptCount > 0) kept.Add($"保留受保护内容 {result.ProtectedKeptCount} 处");
        if (result.LinkedKeptCount > 0) kept.Add($"保留目录链接 {result.LinkedKeptCount} 个");
        if (SizeIncomplete) kept.Add("部分子目录无法读取");
        if (kept.Count == 0 && Item.SizeBytes > 0) kept.Add("剩余为保留期内或受保护的内容");
        return string.Join("；", kept);
    }

    /// <summary>清理中断时与旧界面一致地标记「已中断」（仅限开始处理但未拿到结果的行，Outcome 保持 None 以便重试）。</summary>
    internal void MarkInterrupted()
    {
        Outcome = ItemOutcome.None;
        OutcomeText = "已中断";
        OutcomeDetail = "";
    }

    /// <summary>开始处理时置为「处理中/预览中」（仅文案，不改变 Outcome 的 None 语义）。</summary>
    internal void MarkProcessing(bool isPreview)
    {
        OutcomeText = isPreview ? "预览中" : "处理中";
        OutcomeDetail = "";
    }
}
