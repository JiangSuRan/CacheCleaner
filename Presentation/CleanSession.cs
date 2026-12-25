using System.Diagnostics;
using System.Windows.Input;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Presentation;

/// <summary>
/// 扫描/选择/清理会话的非视觉模型：把旧 MainForm 的状态机抽成可绑定、可测试的形态。
/// 引擎调用全部走后台线程；属性与集合变更通过构造时捕获的 <see cref="SynchronizationContext"/> 回到界面线程。
/// 与用户的交互（确认清理、处理守卫进程、占用解锁）通过可注入异步回调完成，null 时取安全默认。
/// </summary>
public sealed class CleanSession : ObservableObject, IDisposable, IPageGuard
{
    private readonly SynchronizationContext? _sync;
    private CancellationTokenSource? _cts;
    private readonly Stopwatch _stopwatch = new();
    private readonly object _startedGate = new();
    private readonly HashSet<CleanItemRow> _startedRows = [];

    public CleanSession()
    {
        _sync = SynchronizationContext.Current;
        _rows = [];
        _groups = [];
        _previewMode = AppSettings.PreviewMode;
        RefreshDriveSpace();
    }

    private readonly RangeObservableCollection<CleanItemRow> _rows;
    private readonly RangeObservableCollection<CategoryGroup> _groups;

    // ---------- 状态 ----------

    private SessionPhase _phase = SessionPhase.Idle;

    public SessionPhase Phase
    {
        get => _phase;
        private set
        {
            if (!SetProperty(ref _phase, value)) return;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(ReclaimText));
            RefreshCommandStates();
        }
    }

    public bool IsBusy => _phase is SessionPhase.Scanning or SessionPhase.Cleaning;

    private bool _isCancelled;
    /// <summary>最近一次扫描/清理被用户取消。新操作开始时复位。</summary>
    public bool IsCancelled
    {
        get => _isCancelled;
        private set => SetProperty(ref _isCancelled, value);
    }

    private string? _lastError;
    /// <summary>最近一次扫描/清理的异常信息（取消不算错误）。</summary>
    public string? LastError
    {
        get => _lastError;
        private set => SetProperty(ref _lastError, value);
    }

    private string _statusText = "就绪";
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    private string _statusDetail = "";
    public string StatusDetail { get => _statusDetail; private set => SetProperty(ref _statusDetail, value); }

    private string? _currentTarget;
    /// <summary>正在扫描/处理的条目名。</summary>
    public string? CurrentTarget { get => _currentTarget; private set => SetProperty(ref _currentTarget, value); }

    private string _stageText = "";
    /// <summary>阶段说明（扫描中 / 自动发现 / 关闭占用程序 等）。</summary>
    public string StageText { get => _stageText; private set => SetProperty(ref _stageText, value); }

    private string _progressText = "";
    /// <summary>计数文本，如「3 / 120」（对应旧界面 lblCount）。</summary>
    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }

    private double? _scanProgress;
    /// <summary>0–1 进度；null 表示不确定进度（自动发现阶段/清理开始前）。扫描与清理共用。</summary>
    public double? ScanProgress
    {
        get => _scanProgress;
        private set => SetProperty(ref _scanProgress, value);
    }

    // ---------- 数据 ----------

    /// <summary>全部行（按大小降序）。</summary>
    public RangeObservableCollection<CleanItemRow> Rows => _rows;

    /// <summary>筛选后的可见分组。</summary>
    public RangeObservableCollection<CategoryGroup> Groups => _groups;

    // ---------- 统计 ----------

    private int _totalCount;
    public int TotalCount { get => _totalCount; private set => SetProperty(ref _totalCount, value); }

    private int _cleanableCount;
    public int CleanableCount { get => _cleanableCount; private set => SetProperty(ref _cleanableCount, value); }

    private long _foundBytes;
    public long FoundBytes { get => _foundBytes; private set => SetProperty(ref _foundBytes, value); }

    private int _selectedCount;
    public int SelectedCount { get => _selectedCount; private set => SetProperty(ref _selectedCount, value); }

    private long _selectedBytes;
    public long SelectedBytes { get => _selectedBytes; private set => SetProperty(ref _selectedBytes, value); }

    private int _selectedWarnCount;
    public int SelectedWarnCount { get => _selectedWarnCount; private set => SetProperty(ref _selectedWarnCount, value); }

    private int _selectedDangerCount;
    public int SelectedDangerCount { get => _selectedDangerCount; private set => SetProperty(ref _selectedDangerCount, value); }

    private int _hiddenCount;
    /// <summary>被当前筛选隐藏的行数。</summary>
    public int HiddenCount { get => _hiddenCount; private set => SetProperty(ref _hiddenCount, value); }

    private long _cleanableBytes;
    /// <summary>可清理项的合计字节（旧界面「可处理占用/剩余占用」）。</summary>
    public long CleanableBytes { get => _cleanableBytes; private set => SetProperty(ref _cleanableBytes, value); }

    public string SelectedText => $"已选择 {SizeFormat.Adaptive(SelectedBytes)}";

    public string ReclaimText => _phase is SessionPhase.Cleaning or SessionPhase.Completed
        ? $"剩余占用 {SizeFormat.Adaptive(CleanableBytes)}"
        : $"可处理占用 {SizeFormat.Adaptive(CleanableBytes)}";

    public string FoundText => _rows.Count == 0
        ? ""
        : _hiddenCount == 0 ? $"已发现 {_rows.Count} 项" : $"显示 {_rows.Count - _hiddenCount} / {_rows.Count} 项";

    private bool _previewMode;
    /// <summary>预览模式：只统计不删除；清理时临时置引擎 DryRun，结束后复位 false。</summary>
    public bool PreviewMode
    {
        get => _previewMode;
        set
        {
            if (!SetProperty(ref _previewMode, value)) return;
            AppSettings.PreviewMode = value;
        }
    }

    private bool _showReadOnlyAndEmpty;
    /// <summary>是否显示只读报告项与 0 字节项；默认 false（隐藏），变更立即重新分组。</summary>
    public bool ShowReadOnlyAndEmpty
    {
        get => _showReadOnlyAndEmpty;
        set { if (SetProperty(ref _showReadOnlyAndEmpty, value)) ApplyFilter(); }
    }

    private readonly ItemFilter _filter = new();
    /// <summary>筛选条件；修改后调用 <see cref="ApplyFilter"/> 重新生成 <see cref="Groups"/>。</summary>
    public ItemFilter Filter => _filter;

    private SmartPlan? _plan;
    /// <summary>分级建议（按全部可清理行统计，NeverAutoCheck 项不计入）。</summary>
    public SmartPlan? Plan
    {
        get => _plan;
        private set => SetProperty(ref _plan, value);
    }

    private CleanSummary? _lastSummary;
    /// <summary>最近一次清理/预览的汇总（含取消与预览标记）。</summary>
    public CleanSummary? LastSummary
    {
        get => _lastSummary;
        private set => SetProperty(ref _lastSummary, value);
    }

    private DriveSnapshot? _drive;
    /// <summary>系统盘占用快照（刷新于扫描/清理前后）。</summary>
    public DriveSnapshot? Drive
    {
        get => _drive;
        private set => SetProperty(ref _drive, value);
    }

    // ---------- 交互回调 ----------

    /// <summary>清理前确认（选中项含注意/高风险时必经）。null 默认继续。</summary>
    public Func<IReadOnlyList<CleanItemRow>, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>守卫进程冲突（真实清理前检测）。null 默认跳过相关项继续。</summary>
    public Func<IReadOnlyList<BlockedProcessInfo>, Task<UnlockDecision>>? ResolveBlockersAsync { get; set; }

    /// <summary>清理后出现被占用文件。null 默认保留结果不重试。
    /// 引擎的 LockingProcessInfo 是 internal 类型，故本回调只能声明为 internal（界面层同程序集可设置）。</summary>
    internal Func<IReadOnlyList<LockingProcessInfo>, IReadOnlyList<string>, Task<UnlockDecision>>? ResolveLocksAsync { get; set; }

    // ---------- 命令 ----------

    private AsyncRelayCommand? _scanCommand;
    public ICommand ScanCommand => _scanCommand ??= new AsyncRelayCommand(
        ct => ScanAsync(ct), () => !IsBusy);

    private AsyncRelayCommand? _cleanCommand;
    public ICommand CleanCommand => _cleanCommand ??= new AsyncRelayCommand(
        ct => CleanAsync(ct), () => !IsBusy && SelectedCount > 0);

    private AsyncRelayCommand? _smartCleanCommand;
    public ICommand SmartCleanCommand => _smartCleanCommand ??= new AsyncRelayCommand(
        ct => CleanSmartAsync(ct), () => !IsBusy && (_plan?.SafeCount ?? 0) > 0);

    private AsyncRelayCommand? _cancelCommand;
    public ICommand CancelCommand => _cancelCommand ??= new AsyncRelayCommand(
        _ => { Cancel(); return Task.CompletedTask; }, () => IsBusy);

    private void RefreshCommandStates()
    {
        _scanCommand?.RaiseCanExecuteChanged();
        _cleanCommand?.RaiseCanExecuteChanged();
        _smartCleanCommand?.RaiseCanExecuteChanged();
        _cancelCommand?.RaiseCanExecuteChanged();
    }

    // ---------- 勾选 ----------

    /// <summary>勾选/取消单行；只读项强制 false。</summary>
    public void SetChecked(CleanItemRow row, bool check) => row.IsChecked = check;

    /// <summary>全选/全不选：仅可见行；只读项与 NeverAutoCheck 项不会被勾选。</summary>
    public void SelectAll(bool check)
    {
        foreach (var row in VisibleRows())
        {
            if (check && (row.IsReadOnly || row.NeverAutoCheck)) continue;
            row.IsChecked = check;
        }
        RecomputeAggregates();
    }

    /// <summary>仅选某一档（对应旧界面「仅选安全项」）：可见行中该档可清理项勾选，其余取消。</summary>
    public void SelectTier(SmartTier tier)
    {
        ApplyTier(tier, visibleOnly: true);
        RecomputeAggregates();
    }

    private void ApplyTier(SmartTier tier, bool visibleOnly)
    {
        var risk = tier switch
        {
            SmartTier.Safe => RiskLevel.Safe,
            SmartTier.Review => RiskLevel.Warn,
            _ => RiskLevel.Danger
        };
        foreach (var row in visibleOnly ? VisibleRows() : _rows)
        {
            bool check = row.Risk == risk && !row.IsReadOnly && !row.NeverAutoCheck;
            row.IsChecked = check;
        }
    }

    public void SetGroupChecked(CategoryGroup group, bool check) => group.SetChecked(check);

    public void ToggleGroup(CategoryGroup group) => group.Toggle();

    // ---------- 操作 ----------

    /// <summary>全量扫描：先扫已知规则，再自动发现，两阶段衔接与旧界面一致。</summary>
    public async Task ScanAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        ResetForNewOperation();
        var linked = BeginOperation(cancellationToken, "扫描中");
        try
        {
            var token = linked.Token;
            _stopwatch.Restart();

            var knownProgress = new CallbackProgress<(int current, int total, string name)>(p => Post(() =>
            {
                if (_phase != SessionPhase.Scanning) return;
                ScanProgress = p.total <= 0 ? null : Math.Min(1d, (double)p.current / p.total);
                ProgressText = $"{p.current} / {p.total}";
                StatusDetail = $"正在检查 {p.name}";
                CurrentTarget = p.name;
            }));

            var scanHook = ScanHook;
            // 规则量完一条就上屏一条，不等整轮结束（测试替身仍走一次性加入）
            var itemArrived = new CallbackProgress<CacheItem>(item => Post(() =>
            {
                if (_phase != SessionPhase.Scanning) return;
                AddScanRows([item], isKnown: true);
            }));
            var knownItems = await Task.Run(
                () => scanHook is not null
                    ? scanHook(knownProgress, token)
                    : CacheScanner.ScanAll(knownProgress, token, itemArrived), token);

            // 浏览器/Electron/WebStorage 等子扫描器直接往列表里加条目，不经逐条回调；
            // 这里把还没上屏的条目补上（按名称+路径去重），否则它们只进日志、不进列表与方案统计
            var shown = new HashSet<string>(_rows.Select(r => r.Item.Name + "\u001f" + r.Item.Path), StringComparer.Ordinal);
            var missing = knownItems.Where(i => i.Exists && shown.Add(i.Name + "\u001f" + i.Path)).ToList();
            if (missing.Count > 0) AddScanRows(missing, isKnown: true);
            var autoItems = new List<CacheItem>();
            if (scanHook is null)
            {
                StatusDetail = "自动发现更多缓存目录";
                ScanProgress = null;
                ProgressText = "";

                var autoProgress = new CallbackProgress<(int dirsScanned, string currentPath)>(p => Post(() =>
                {
                    if (_phase != SessionPhase.Scanning) return;
                    ScanProgress = null;
                    StatusDetail = $"自动发现缓存目录（已检查 {p.dirsScanned} 个目录）";
                }));

                autoItems = await Task.Run(() => CacheScanner.ScanAutoDiscovered(knownItems, autoProgress, token), token);
                AddScanRows(autoItems, isKnown: false);
            }

            CleanLog.LogScan(knownItems.Concat(autoItems).ToList());
            SortRowsBySize();

            RefreshDriveSpace();
            FinishOperation(SessionPhase.Results, "扫描完成", $"发现 {_rows.Count} 项（耗时 {_stopwatch.Elapsed.TotalSeconds:F1}s）");
        }
        catch (OperationCanceledException)
        {
            // 部分结果保留，可继续清理或重扫
            FinishCancelled("已取消扫描", "已停止扫描，已发现的项目保留");
        }
        catch (Exception ex)
        {
            FinishFailed("扫描出错", ex);
        }
        finally
        {
            EndOperation(linked);
        }
    }

    /// <summary>项目目录扫描：结果与已有行按路径去重合并，新行默认不勾选。</summary>
    public async Task ScanProjectAsync(string root, CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        ResetForNewOperation();
        var linked = BeginOperation(cancellationToken, "扫描项目");
        try
        {
            var token = linked.Token;
            StatusDetail = root;
            var items = await Task.Run(() => CacheScanner.ScanProjects(root, token), token);

            var existing = new HashSet<string>(_rows.Select(r => r.Item.Path), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var item in items)
                if (existing.Add(item.Path)) { AttachRow(new CleanItemRow(item, isAutoDiscovered: true)); added++; }

            SortRowsBySize();
            CleanLog.LogScan(items);
            RecomputeAggregates();
            RebuildGroups();
            FinishOperation(SessionPhase.Results, "项目扫描完成", $"新增 {added} 项，请逐项勾选");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled("已取消项目扫描", "已停止扫描");
        }
        catch (Exception ex)
        {
            FinishFailed("项目扫描失败", ex);
        }
        finally
        {
            EndOperation(linked);
        }
    }

    /// <summary>
    /// 并入其它页面送来的待清理条目（如空间分析）：按路径去重，新行默认不勾选，交给用户逐项确认。
    /// 忙碌时不并入并返回 0。返回新增的行数。
    /// </summary>
    public int AddExternal(IEnumerable<CacheItem> items)
    {
        if (IsBusy) return 0;
        var existing = new HashSet<string>(_rows.Select(r => r.Item.Path), StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (var item in items)
        {
            if (!item.Exists || string.IsNullOrEmpty(item.Path) || !existing.Add(item.Path)) continue;
            AttachRow(new CleanItemRow(item, isAutoDiscovered: false) { IsChecked = false });
            added++;
        }
        if (added == 0) return 0;

        SortRowsBySize();
        Plan = BuildPlan();
        if (_phase is SessionPhase.Idle or SessionPhase.Completed)
        {
            bool onlyExternal = _rows.All(r => r.Category == "空间分析");
            FinishOperation(SessionPhase.Results, "有待确认的清理项",
                onlyExternal ? $"空间分析送来 {added} 项，请逐项确认" : $"新增 {added} 项，请确认后再清理");
        }
        else
        {
            RecomputeAggregates();
            RebuildGroups();
            StatusDetail = $"新增 {added} 项，请确认后再清理";
        }
        return added;
    }

    /// <summary>空间分析送来的位置的清理方式；默认移入回收站，避免不可恢复的删除。</summary>
    public static IReadOnlyList<SpaceCleanModeOption> SpaceCleanModes { get; } =
    [
        new(SpaceCleanMode.RecycleBin, "移入回收站", "可从回收站还原；超出回收站剩余容量时拒绝执行"),
        new(SpaceCleanMode.EmptyDirectory, "只清空内容", "保留目录本身，删除其中全部内容，不进回收站"),
        new(SpaceCleanMode.PermanentDelete, "永久删除", "不进回收站，删除后无法恢复")
    ];

    private static AdHocMode ToEngineMode(SpaceCleanMode mode) => mode switch
    {
        SpaceCleanMode.EmptyDirectory => AdHocMode.EmptyDirectory,
        SpaceCleanMode.PermanentDelete => AdHocMode.PermanentDelete,
        _ => AdHocMode.RecycleBin
    };

    private static SpaceCleanMode ToViewMode(AdHocMode mode) => mode switch
    {
        AdHocMode.EmptyDirectory => SpaceCleanMode.EmptyDirectory,
        AdHocMode.PermanentDelete => SpaceCleanMode.PermanentDelete,
        _ => SpaceCleanMode.RecycleBin
    };

    public SpaceCleanMode SpaceCleanMode
    {
        get => ToViewMode(AdHocCleaner.SessionMode);
        set
        {
            var target = ToEngineMode(value);
            if (AdHocCleaner.SessionMode == target) return;
            AdHocCleaner.SessionMode = target;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 清理选中项。返回汇总；无可处理项、确认被拒、守卫进程取消时返回 null。
    /// 已成功收尾（清理完成/已跳过/待重启）的行不会重复处理，取消后再清理只处理未成功的行。
    /// </summary>
    public async Task<CleanSummary?> CleanAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return null;
        var selected = _rows
            .Where(r => r.IsChecked && !r.IsSettled)
            .ToList();
        if (selected.Count == 0)
        {
            StatusDetail = _rows.Any(r => r.IsChecked) ? "勾选项均已处理完成，无需重复清理。" : "请先勾选要清理的项目。";
            return null;
        }

        IsCancelled = false;
        LastError = null;
        bool dryRun = _previewMode;

        // 守卫进程拦截（真实清理时），与旧界面流程一致：取消则放弃，关闭进程后继续
        if (!dryRun)
        {
            var blockers = CacheScanner.DetectBlockingProcessesForItems(selected.Select(r => r.Item));
            if (blockers.Count > 0)
            {
                var infos = MapBlockers(blockers);
                var decision = ResolveBlockersAsync != null
                    ? await ResolveBlockersAsync(infos)
                    : UnlockDecision.SkipLocked;
                if (decision == UnlockDecision.Cancel)
                {
                    StatusDetail = "已取消清理（存在占用程序）";
                    return null;
                }
                if (decision == UnlockDecision.CloseProcesses)
                {
                    var names = infos.Select(b => b.ProcessName).ToList();
                    StatusText = "正在关闭占用程序";
                    StageText = "正在关闭占用程序";
                    StatusDetail = string.Join("、", names);
                    await Task.Run(() => ProcessLockDetector.CloseProcesses(names, forceAfterGraceful: false, waitMs: 3500), cancellationToken);
                }
            }
        }

        // 确认：选中项含注意/高风险时必经；只含安全项直接清（含预览模式，与旧界面一致）
        if (selected.Any(r => r.Risk is RiskLevel.Warn or RiskLevel.Danger) && ConfirmAsync != null)
        {
            bool confirmed = await ConfirmAsync(selected);
            if (!confirmed)
            {
                StatusDetail = "已取消清理（未确认）";
                return null;
            }
        }

        SaveSelection();

        long freeBefore = CacheScanner.GetCFreeBytes();
        CleanLog.LogCleanStart(selected.Count, freeBefore, dryRun);
        CacheScanner.DryRun = dryRun;

        var linked = BeginOperation(cancellationToken, "清理中");
        var total = default(CleanResult);
        var totalGate = new object();
        int completedCount = 0;
        bool summaryLogged = false;
        _stopwatch.Restart();

        var progressReporter = new CallbackProgress<string>(msg => Post(() =>
        {
            if (_phase != SessionPhase.Cleaning) return;
            StatusDetail = $"{msg}（已用 {_stopwatch.Elapsed.TotalSeconds:F0}s）";
        }));

        async Task ProcessOneAsync(CleanItemRow row, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_startedGate) _startedRows.Add(row);
            Post(() =>
            {
                row.MarkProcessing(dryRun);
                CurrentTarget = row.Item.Name;
                StatusDetail = $"正在处理 {row.Item.Name}（已用 {_stopwatch.Elapsed.TotalSeconds:F0}s）";
            });
            CleanLog.LogItemStart(row.Item.Name, row.Item.Path);
            CleanResult itemResult = await Task.Run(() => CleanSingle(row.Item, progressReporter, token), token);

            // 占用文件就地解锁重试（旧界面提示「关闭占用进程后再次清理」）
            if (!dryRun && itemResult.LockedCount > 0
                && itemResult.LockedSamplePaths is { Count: > 0 } lockedPaths && ResolveLocksAsync != null)
            {
                var lockers = ProcessLockDetector.FindLockingProcesses(lockedPaths);
                if (lockers.Count > 0)
                {
                    var decision = await ResolveLocksAsync(lockers, lockedPaths);
                    if (decision == UnlockDecision.Cancel)
                        throw new OperationCanceledException(token);
                    if (decision == UnlockDecision.CloseProcesses)
                    {
                        var names = lockers.Where(l => l.CanCloseSafely).Select(l => l.ProcessName)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (names.Count > 0)
                            await Task.Run(() => ProcessLockDetector.CloseProcesses(names, forceAfterGraceful: false, waitMs: 3500), token);
                        var retry = await Task.Run(() => CleanSingle(row.Item, progressReporter, token), token);
                        CleanLog.LogCleanItem(row.Item.Name, row.Item.Path, retry);
                        lock (totalGate)
                        {
                            total += retry;
                            itemResult += retry;
                        }
                    }
                }
            }

            CleanLog.LogCleanItem(row.Item.Name, row.Item.Path, itemResult);
            long freedSoFar;
            lock (totalGate)
            {
                total += itemResult;
                freedSoFar = total.FreedBytes;
            }
            int doneNow = Interlocked.Increment(ref completedCount);
            Post(() =>
            {
                row.ApplyResult(itemResult, dryRun);
                ScanProgress = Math.Min(1d, (double)doneNow / selected.Count);
                ProgressText = $"{doneNow} / {selected.Count}";
                StatusDetail = $"已完成 {doneNow}/{selected.Count} · 释放 {SizeFormat.Adaptive(freedSoFar)} · 用时 {_stopwatch.Elapsed.TotalSeconds:F1}s";
                RecomputeAggregates();
            });
        }

        try
        {
            var token = linked.Token;
            // 第一批：独立目录/文件缓存，限制 4 并发（与旧界面一致）
            var parallelBatch = selected.Where(r => !RequiresSerialExecution(r.Item)).ToList();
            var serialBatch = selected.Where(r => RequiresSerialExecution(r.Item)).ToList();

            if (parallelBatch.Count > 0)
            {
                using var sem = new SemaphoreSlim(4);
                var tasks = parallelBatch.Select(async row =>
                {
                    await sem.WaitAsync(token);
                    try { await ProcessOneAsync(row, token); }
                    finally { sem.Release(); }
                }).ToList();
                await Task.WhenAll(tasks);
            }

            // 第二批：命令式/服务控制/数据库压缩串行，防止系统服务竞争
            foreach (var row in serialBatch)
                await ProcessOneAsync(row, token);

            long freeAfter = CacheScanner.GetCFreeBytes();
            CleanLog.LogCleanSummary(total, freeBefore, freeAfter);
            summaryLogged = true;
            RefreshDriveSpace();

            var summary = BuildSummary(total, selected, freeBefore, freeAfter, cancelled: false, dryRun);
            string freedStr = SizeFormat.Adaptive(total.FreedBytes);
            string statusText;
            string statusDetail;
            if (dryRun)
            {
                statusText = "预览完成";
                statusDetail = $"将释放 {freedStr}（未实际删除，用时 {_stopwatch.Elapsed.TotalSeconds:F1}s）";
            }
            else
            {
                string failDetail = total.TotalFailures > 0 ? $"（失败 {total.TotalFailures} 个）" : "";
                if (total.PendingRebootCount > 0) failDetail += $"（待重启 {total.PendingRebootCount} 个）";
                statusDetail = $"释放 {freedStr}{failDetail} · 磁盘净增 {SizeFormat.Adaptive(Math.Max(0, freeAfter - freeBefore))} · 用时 {_stopwatch.Elapsed.TotalSeconds:F1}s";
                statusText = total.TotalFailures + total.PendingRebootCount + total.SkippedCount > 0
                    ? "清理结束（有未完成项）" : "清理完成";
            }

            LastSummary = summary;
            FinishOperation(SessionPhase.Completed, statusText, statusDetail);
            return summary;
        }
        catch (OperationCanceledException ex)
        {
            if (ex is CleaningCancelledException partial)
            {
                lock (totalGate) total += partial.Partial;
                foreach (var row in _rows)
                    if (row.IsPending && _startedRows.Contains(row))
                        CleanLog.LogCleanItem(row.Item.Name, row.Item.Path, partial.Partial);
            }
            MarkInterruptedRows();
            RefreshDriveSpace();
            // 取消也算「本轮清理结束」：已完成行的结果保留，汇总带 Cancelled 标记
            LastSummary = BuildSummary(total, selected, freeBefore, CacheScanner.GetCFreeBytes(), cancelled: true, dryRun);
            FinishCancelled("已取消清理", "已停止后续项目");
            Phase = SessionPhase.Completed;
            return LastSummary;
        }
        catch (Exception ex)
        {
            MarkInterruptedRows();
            LastError = ex.Message;
            FinishOperation(SessionPhase.Results, "清理出错", ex.Message);
            return null;
        }
        finally
        {
            if (!summaryLogged)
                CleanLog.LogCleanSummary(total, freeBefore, CacheScanner.GetCFreeBytes());
            CacheScanner.DryRun = false;
            EndOperation(linked);
        }
    }

    /// <summary>一键智能清理：全局只选安全档后清理（只含安全项，不触发确认回调）。</summary>
    public async Task<CleanSummary?> CleanSmartAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return null;
        ApplyTier(SmartTier.Safe, visibleOnly: false);
        RecomputeAggregates();
        return await CleanAsync(cancellationToken);
    }

    /// <summary>取消当前扫描/清理。已完成的行保留结果。</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        IsCancelled = true;
    }

    /// <summary>清空结果回到初始态。</summary>
    public void ClearResults()
    {
        if (IsBusy) return;
        DetachRows();
        _rows.ReplaceAll([]);
        RebuildGroups();
        _isCancelled = false;
        _lastError = null;
        LastSummary = null;
        Plan = null;
        ScanProgress = null;
        ProgressText = "";
        CurrentTarget = null;
        StatusText = "就绪";
        StatusDetail = "";
        StageText = "";
        Phase = SessionPhase.Idle;
        RecomputeAggregates();
    }

    /// <summary>刷新系统盘占用快照。</summary>
    public void RefreshDriveSpace()
    {
        var (totalBytes, freeBytes) = CacheScanner.GetCDriveSpaceInfo();
        Drive = new DriveSnapshot(totalBytes, freeBytes, Math.Max(0, totalBytes - freeBytes),
            totalBytes <= 0 ? 0 : Math.Clamp((double)(totalBytes - freeBytes) / totalBytes, 0, 1),
            DateTime.Now);
    }

    /// <summary>把当前勾选（预览模式）持久化，语义与旧界面一致：NeverAutoCheck 项不入快照。</summary>
    public void SaveSelection()
    {
        var names = _rows
            .Where(r => r.IsChecked && !r.NeverAutoCheck)
            .Select(r => r.Item.Name);
        AppSettings.Save(_previewMode, names);
    }

    // ---------- 测试与集成注入点 ----------

    /// <summary>不扫描直接装行（等价于扫描已知规则阶段的建行与勾选恢复逻辑），测试与设计时数据用。</summary>
    internal void LoadRows(IEnumerable<CacheItem> items)
    {
        if (IsBusy) return;
        IsCancelled = false;
        LastError = null;
        DetachRows();
        _rows.ReplaceAll([]);
        AddScanRows(items.Where(i => i.Exists).ToList(), isKnown: true);
        SortRowsBySize();
        Phase = _rows.Count > 0 ? SessionPhase.Results : SessionPhase.Idle;
        StatusText = _rows.Count > 0 ? "扫描完成" : "就绪";
        StatusDetail = _rows.Count > 0 ? $"发现 {_rows.Count} 项" : "";
        RecomputeAggregates();
        RebuildGroups();
    }

    /// <summary>注入替身清理器；返回 null 则走真实 CacheScanner.CleanItem。</summary>
    internal Func<CacheItem, IProgress<string>?, CancellationToken, CleanResult?>? CleanerHook { get; set; }

    /// <summary>
    /// 注入替身扫描器（签名与 CacheScanner.ScanAll 相同）：设置后 ScanAsync 不调用真实的
    /// ScanAll / ScanAutoDiscovered，只把钩子返回的项当作扫描结果，其余流程不变。
    /// </summary>
    internal Func<IProgress<(int current, int total, string name)>?, CancellationToken, List<CacheItem>>? ScanHook { get; set; }

    // ---------- 内部实现 ----------

    private CancellationTokenSource BeginOperation(CancellationToken external, string stageText)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(external);
        _cts = linked;
        Phase = stageText == "清理中" ? SessionPhase.Cleaning : SessionPhase.Scanning;
        StageText = stageText;
        return linked;
    }

    private void EndOperation(CancellationTokenSource linked)
    {
        if (ReferenceEquals(_cts, linked)) _cts = null;
        linked.Dispose();
        _startedRows.Clear();
        ScanProgress = null;
        ProgressText = "";
        CurrentTarget = null;
        RecomputeAggregates();
    }

    private void ResetForNewOperation()
    {
        IsCancelled = false;
        LastError = null;
        LastSummary = null;
        StatusDetail = "";
        ProgressText = "";
        ScanProgress = null;
        DetachRows();
        _rows.ReplaceAll([]);
        RebuildGroups();
        // 与旧界面一致：扫描前重置筛选
        _filter.Risk = RiskFilter.All;
        _filter.Search = null;
    }

    private void FinishOperation(SessionPhase phase, string statusText, string statusDetail)
    {
        Phase = phase;
        StatusText = statusText;
        StatusDetail = statusDetail;
        RecomputeAggregates();
        RebuildGroups();
    }

    private void FinishCancelled(string statusText, string statusDetail)
    {
        IsCancelled = true;
        Phase = _rows.Count > 0 ? SessionPhase.Results : SessionPhase.Idle;
        StatusText = statusText;
        StatusDetail = statusDetail;
        RecomputeAggregates();
        RebuildGroups();
    }

    private void FinishFailed(string statusText, Exception ex)
    {
        LastError = ex.Message;
        Phase = _rows.Count > 0 ? SessionPhase.Results : SessionPhase.Idle;
        StatusText = statusText;
        StatusDetail = ex.Message;
        RecomputeAggregates();
        RebuildGroups();
    }

    /// <summary>扫描建行：已存在条目才建行；已知行按快照/安全档恢复勾选（与旧界面一致）。</summary>
    private void AddScanRows(IReadOnlyList<CacheItem> items, bool isKnown)
    {
        foreach (var item in items)
        {
            if (!item.Exists) continue;
            var row = new CleanItemRow(item, isAutoDiscovered: !isKnown);
            if (isKnown)
            {
                row.IsChecked = !row.NeverAutoCheck
                    && (AppSettings.HasCheckedSnapshot
                        ? AppSettings.CheckedNames.Contains(item.Name)
                        : item.Risk == RiskLevel.Safe);
            }
            AttachRow(row);
        }
        RecomputeAggregates();
        RebuildGroups();
        Plan = BuildPlan();
    }

    private void AttachRow(CleanItemRow row)
    {
        _rows.Add(row);
        row.PropertyChanged += OnRowPropertyChanged;
    }

    private void DetachRows()
    {
        foreach (var row in _rows) row.PropertyChanged -= OnRowPropertyChanged;
    }

    private void SortRowsBySize()
    {
        DetachRows();
        _rows.ReplaceAll(_rows.OrderByDescending(r => r.SizeBytes));
        foreach (var row in _rows) row.PropertyChanged += OnRowPropertyChanged;
    }

    private void OnRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(CleanItemRow.IsChecked) or nameof(CleanItemRow.SizeBytes))) return;
        Post(RecomputeAggregates);
    }

    private CleanResult CleanSingle(CacheItem item, IProgress<string>? progress, CancellationToken token)
    {
        var hook = CleanerHook;
        if (hook != null)
        {
            var result = hook(item, progress, token);
            return result ?? default;
        }
        return CacheScanner.CleanItem(item, progress, token);
    }

    private void MarkInterruptedRows()
    {
        List<CleanItemRow> pending;
        lock (_startedGate) pending = _startedRows.Where(r => r.IsPending).ToList();
        foreach (var row in pending) Post(() => row.MarkInterrupted());
    }

    private CleanSummary BuildSummary(CleanResult total, IReadOnlyList<CleanItemRow> processed, long freeBefore, long freeAfter, bool cancelled, bool dryRun)
    {
        int cleaned = 0, partial = 0, locked = 0, reboot = 0, failed = 0, skipped = 0;
        foreach (var row in processed)
        {
            switch (row.Outcome)
            {
                case ItemOutcome.Cleaned or ItemOutcome.Executed: cleaned++; break;
                case ItemOutcome.Partial: partial++; break;
                case ItemOutcome.Locked: locked++; break;
                case ItemOutcome.RebootPending: reboot++; break;
                case ItemOutcome.Denied or ItemOutcome.Failed: failed++; break;
                case ItemOutcome.Skipped: skipped++; break;
            }
        }

        return new CleanSummary(total.FreedBytes, cleaned, partial, locked, reboot, failed, skipped,
            processed.Count, cancelled, dryRun, freeBefore, freeAfter, _stopwatch.Elapsed,
            total.ExecutedCount, total.RebootScheduleFailedCount, total.FailureGroups, total.LockedPaths);
    }

    private List<BlockedProcessInfo> MapBlockers(List<(string ProcessName, List<CacheItem> BlockedItems)> blockers)
    {
        var byItem = new Dictionary<CacheItem, CleanItemRow>();
        foreach (var row in _rows) byItem.TryAdd(row.Item, row);
        return blockers
            .Select(b => new BlockedProcessInfo(
                b.ProcessName,
                b.BlockedItems.Where(byItem.ContainsKey).Select(i => byItem[i]).ToList()))
            .ToList();
    }

    private SmartPlan BuildPlan()
    {
        int safeCount = 0, reviewCount = 0, expertCount = 0;
        long safeBytes = 0, reviewBytes = 0, expertBytes = 0;
        foreach (var row in _rows)
        {
            if (row.IsReadOnly || row.NeverAutoCheck) continue;
            switch (row.Risk)
            {
                case RiskLevel.Safe:
                    safeCount++; safeBytes += row.SizeBytes; break;
                case RiskLevel.Warn:
                    reviewCount++; reviewBytes += row.SizeBytes; break;
                default:
                    expertCount++; expertBytes += row.SizeBytes; break;
            }
        }
        return new SmartPlan(safeCount, safeBytes, reviewCount, reviewBytes, expertCount, expertBytes);
    }

    private void RecomputeAggregates()
    {
        long found = 0, selected = 0, cleanable = 0;
        int selectedCount = 0, warn = 0, danger = 0, cleanableCount = 0;
        foreach (var row in _rows)
        {
            found += row.SizeBytes;
            if (!row.IsReadOnly)
            {
                cleanableCount++;
                cleanable += row.SizeBytes;
            }
            if (row.IsChecked)
            {
                selectedCount++;
                selected += row.SizeBytes;
                if (row.Risk == RiskLevel.Warn) warn++;
                else if (row.Risk == RiskLevel.Danger) danger++;
            }
        }

        TotalCount = _rows.Count;
        CleanableCount = cleanableCount;
        FoundBytes = found;
        SelectedCount = selectedCount;
        SelectedBytes = selected;
        SelectedWarnCount = warn;
        SelectedDangerCount = danger;
        CleanableBytes = cleanable;
        OnPropertyChanged(nameof(ReclaimText));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(FoundText));
        OnPropertyChanged(nameof(HiddenCount));
        RefreshCommandStates();
    }

    // ---------- 筛选与分组 ----------

    /// <summary>按当前筛选重建可见分组。</summary>
    public void ApplyFilter() => RebuildGroups();

    private static readonly string[] CategoryOrder =
    [
        "系统与驱动", "浏览器", "开发与AI", "常用软件", "项目构建", "SQLite 优化", "Winapp2 社区", "自动发现", "空间分析", "只读报告"
    ];

    private bool IsVisible(CleanItemRow row)
    {
        if (!_showReadOnlyAndEmpty && (row.IsReadOnly || row.SizeBytes == 0)) return false;
        // RiskFilter 与 RiskLevel 的数值错位（All=0），必须显式映射，不能直接转 int 比较
        if (MapRisk(_filter.Risk, out var expected) && row.Risk != expected) return false;
        var search = _filter.Search;
        if (!string.IsNullOrWhiteSpace(search))
        {
            return row.Item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Item.Path.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Item.Desc.Contains(search, StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    private static bool MapRisk(RiskFilter filter, out RiskLevel risk)
    {
        switch (filter)
        {
            case RiskFilter.Safe: risk = RiskLevel.Safe; return true;
            case RiskFilter.Warn: risk = RiskLevel.Warn; return true;
            case RiskFilter.Danger: risk = RiskLevel.Danger; return true;
            default: risk = default; return false;
        }
    }

    /// <summary>当前筛选下的可见行。</summary>
    public IReadOnlyList<CleanItemRow> VisibleRows() => _rows.Where(IsVisible).ToList();

    private void RebuildGroups()
    {
        foreach (var group in _groups) group.Detach();
        var visible = VisibleRows();
        var grouped = visible
            .GroupBy(r => string.IsNullOrEmpty(r.Category) ? "其他" : r.Category, StringComparer.Ordinal)
            .OrderBy(g =>
            {
                int idx = Array.FindIndex(CategoryOrder, c => c.Equals(g.Key, StringComparison.Ordinal));
                return idx >= 0 ? idx : CategoryOrder.Length;
            })
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new CategoryGroup(g.Key, g.ToList()))
            .ToList();
        _groups.ReplaceAll(grouped);

        HiddenCount = _rows.Count - visible.Count;
    }

    /// <summary>命令式/服务控制类项目必须串行执行（与旧界面判定一致）。</summary>
    private static bool RequiresSerialExecution(CacheItem item)
    {
        if (item.SqliteTarget != null || item.Winapp2 != null) return true;
        if (item.RuleCleanMode == "command") return true;
        var rule = CleaningRules.Find(item.Name);
        if (rule?.Clean == "command" || rule?.Kind == "special") return true;
        return item.Name is "Windows 更新下载缓存" or "Delivery Optimization 缓存"
            or "Windows 组件存储 (WinSxS)" or "回收站" or "DNS 解析缓存"
            or "系统还原点（卷影副本）" or "Windows 升级残留" or "遗留性能追踪会话"
            or "Docker 未使用数据" or "WSL/Docker 虚拟磁盘" or "散落临时文件"
            || item.Name.StartsWith("UWP ", StringComparison.Ordinal);
    }

    /// <summary>引擎回调可能来自后台线程；有同步上下文时切换回去，没有则直接执行。</summary>
    private void Post(Action action)
    {
        var ctx = _sync;
        if (ctx is null) action();
        else ctx.Post(_ => action(), null);
    }

    string? IPageGuard.LeaveBlockedReason => IsBusy
        ? (Phase == SessionPhase.Scanning ? "扫描进行中，可取消后再离开本页" : "清理进行中，可取消后再离开本页")
        : null;

    Task<bool> IPageGuard.ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        DetachRows();
        foreach (var group in _groups) group.Detach();
    }

    /// <summary>引擎进度回调转发到会话线程的小适配器。</summary>
    private sealed class CallbackProgress<T>(Action<T> handler) : IProgress<T>
    {
        void IProgress<T>.Report(T value) => handler(value);
    }
}
