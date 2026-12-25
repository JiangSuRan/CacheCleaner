using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;

namespace CacheCleaner.Presentation.Duplicates;

/// <summary>重复组内一份文件副本的行。</summary>
internal sealed class DuplicateFileRow : ObservableObject
{
    private bool _isSelected;

    internal DuplicateFileRow(string path, long size, DateTime modified)
    {
        Path = path;
        SizeBytes = size;
        Modified = modified;
    }

    public string Path { get; }
    public long SizeBytes { get; }
    public DateTime Modified { get; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

/// <summary>一个重复组：内容完全一致的多份副本。</summary>
internal sealed class DuplicateGroupRow : ObservableObject
{
    private string _label = "";

    internal DuplicateGroupRow(int index, long fileSize, IEnumerable<DuplicateFileRow> files)
    {
        Index = index;
        FileSize = fileSize;
        Files = new RangeObservableCollection<DuplicateFileRow>(files);
        RefreshLabel();
    }

    public int Index { get; }
    public long FileSize { get; }
    public RangeObservableCollection<DuplicateFileRow> Files { get; }
    public string Label { get => _label; private set => SetProperty(ref _label, value); }

    internal void RefreshLabel() => Label = $"第 {Index} 组（{Files.Count} 份）";
}

/// <summary>
/// 重复大文件页模型：扫描（三级哈希）、智能选择（保留最新/最旧）、勾选统计、移入回收站。
/// 删除默认经 DuplicateFileScanner.MoveToRecycleBin；测试经 DeleteOverride 注入，绝不进真实回收站。
/// </summary>
internal sealed class DuplicateFinderModel : ObservableObject
{
    /// <summary>最小体积阈值的档位与默认值（默认 ≥10 MB）。</summary>
    internal static readonly long[] MinSizeChoices = [1L * 1024 * 1024, 10L * 1024 * 1024, 50L * 1024 * 1024, 100L * 1024 * 1024];

    private readonly SynchronizationContext? _syncContext;
    private List<DuplicateGroup> _groups = [];
    private Dictionary<string, DateTime> _modified = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _isCancelled;
    private string _scanRoot = "";
    private string _statusText = "";
    private string? _lastError;
    private TimeSpan _elapsed;
    private int _selectedCount;
    private long _selectedBytes;
    private long _reclaimableBytes;
    private long _freedLastRun;
    private int _failedLastRun;

    public DuplicateFinderModel()
    {
        _syncContext = SynchronizationContext.Current;
        ScanCommand = new AsyncRelayCommand(RunScanCommand, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        SelectOldestCommand = new RelayCommand(() => SmartSelect(keepOldest: true), () => !IsBusy && _groups.Count > 0);
        SelectNewestCommand = new RelayCommand(() => SmartSelect(keepOldest: false), () => !IsBusy && _groups.Count > 0);
        DeleteCommand = new AsyncRelayCommand(_ => DeleteSelectedAsync(), () => !IsBusy && SelectedCount > 0);
        ScanCommand.Failed += ex => Fail($"扫描失败：{ex.Message}");
        DeleteCommand.Failed += ex => Fail($"删除失败：{ex.Message}");
    }

    // ------------------------------------------------------------ 绑定属性

    public RangeObservableCollection<DuplicateGroupRow> Groups { get; } = new();
    /// <summary>当前重复组数。</summary>
    public int GroupCount => Groups.Count;

    /// <summary>扫描根目录（视图可双向绑定）。</summary>
    public string ScanRoot { get => _scanRoot; set => SetProperty(ref _scanRoot, value); }
    /// <summary>最小体积阈值（字节），默认 10 MB。</summary>
    public long MinSizeBytes { get; set; } = MinSizeChoices[1];
    /// <summary>删除注入点：替换真实回收站移动；返回 false 视为失败。</summary>
    public Func<string, bool>? DeleteOverride { get; set; }
    /// <summary>选根回调：由视图提供目录选择器；为空时复用 ScanRoot。</summary>
    public Func<Task<string?>>? ChooseRoot { get; set; }

    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCanExecuteChanged(); } }
    public bool IsCancelled { get => _isCancelled; private set => SetProperty(ref _isCancelled, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string? LastError { get => _lastError; private set => SetProperty(ref _lastError, value); }
    public TimeSpan Elapsed { get => _elapsed; private set => SetProperty(ref _elapsed, value); }
    /// <summary>当前结果理论上可回收的体积（每组少留一份）。</summary>
    public long ReclaimableBytes { get => _reclaimableBytes; private set => SetProperty(ref _reclaimableBytes, value); }
    /// <summary>上次删除实际释放的体积。</summary>
    public long FreedLastRun { get => _freedLastRun; private set => SetProperty(ref _freedLastRun, value); }
    /// <summary>上次删除失败的份数。</summary>
    public int FailedLastRun { get => _failedLastRun; private set => SetProperty(ref _failedLastRun, value); }

    public int SelectedCount { get => _selectedCount; private set { if (SetProperty(ref _selectedCount, value)) DeleteCommand.RaiseCanExecuteChanged(); } }
    public long SelectedBytes { get => _selectedBytes; private set => SetProperty(ref _selectedBytes, value); }

    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SelectOldestCommand { get; }
    public RelayCommand SelectNewestCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }

    // ------------------------------------------------------------ 扫描

    public async Task ScanAsync(string? root = null)
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }
        string target = (root ?? ScanRoot)?.Trim() ?? "";
        if (target.Length == 0) { Fail("请先选择要扫描重复文件的目录。"); return; }
        string full;
        try { full = Path.GetFullPath(target); }
        catch (Exception ex) { Fail($"路径无效：{ex.Message}"); return; }
        if (!Directory.Exists(full)) { Fail($"目录不存在：{full}"); return; }
        if (MinSizeBytes <= 0) { Fail("最小体积阈值必须大于 0。"); return; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        FreedLastRun = 0;
        FailedLastRun = 0;
        var sw = Stopwatch.StartNew();
        var progress = new PostedProgress(msg => SetStatus(msg));
        try
        {
            var groups = await Task.Run(() => DuplicateFileScanner.Scan(full, MinSizeBytes, progress, cts.Token), cts.Token).ConfigureAwait(false);
            var modified = await Task.Run(() => CollectModified(groups), CancellationToken.None).ConfigureAwait(false);
            sw.Stop();
            Post(() => ApplyScanResult(groups, modified, sw.Elapsed));
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            Post(() =>
            {
                IsCancelled = true;
                SetStatus("已取消扫描，结果不完整。");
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

    private static Dictionary<string, DateTime> CollectModified(List<DuplicateGroup> groups)
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            foreach (var file in group.Files)
                map[file] = TryLastWrite(file);
        return map;
    }

    private static DateTime TryLastWrite(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch { return DateTime.MinValue; }
    }

    private void ApplyScanResult(List<DuplicateGroup> groups, Dictionary<string, DateTime> modified, TimeSpan elapsed)
    {
        _groups = groups;
        _modified = modified;
        RebuildRows(null);
        RecomputeSelection();
        Elapsed = elapsed;
        ReclaimableBytes = groups.Sum(g => g.ReclaimableBytes);
        SetStatus(groups.Count == 0
            ? $"扫描完成（{elapsed.TotalSeconds:F1}s）：未发现符合条件的重复文件。"
            : $"扫描完成（{elapsed.TotalSeconds:F1}s）：发现 {groups.Count} 组重复文件（共 {groups.Sum(g => g.Files.Count)} 份），最高可回收 {CacheScanner.FormatSize(ReclaimableBytes)}。");
    }

    // ------------------------------------------------------------ 勾选与删除

    /// <summary>智能选择：保留最旧（或最新）一份不勾选，其余副本勾选。</summary>
    public void SmartSelect(bool keepOldest)
    {
        foreach (var group in Groups)
        {
            var ordered = keepOldest
                ? group.Files.OrderBy(f => f.Modified).ThenBy(f => f.Path, StringComparer.Ordinal).ToList()
                : group.Files.OrderByDescending(f => f.Modified).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].IsSelected = i > 0;
        }
        RecomputeSelection();
    }

    public async Task DeleteSelectedAsync()
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }

        // 安全底线：某组全部被勾选时自动保留最新一份，绝不把一组删光
        int guarded = 0;
        foreach (var group in Groups)
        {
            if (group.Files.Count > 0 && group.Files.All(f => f.IsSelected))
            {
                var keep = group.Files.OrderByDescending(f => f.Modified).ThenBy(f => f.Path, StringComparer.Ordinal).First();
                keep.IsSelected = false;
                guarded++;
            }
        }
        var targets = Groups
            .SelectMany(g => g.Files.Where(f => f.IsSelected).Select(f => (Row: f, f.Path, f.SizeBytes)))
            .ToList();
        if (targets.Count == 0) { SetStatus("没有勾选任何重复文件副本。"); return; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        SetStatus($"正在处理 {targets.Count} 个重复文件（{CacheScanner.FormatSize(targets.Sum(t => t.SizeBytes))}）……");
        var deleted = new List<(DuplicateFileRow Row, string Path, long Size)>();
        int failed = 0;
        try
        {
            await Task.Run(() =>
            {
                foreach (var t in targets)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    bool ok;
                    try { ok = DeleteOverride != null ? DeleteOverride(t.Path) : DuplicateFileScanner.MoveToRecycleBin(t.Path); }
                    catch (OperationCanceledException) { throw; }
                    catch { ok = false; }
                    if (ok) deleted.Add(t);
                    else failed++;
                }
            }, cts.Token).ConfigureAwait(false);
            Post(() => ApplyDeleteResult(deleted, failed, guarded, cancelled: false));
        }
        catch (OperationCanceledException)
        {
            Post(() => ApplyDeleteResult(deleted, failed, guarded, cancelled: true));
        }
        catch (Exception ex)
        {
            Post(() => Fail($"删除失败：{ex.Message}"));
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    private void ApplyDeleteResult(List<(DuplicateFileRow Row, string Path, long Size)> deleted, int failed, int guarded, bool cancelled)
    {
        var removedPaths = deleted.Select(d => d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _groups) group.Files.RemoveAll(p => removedPaths.Contains(p));
        _groups.RemoveAll(g => g.Files.Count < 2);
        var keepSelected = Groups.SelectMany(g => g.Files)
            .Where(f => f.IsSelected && !removedPaths.Contains(f.Path))
            .Select(f => f.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        RebuildRows(keepSelected);
        FreedLastRun = deleted.Sum(d => d.Size);
        FailedLastRun = failed;
        RecomputeSelection();
        if (cancelled) IsCancelled = true;
        SetStatus($"已删除 {deleted.Count} 个重复文件，释放 {CacheScanner.FormatSize(FreedLastRun)}"
            + (failed > 0 ? $"；{failed} 个失败/受保护" : "")
            + (guarded > 0 ? $"；{guarded} 组全部被勾选，已自动保留最新一份" : "")
            + (cancelled ? "；已取消，未处理的文件保持原样" : ""));
    }

    /// <summary>按引擎组数据重建行。preserveSelected 为仍然存在、需要保留勾选的路径（null = 全部不勾选）。</summary>
    private void RebuildRows(HashSet<string>? preserveSelected)
    {
        var rows = new List<DuplicateGroupRow>(_groups.Count);
        int index = 0;
        foreach (var group in _groups)
        {
            index++;
            var files = group.Files.Select(p => new DuplicateFileRow(p, group.FileSize, _modified.GetValueOrDefault(p)))
                .ToList();
            var row = new DuplicateGroupRow(index, group.FileSize, files);
            foreach (var file in row.Files)
            {
                file.IsSelected = preserveSelected != null && preserveSelected.Contains(file.Path);
                file.PropertyChanged += OnRowSelectionChanged;
            }
            rows.Add(row);
        }
        Groups.ReplaceAll(rows);
        RaiseCanExecuteChanged();
    }

    private void OnRowSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DuplicateFileRow.IsSelected)) RecomputeSelection();
    }

    private void RecomputeSelection()
    {
        int count = 0;
        long bytes = 0;
        foreach (var group in Groups)
            foreach (var file in group.Files)
                if (file.IsSelected) { count++; bytes += file.SizeBytes; }
        SelectedCount = count;
        SelectedBytes = bytes;
        if (count > 0)
            SetStatus($"已勾选 {count} 个重复副本（将回收 {CacheScanner.FormatSize(bytes)}，删除后可在系统回收站恢复）");
    }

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
        SelectOldestCommand.RaiseCanExecuteChanged();
        SelectNewestCommand.RaiseCanExecuteChanged();
        DeleteCommand.RaiseCanExecuteChanged();
    }

    private void SetStatus(string text) => StatusText = text;

    private void SetBusy(bool value) => IsBusy = value;

    private void Fail(string message)
    {
        LastError = message;
        StatusText = message;
    }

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
