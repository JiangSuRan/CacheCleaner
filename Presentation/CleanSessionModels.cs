namespace CacheCleaner.Presentation;

/// <summary>清理会话五阶段；取消/失败不单独设态，用 <see cref="CleanSession.IsCancelled"/>/<see cref="CleanSession.LastError"/> 标记。</summary>
public enum SessionPhase
{
    /// <summary>初始/扫描失败后/清空结果后，可重新扫描。</summary>
    Idle,
    /// <summary>扫描（全量或项目）进行中。</summary>
    Scanning,
    /// <summary>有可操作结果（含扫描取消后的部分结果）。</summary>
    Results,
    /// <summary>清理进行中。</summary>
    Cleaning,
    /// <summary>清理/预览结束（含清理被取消）。</summary>
    Completed
}

/// <summary>单行处理结果分类（对应旧界面「处理结果」列的文字）。</summary>
public enum ItemOutcome
{
    /// <summary>尚未处理（含清理中断的行）。</summary>
    None,
    /// <summary>已清理或预览完成。</summary>
    Cleaned,
    /// <summary>命令式条目已执行（官方维护命令跑过，不等于删除了文件）。</summary>
    Executed,
    /// <summary>部分清理（释放了一部分，但有失败/待重启）。</summary>
    Partial,
    /// <summary>被占用，未清理。</summary>
    Locked,
    /// <summary>已安排重启后删除。</summary>
    RebootPending,
    /// <summary>权限不足。</summary>
    Denied,
    /// <summary>其它失败。</summary>
    Failed,
    /// <summary>整项跳过（守卫进程运行中/只读保护等）。</summary>
    Skipped
}

/// <summary>智能分档：安全 / 需注意 / 高风险。</summary>
public enum SmartTier
{
    Safe,
    Review,
    Expert
}

/// <summary>风险筛选。</summary>
public enum RiskFilter
{
    All,
    Safe,
    Warn,
    Danger
}

/// <summary>占用/守卫冲突时的用户决定。</summary>
public enum UnlockDecision
{
    /// <summary>取消本次操作。</summary>
    Cancel,
    /// <summary>跳过相关项继续。</summary>
    SkipLocked,
    /// <summary>先关闭相关进程，再继续（或对已锁行重试一次）。</summary>
    CloseProcesses
}

/// <summary>一次清理（含预览）的汇总。各项 Count 为「行数」口径，FreedBytes 为文件字节累计。</summary>
public sealed record CleanSummary(
    long FreedBytes,
    int CleanedCount,
    int PartialCount,
    int LockedCount,
    int RebootPendingCount,
    int FailedCount,
    int SkippedCount,
    int TotalCount,
    bool Cancelled,
    bool IsPreview,
    long FreeBytesBefore,
    long FreeBytesAfter,
    TimeSpan Elapsed,
    int ExecutedCount = 0,
    int RebootScheduleFailedCount = 0,
    IReadOnlyList<FailureGroup>? FailureGroups = null,
    IReadOnlyList<string>? LockedPaths = null)
{
    /// <summary>文件统计回收较多但磁盘净增有限（≥500MB 且净增不足一半）时提示增长诊断。</summary>
    public bool SuggestGrowthDiagnosis =>
        !IsPreview && FreedBytes >= 500L * 1024 * 1024 && FreeBytesAfter - FreeBytesBefore < FreedBytes / 2;

    /// <summary>有失败但拿不到逐条明细时，按目录分组的原因汇总（权限或系统保护 / 被占用 / 其它）。</summary>
    public IReadOnlyList<FailureGroup> Groups => FailureGroups ?? [];

    /// <summary>仍被占用、未能安排重启后删除的文件（引擎已去重并封顶 2000 条）。</summary>
    public IReadOnlyList<string> StillLockedPaths => LockedPaths ?? [];
}

/// <summary>空间分析送来的位置用什么方式清理；会话级设置，对这些条目统一生效。</summary>
public enum SpaceCleanMode
{
    RecycleBin,
    EmptyDirectory,
    PermanentDelete
}

public sealed record SpaceCleanModeOption(SpaceCleanMode Mode, string Label, string Hint);

/// <summary>智能清理分档统计：项数与字节。</summary>
public sealed record SmartPlan(
    int SafeCount,
    long SafeBytes,
    int ReviewCount,
    long ReviewBytes,
    int ExpertCount,
    long ExpertBytes);

/// <summary>系统盘占用快照。</summary>
public sealed record DriveSnapshot(
    long TotalBytes,
    long FreeBytes,
    long UsedBytes,
    double UsedRatio,
    DateTime CapturedAt);

/// <summary>守卫进程冲突分组：一个正在运行的进程与其阻塞的行。</summary>
public sealed record BlockedProcessInfo(string ProcessName, IReadOnlyList<CleanItemRow> BlockedRows);

/// <summary>筛选条件：风险档 + 搜索关键字。</summary>
public sealed class ItemFilter
{
    public RiskFilter Risk { get; set; } = RiskFilter.All;

    /// <summary>匹配名称/路径/说明（不区分大小写的包含）。</summary>
    public string? Search { get; set; }
}
