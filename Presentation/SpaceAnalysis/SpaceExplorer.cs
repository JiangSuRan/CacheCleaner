using System.Diagnostics;
using System.Windows.Input;

namespace CacheCleaner.Presentation.SpaceAnalysis;

/// <summary>面包屑栈上的一级：显示名与完整路径。</summary>
internal sealed record BreadcrumbItem(string Name, string Path);

/// <summary>转清理被拒绝的位置与中文原因。</summary>
internal sealed record RejectedPath(string Path, string Reason);

/// <summary>
/// 占用树里的一行：当前目录的直接子目录或直接文件。
/// 体积只给字节；陈旧度建行时算好；规则覆盖摘要延迟计算（大目录的 HasProtectedDescendant 较慢）。
/// </summary>
internal sealed class SpaceEntryRow : ObservableObject
{
    private string _coverageSummary = "";
    private bool _coverageLoaded;

    internal SpaceEntryRow(DiskUsageEntry entry, long parentBytes, bool noKnownRules, string? nameOverride = null)
    {
        Entry = entry;
        Path = entry.Path;
        Name = nameOverride ?? DisplayName(entry.Path);
        IsFile = entry.IsFile;
        Bytes = entry.Bytes;
        ShareInParent = parentBytes > 0 ? (double)entry.Bytes / parentBytes : 0;
        Unreadable = entry.Unreadable;
        LinksSkipped = entry.LinksSkipped;
        StatsText = entry.Unreadable > 0 || entry.LinksSkipped > 0
            ? $"无法读取 {entry.Unreadable} / 跳过链接 {entry.LinksSkipped}"
            : "已统计";
        StaleText = SpaceInsights.StaleText(entry.Path);
        if (noKnownRules)
        {
            _coverageSummary = "请先运行缓存扫描以比对规则";
            _coverageLoaded = true;
        }
    }

    internal DiskUsageEntry Entry { get; }
    public string Path { get; }
    public string Name { get; }
    public bool IsFile { get; }
    public long Bytes { get; }
    /// <summary>体积占父目录合计的比例（0–1）。</summary>
    public double ShareInParent { get; }
    public int Unreadable { get; }
    public int LinksSkipped { get; }
    /// <summary>统计状态提示（无法读取 / 跳过链接计数）。</summary>
    public string StatsText { get; }
    public string StaleText { get; }
    public string CoverageSummary { get => _coverageSummary; private set => SetProperty(ref _coverageSummary, value); }
    public bool CoverageLoaded { get => _coverageLoaded; private set => SetProperty(ref _coverageLoaded, value); }

    internal void ApplyCoverage(string summary)
    {
        CoverageSummary = summary;
        CoverageLoaded = true;
    }

    internal static string DisplayName(string path)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\'));
        return name.Length > 0 ? name : path;
    }
}

/// <summary>
/// 空间分析页模型：磁盘/目录占用扫描、下钻导航、大文件榜、树图、空目录与项目扫描、转清理。
/// 所有引擎调用在后台线程，属性与集合变更经构造线程的 SynchronizationContext 回投。
/// </summary>
internal sealed class SpaceExplorer : ObservableObject
{
    private readonly SynchronizationContext? _syncContext;
    private readonly IReadOnlyList<CacheItem> _knownItems;
    private readonly List<DiskUsageEntry> _stack = [];
    private List<BreadcrumbItem> _breadcrumb = [];
    private IReadOnlyList<TreemapTile> _treemapTiles = [];
    private DiskUsageResult? _result;
    private DiskUsageEntry? _current;
    private CancellationTokenSource? _cts;
    private double _viewportWidth;
    private double _viewportHeight;
    private bool _isBusy;
    private bool _isCancelled;
    private string _statusText = "";
    private string? _lastError;
    private TimeSpan _elapsed;
    private string _scanRoot = "";
    private IReadOnlyList<EmptyDirectoryChain>? _emptyChains;
    private IReadOnlyList<RejectedPath> _lastRejections = [];

    public SpaceExplorer(IReadOnlyList<CacheItem>? knownItems = null)
    {
        _syncContext = SynchronizationContext.Current;
        _knownItems = knownItems ?? [];
        ScanCommand = new AsyncRelayCommand(RunScanCommand, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        NavigateUpCommand = new RelayCommand(NavigateUp, () => !IsBusy && _stack.Count > 1);
        OpenCommand = new RelayCommand(parameter => OpenInExplorer(ResolvePath(parameter)));
        ScanCommand.Failed += ex => Fail($"扫描失败：{ex.Message}");
    }

    // ------------------------------------------------------------ 绑定属性

    public RangeObservableCollection<SpaceEntryRow> Children { get; } = new();
    public RangeObservableCollection<SpaceEntryRow> LargestFiles { get; } = new();
    public RangeObservableCollection<CacheItem> ProjectItems { get; } = new();

    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCanExecuteChanged(); } }
    /// <summary>上一次扫描/查找是否被用户取消（结果不完整）。</summary>
    public bool IsCancelled { get => _isCancelled; private set => SetProperty(ref _isCancelled, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string? LastError { get => _lastError; private set => SetProperty(ref _lastError, value); }
    public TimeSpan Elapsed { get => _elapsed; private set => SetProperty(ref _elapsed, value); }
    /// <summary>最近一次扫描实际使用的根目录（完整路径）。</summary>
    public string ScanRoot { get => _scanRoot; private set => SetProperty(ref _scanRoot, value); }
    /// <summary>当前所在目录完整路径；未扫描时为空串。</summary>
    public string Current => _current?.Path ?? "";
    public IReadOnlyList<BreadcrumbItem> Breadcrumb => _breadcrumb;
    public IReadOnlyList<TreemapTile> TreemapTiles => _treemapTiles;
    public IReadOnlyList<EmptyDirectoryChain>? EmptyChains { get => _emptyChains; private set => SetProperty(ref _emptyChains, value); }
    /// <summary>最近一次转清理被拒绝的位置与原因（供界面展示明细）。</summary>
    public IReadOnlyList<RejectedPath> LastRejections { get => _lastRejections; private set => SetProperty(ref _lastRejections, value); }

    /// <summary>选根回调：由视图提供目录选择器；为空时复用 ScanRoot。</summary>
    public Func<Task<string?>>? ChooseRoot { get; set; }

    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand NavigateUpCommand { get; }
    public RelayCommand OpenCommand { get; }

    /// <summary>选中的位置已转好待清理条目时触发，由壳层接入清理会话。</summary>
    public event Action<IReadOnlyList<CacheItem>>? ItemsReadyForCleaning;

    // ------------------------------------------------------------ 扫描与导航

    public async Task ScanAsync(string? root)
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }
        if (string.IsNullOrWhiteSpace(root)) { Fail("请先选择要扫描的磁盘或目录。"); return; }
        string full;
        try { full = System.IO.Path.GetFullPath(root.Trim()); }
        catch (Exception ex) { Fail($"路径无效：{ex.Message}"); return; }
        if (!Directory.Exists(full)) { Fail($"目录不存在：{full}"); return; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        var sw = Stopwatch.StartNew();
        SetStatus($"正在多线程并行扫描 {full} ……");
        var progress = new PostedProgress(msg => SetStatus(msg));
        try
        {
            var result = await Task.Run(() => DiskUsageScanner.Scan(full, progress, cts.Token), cts.Token).ConfigureAwait(false);
            var rows = await Task.Run(() => BuildRows(result.Root, _knownItems), CancellationToken.None).ConfigureAwait(false);
            var largest = await Task.Run(() => BuildLargestRows(result, _knownItems), CancellationToken.None).ConfigureAwait(false);
            sw.Stop();
            Post(() => ApplyScanResult(result, rows, largest, full, sw.Elapsed));
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            Post(() =>
            {
                IsCancelled = true;
                SetStatus($"已取消，结果不完整（用时 {sw.Elapsed.TotalSeconds:F1}s）；已得到的扫描结果保留显示。");
            });
        }
        catch (Exception ex)
        {
            Post(() => Fail($"扫描失败：{ex.Message}"));
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>进入某行的目录（纯内存，不重扫）。</summary>
    public void NavigateInto(SpaceEntryRow? row)
    {
        if (IsBusy) { SetStatus("扫描进行中，暂不能导航。"); return; }
        if (row == null) { SetStatus("没有可进入的行。"); return; }
        if (_current == null || _result == null) { SetStatus("请先完成一次扫描再导航。"); return; }
        if (row.IsFile) { SetStatus("文件不能下钻，可在大文件排行中查看。"); return; }
        _stack.Add(row.Entry);
        SetCurrent(row.Entry);
    }

    public void NavigateUp()
    {
        if (IsBusy) { SetStatus("扫描进行中，暂不能导航。"); return; }
        if (_stack.Count <= 1) { SetStatus("已经在扫描根。"); return; }
        _stack.RemoveAt(_stack.Count - 1);
        SetCurrent(_stack[^1]);
    }

    /// <summary>跳到面包屑第 index 级（0 = 扫描根；纯内存，不重扫）。</summary>
    public void NavigateTo(int breadcrumbIndex)
    {
        if (IsBusy) { SetStatus("扫描进行中，暂不能导航。"); return; }
        if (breadcrumbIndex < 0 || breadcrumbIndex >= _stack.Count)
        {
            SetStatus($"面包屑位置无效（有效范围 0–{_stack.Count - 1}）。");
            return;
        }
        if (breadcrumbIndex == _stack.Count - 1) return;
        _stack.RemoveRange(breadcrumbIndex + 1, _stack.Count - breadcrumbIndex - 1);
        SetCurrent(_stack[^1]);
    }

    private void SetCurrent(DiskUsageEntry entry)
    {
        _current = entry;
        RefreshBreadcrumb();
        RefreshChildren();
        RebuildTreemap();
        SetStatus($"{entry.Path} · 合计 {CacheScanner.FormatSize(entry.Bytes)}");
    }

    private void ApplyScanResult(DiskUsageResult result, List<SpaceEntryRow> rows, List<SpaceEntryRow> largest, string root, TimeSpan elapsed)
    {
        _result = result;
        _current = result.Root;
        _stack.Clear();
        _stack.Add(result.Root);
        ScanRoot = root;
        Elapsed = elapsed;
        LargestFiles.ReplaceAll(largest);
        RefreshBreadcrumb();
        RefreshChildren();
        RebuildTreemap();
        SetStatus($"完成（{elapsed.TotalSeconds:F1}s）：{result.Directories:N0} 个目录 / {result.Files:N0} 个文件；逻辑大小 {CacheScanner.FormatSize(result.Root.Bytes)}；无法读取 {result.Root.Unreadable:N0} 项，跳过链接/占位项 {result.Root.LinksSkipped:N0} 项。");
    }

    private void RefreshBreadcrumb()
    {
        _breadcrumb = _stack.Select(e => new BreadcrumbItem(SpaceEntryRow.DisplayName(e.Path), e.Path)).ToList();
        OnPropertyChanged(nameof(Breadcrumb));
        OnPropertyChanged(nameof(Current));
        NavigateUpCommand.RaiseCanExecuteChanged();
    }

    private void RefreshChildren()
    {
        if (_current == null) Children.ReplaceAll([]);
        else Children.ReplaceAll(BuildRows(_current, _knownItems));
    }

    private static List<SpaceEntryRow> BuildRows(DiskUsageEntry parent, IReadOnlyList<CacheItem> knownItems)
    {
        bool noRules = knownItems.Count == 0;
        var rows = parent.Children
            .OrderByDescending(c => c.Bytes)
            .ThenBy(c => SpaceEntryRow.DisplayName(c.Path), StringComparer.OrdinalIgnoreCase)
            .Select(c => new SpaceEntryRow(c, parent.Bytes, noRules))
            .ToList();
        // 引擎任何层级都不在 Children 中列单个文件（只有子目录/链接/不可读占位）；
        // 有直接文件时补一行合计（单文件看大文件榜）
        if (parent.DirectFileBytes > 0)
        {
            var aggregate = new DiskUsageEntry { Path = parent.Path, IsFile = true, Bytes = parent.DirectFileBytes };
            rows.Add(new SpaceEntryRow(aggregate, parent.Bytes, noRules, "本目录直接存放的文件（合计）"));
        }
        return rows;
    }

    private static List<SpaceEntryRow> BuildLargestRows(DiskUsageResult result, IReadOnlyList<CacheItem> knownItems)
    {
        bool noRules = knownItems.Count == 0;
        return result.LargestFiles.Select(f => new SpaceEntryRow(f, result.Root.Bytes, noRules)).ToList();
    }

    /// <summary>按需计算行上的规则覆盖摘要（后台线程算，回投后更新行）。</summary>
    public Task LoadCoverageAsync(SpaceEntryRow? row)
    {
        if (row == null || row.CoverageLoaded) return Task.CompletedTask;
        var known = _knownItems;
        return Task.Run(() =>
        {
            try
            {
                var report = RuleCoverage.Describe(row.Path, known);
                Post(() => { if (!row.CoverageLoaded) row.ApplyCoverage(report.Summary); });
            }
            catch (Exception ex)
            {
                Post(() => row.ApplyCoverage($"覆盖判断失败：{ex.Message}"));
            }
        });
    }

    // ------------------------------------------------------------ 树图

    /// <summary>视口尺寸变化时重算树图（调用线程内做，数据量为当前目录的直接子项）。</summary>
    public void SetViewport(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        if (Math.Abs(width - _viewportWidth) < 0.5 && Math.Abs(height - _viewportHeight) < 0.5) return;
        _viewportWidth = width;
        _viewportHeight = height;
        RebuildTreemap();
    }

    private void RebuildTreemap()
    {
        // 数据源用行集合（含直接文件合计行），与列表数据一致
        var items = Children
            .Select(r => (Key: r.Path, Weight: (double)r.Bytes))
            .ToList();
        _treemapTiles = TreemapLayout.Layout(items, _viewportWidth, _viewportHeight);
        OnPropertyChanged(nameof(TreemapTiles));
    }

    // ------------------------------------------------------------ 洞察

    /// <summary>在当前目录范围内查找空目录链（后台线程、可取消）。</summary>
    public async Task<EmptyDirectoryScan?> FindEmptyDirectoriesAsync()
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return null; }
        string? dir = _current?.Path;
        if (string.IsNullOrWhiteSpace(dir)) { Fail("请先完成一次扫描，再查找空目录。"); return null; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        SetStatus($"正在查找 {dir} 下的空目录……");
        var progress = new PostedProgress(msg => SetStatus(msg));
        try
        {
            var scan = await Task.Run(() => SpaceInsights.FindEmptyDirectories(dir, cts.Token, progress), cts.Token).ConfigureAwait(false);
            Post(() =>
            {
                EmptyChains = scan.Chains;
                SetStatus($"发现 {scan.Chains.Count} 条空目录链（检查 {scan.DirectoriesVisited:N0} 个目录，跳过链接 {scan.LinksSkipped} 个、不可读 {scan.UnreadableSkipped} 个）。");
            });
            return scan;
        }
        catch (OperationCanceledException)
        {
            Post(() => { IsCancelled = true; SetStatus("已取消空目录查找，结果不完整。"); });
            return null;
        }
        catch (Exception ex)
        {
            Post(() => Fail($"空目录查找失败：{ex.Message}"));
            return null;
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    /// <summary>扫描项目构建产物（后台线程、可取消）。</summary>
    public async Task<IReadOnlyList<CacheItem>> ScanProjectsAsync(string? root)
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return []; }
        if (string.IsNullOrWhiteSpace(root)) { Fail("请先选择要扫描项目产物的目录。"); return []; }
        string full;
        try { full = System.IO.Path.GetFullPath(root.Trim()); }
        catch (Exception ex) { Fail($"路径无效：{ex.Message}"); return []; }
        if (!Directory.Exists(full)) { Fail($"目录不存在：{full}"); return []; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        var sw = Stopwatch.StartNew();
        SetStatus($"正在扫描项目产物：{full} ……");
        try
        {
            var items = await Task.Run(() => CacheScanner.ScanProjects(full, cts.Token), cts.Token).ConfigureAwait(false);
            sw.Stop();
            Post(() =>
            {
                ProjectItems.ReplaceAll(items);
                Elapsed = sw.Elapsed;
                SetStatus($"项目扫描完成（用时 {sw.Elapsed.TotalSeconds:F1}s）：{items.Count} 个产物条目，合计 {CacheScanner.FormatSize(items.Sum(i => i.SizeBytes))}。");
            });
            return items;
        }
        catch (OperationCanceledException)
        {
            Post(() => { IsCancelled = true; SetStatus("已取消项目扫描，结果不完整。"); });
            return [];
        }
        catch (Exception ex)
        {
            Post(() => Fail($"项目扫描失败：{ex.Message}"));
            return [];
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    // ------------------------------------------------------------ 转清理

    /// <summary>
    /// 把选中的路径逐个校验并转成待清理条目；被拒绝的位置带中文原因返回。
    /// 返回是否至少接受了一个位置。
    /// </summary>
    public bool TryPrepareForCleaning(IEnumerable<string?>? paths, out IReadOnlyList<CacheItem> items, out IReadOnlyList<RejectedPath> rejected)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var accepted = new List<CacheItem>();
        var rejectedList = new List<RejectedPath>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) { rejectedList.Add(new RejectedPath(path ?? "", "路径为空")); continue; }
            var verdict = AdHocCleaner.Validate(path);
            if (!verdict.Allowed) rejectedList.Add(new RejectedPath(path, verdict.Reason));
            else accepted.Add(AdHocCleaner.ToCleanItem(path, verdict));
        }
        items = accepted;
        rejected = rejectedList;
        LastRejections = rejectedList;
        return accepted.Count > 0;
    }

    /// <summary>校验并转换后触发 ItemsReadyForCleaning；返回接受数量。</summary>
    public int AddToCleaningList(IEnumerable<string?>? paths)
    {
        if (!TryPrepareForCleaning(paths, out var items, out var rejected)) return 0;
        ItemsReadyForCleaning?.Invoke(items);
        SetStatus(rejected.Count == 0
            ? $"已加入 {items.Count} 个位置到待清理列表。"
            : $"已加入 {items.Count} 个位置；{rejected.Count} 个被拒绝（如：{rejected[0].Reason}）。");
        return items.Count;
    }

    // ------------------------------------------------------------ 其他

    public void OpenInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) { Fail("路径为空，无法在资源管理器中定位。"); return; }
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", path);
            else Fail($"路径不存在：{path}");
        }
        catch (Exception ex) { Fail($"无法打开资源管理器：{ex.Message}"); }
    }

    private static string? ResolvePath(object? parameter) => parameter switch
    {
        SpaceEntryRow row => row.Path,
        string path => path,
        _ => null
    };

    // ------------------------------------------------------------ 基础设施

    private async Task RunScanCommand(CancellationToken _)
    {
        string? root = ScanRoot;
        if (ChooseRoot != null)
        {
            try { root = await ChooseRoot(); }
            catch (Exception ex) { Fail($"选择目录失败：{ex.Message}"); return; }
        }
        await ScanAsync(root);
    }

    private void RaiseCanExecuteChanged()
    {
        ScanCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        NavigateUpCommand.RaiseCanExecuteChanged();
    }

    private void SetStatus(string text) => StatusText = text;

    private void SetBusy(bool value) => IsBusy = value;

    private void Fail(string message)
    {
        LastError = message;
        StatusText = message;
    }

    /// <summary>属性/集合变更回投到创建模型的线程；无同步上下文时直接执行。</summary>
    private void Post(Action action)
    {
        var ctx = _syncContext;
        if (ctx == null) action();
        else ctx.Post(_ => action(), null);
    }

    private sealed class PostedProgress(Action<string> apply) : IProgress<string>
    {
        public void Report(string text) => apply(text);
    }
}
