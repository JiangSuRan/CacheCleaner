using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace CacheCleaner.Presentation.Growth;

/// <summary>位置增长对比的一行。体积只给字节（-1 = 无记录/测不到），格式化留给视图。</summary>
internal sealed class GrowthLocationRow
{
    internal GrowthLocationRow(string label, long prevBytes, long currentBytes, long? deltaBytes, double? mbPerDay)
    {
        Label = label;
        PrevBytes = prevBytes;
        CurrentBytes = currentBytes;
        DeltaBytes = deltaBytes;
        MbPerDay = mbPerDay;
        ExceedsThreshold = mbPerDay is { } rate && rate > GrowthAnalysis.LeakThresholdMbPerDay;
    }

    public string Label { get; }
    /// <summary>上次基线体积；-1 = 无记录。</summary>
    public long PrevBytes { get; }
    /// <summary>本次测量体积；-1 = 测不到。</summary>
    public long CurrentBytes { get; }
    /// <summary>增量；null = 无法计算（缺前值或测不到）。</summary>
    public long? DeltaBytes { get; }
    /// <summary>日均增速（MB/天）；null = 无法计算。</summary>
    public double? MbPerDay { get; }
    /// <summary>持续 &gt;100 MB/天（泄漏启发线，与 PS 脚本口径一致）。</summary>
    public bool ExceedsThreshold { get; }
}

/// <summary>最近大文件排行的一行。</summary>
internal sealed record RecentBigFileRow(long Bytes, DateTime LastWrite, string Path);

/// <summary>增长基线（JSON 与 cleanup/growth-baseline.ps1 互认）。</summary>
internal sealed record BaselineData(DateTime CapturedAt, long FreeBytes, IReadOnlyDictionary<string, long> Sizes);

/// <summary>
/// 增长诊断页模型：只读分析，不扫描、不清理。
/// ① 最近大文件（谁在吃 C 盘）；② 位置增长对比（基线采集、增量、日均、泄漏线、迁盘建议）。
/// 全程只读，绝不删除任何文件；耗时测量全部在后台线程。
/// </summary>
internal sealed class GrowthAnalysis : ObservableObject
{
    /// <summary>测试注入点：重定向基线 JSON 路径（默认 %LOCALAPPDATA%\CacheCleaner\growth-baseline.json）。</summary>
    internal static Func<string>? BaselinePathOverride;
    /// <summary>测试注入点：替换 robocopy 测量（返回 -1 = 测不到）。</summary>
    internal static Func<string, CancellationToken, long>? MeasureOverride;
    /// <summary>测试注入点：替换 C 盘可用空间读取。</summary>
    internal static Func<long>? FreeSpaceOverride;

    private readonly SynchronizationContext? _syncContext;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _isCancelled;
    private string _statusText = "";
    private string? _lastError;
    private TimeSpan _elapsed;
    private bool _hasBaseline;
    private DateTime? _baselineTime;
    private double _intervalDays;
    private long _freeBefore = -1;
    private long _freeAfter;
    private long? _freeDelta;
    private IReadOnlyList<string> _relocationAdvice = [];

    // 迁盘顾问：结果中命中即给出官方迁盘命令（只提示不执行）——对小系统盘，官方迁盘比反复清理更根本
    internal static readonly (string Marker, string Hint)[] RelocationHints =
    [
        ("\\npm-cache", "npm：npm config set cache D:\\dev-cache\\npm --global"),
        ("\\pnpm", "pnpm：pnpm config set store-dir D:\\dev-cache\\pnpm-store"),
        ("\\uv\\cache", "uv：setx UV_CACHE_DIR D:\\dev-cache\\uv"),
        ("\\pip\\cache", "pip：setx PIP_CACHE_DIR D:\\dev-cache\\pip"),
        ("\\go-build", "Go 构建缓存：setx GOCACHE D:\\dev-cache\\go-build"),
        ("\\go\\pkg\\mod", "Go 模块：setx GOPATH D:\\dev-cache\\go"),
        ("\\.cargo\\registry", "Rust：setx CARGO_HOME D:\\dev-cache\\cargo"),
        ("\\.gradle\\caches", "Gradle：setx GRADLE_USER_HOME D:\\dev-cache\\gradle"),
        ("\\.ollama", "Ollama 模型：setx OLLAMA_MODELS D:\\dev-models\\ollama"),
        ("\\.cache\\huggingface", "HuggingFace 缓存：setx HF_HOME D:\\dev-models\\huggingface"),
        ("\\Docker\\wsl", "Docker Desktop：设置 → Resources → 磁盘镜像位置移到其他盘"),
        ("\\ms-playwright", "Playwright 浏览器：setx PLAYWRIGHT_BROWSERS_PATH D:\\dev-cache\\playwright")
    ];

    /// <summary>泄漏启发线：持续 &gt;100 MB/天增长的位置视为泄漏点（与 PS 脚本口径一致）。</summary>
    internal const double LeakThresholdMbPerDay = 100;
    private const long MinFileSize = 50L * 1024 * 1024;
    private const int MaxResults = 50;

    // === 位置增长对比：位置清单与 cleanup/growth-baseline.ps1 的 $targets 保持一致 ===
    // PathOrToken 为特殊 token PACKAGES_LOCALCACHE 时聚合全部 UWP 包的 LocalCache
    private const string PackagesLocalCacheToken = "PACKAGES_LOCALCACHE";

    internal static readonly (string Label, string PathOrToken)[] BaselineTargets =
    [
        ("AppData\\Local (total)", "%LOCALAPPDATA%"),
        ("AppData\\Roaming (total)", "%APPDATA%"),
        ("WeChat4 data (xwechat_files)", "%USERPROFILE%\\xwechat_files"),
        ("Tencent (Roaming)", "%APPDATA%\\Tencent"),
        ("Baidu (Roaming)", "%APPDATA%\\baidu"),
        ("VS Code VSIX cache", "%APPDATA%\\Code\\CachedExtensionVSIXs"),
        ("VS Code (Roaming total)", "%APPDATA%\\Code"),
        ("~/.cache", "%USERPROFILE%\\.cache"),
        ("~/.codex", "%USERPROFILE%\\.codex"),
        ("~/.vscode", "%USERPROFILE%\\.vscode"),
        ("OpenAI Codex (Local)", "%LOCALAPPDATA%\\OpenAI"),
        ("OpenCodex", "%LOCALAPPDATA%\\OpenCodex"),
        ("Doubao", "%LOCALAPPDATA%\\Doubao"),
        ("Feishu (LarkShell)", "%APPDATA%\\LarkShell"),
        ("UWP LocalCache (all apps)", PackagesLocalCacheToken),
        ("CBS service logs", "%WINDIR%\\Logs\\CBS"),
        ("WMI/ETW trace logs", "%WINDIR%\\System32\\LogFiles\\WMI"),
        ("Windows\\Temp", "%WINDIR%\\Temp"),
        ("User Temp", "%LOCALAPPDATA%\\Temp"),
        ("VS/Package Cache", "%PROGRAMDATA%\\Package Cache"),
        ("WinSxS (inflated)", "%WINDIR%\\WinSxS"),
        ("Windows\\Installer", "%WINDIR%\\Installer"),
        ("CrashDumps", "%LOCALAPPDATA%\\CrashDumps"),
        ("WER reports", "%PROGRAMDATA%\\Microsoft\\Windows\\WER"),
    ];

    // zh-CN 下 robocopy 汇总行是「字节」，正则按码点写保持源文件 ASCII 兼容
    private static readonly Regex RxBytes =
        new(@"^\s*(?:Bytes|\u5b57\u8282)\s*:\s*(\d+)", RegexOptions.Multiline | RegexOptions.Compiled);

    public GrowthAnalysis()
    {
        _syncContext = SynchronizationContext.Current;
        CaptureBaselineCommand = new AsyncRelayCommand(_ => CaptureBaselineAsync(), () => !IsBusy);
        AnalyzeCommand = new AsyncRelayCommand(_ => AnalyzeAsync(), () => !IsBusy);
        RecentFilesCommand = new AsyncRelayCommand(_ => FindRecentBigFilesAsync(), () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        foreach (var command in new[] { CaptureBaselineCommand, AnalyzeCommand, RecentFilesCommand })
            command.Failed += ex => Fail($"增长分析失败：{ex.Message}");
    }

    // ------------------------------------------------------------ 绑定属性

    public RangeObservableCollection<GrowthLocationRow> Locations { get; } = new();
    public RangeObservableCollection<RecentBigFileRow> RecentFiles { get; } = new();

    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCanExecuteChanged(); } }
    public bool IsCancelled { get => _isCancelled; private set => SetProperty(ref _isCancelled, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string? LastError { get => _lastError; private set => SetProperty(ref _lastError, value); }
    public TimeSpan Elapsed { get => _elapsed; private set => SetProperty(ref _elapsed, value); }
    /// <summary>是否存在可用基线（无基线时对比即建立基线）。</summary>
    public bool HasBaseline { get => _hasBaseline; private set => SetProperty(ref _hasBaseline, value); }
    /// <summary>本次报告所对比基线的采集时间；无基线时 null。</summary>
    public DateTime? BaselineTime { get => _baselineTime; private set => SetProperty(ref _baselineTime, value); }
    /// <summary>基线到本次的间隔天数（下限 0.5）；无基线时 0。</summary>
    public double IntervalDays { get => _intervalDays; private set => SetProperty(ref _intervalDays, value); }
    /// <summary>C 盘可用空间：上次值（-1 = 无基线）。</summary>
    public long FreeBefore { get => _freeBefore; private set => SetProperty(ref _freeBefore, value); }
    /// <summary>C 盘可用空间：本次值。</summary>
    public long FreeAfter { get => _freeAfter; private set => SetProperty(ref _freeAfter, value); }
    /// <summary>C 盘可用空间差值；null = 无基线。</summary>
    public long? FreeDelta { get => _freeDelta; private set => SetProperty(ref _freeDelta, value); }
    /// <summary>迁盘建议（命中的官方迁盘命令，只提示不执行）。</summary>
    public IReadOnlyList<string> RelocationAdvice { get => _relocationAdvice; private set { _relocationAdvice = value; OnPropertyChanged(nameof(RelocationAdvice)); } }
    /// <summary>最近大文件的时间范围（天）。</summary>
    public int RecentDays { get; set; } = 7;

    public AsyncRelayCommand CaptureBaselineCommand { get; }
    public AsyncRelayCommand AnalyzeCommand { get; }
    public AsyncRelayCommand RecentFilesCommand { get; }
    public RelayCommand CancelCommand { get; }

    public void Cancel() => _cts?.Cancel();

    // ------------------------------------------------------------ 基线采集与对比

    /// <summary>建立基线：测量全部位置与 C 盘可用空间并落盘。</summary>
    public async Task CaptureBaselineAsync()
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }
        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        var sw = Stopwatch.StartNew();
        SetStatus("正在测量各位置以建立基线（robocopy 统计，WinSxS 较慢，请稍候）……");
        try
        {
            var current = await Task.Run(() => MeasureAllTargets(cts.Token), cts.Token).ConfigureAwait(false);
            long freeNow = await Task.Run(MeasureFreeSpace, cts.Token).ConfigureAwait(false);
            DateTime capturedAt = DateTime.Now;
            await Task.Run(() => SaveBaseline(capturedAt, freeNow, ToNullableSizes(current)), CancellationToken.None).ConfigureAwait(false);
            sw.Stop();
            Post(() =>
            {
                HasBaseline = true;
                BaselineTime = capturedAt;
                IntervalDays = 0;
                Elapsed = sw.Elapsed;
                SetStatus($"基线已建立（C 盘可用 {CacheScanner.FormatSize(freeNow)}），共测量 {BaselineTargets.Length} 个位置（用时 {sw.Elapsed.TotalSeconds:F1}s）。下次对比将显示各位置增量。");
            });
        }
        catch (OperationCanceledException)
        {
            Post(() => { IsCancelled = true; SetStatus("已取消基线采集，基线保持不变。"); });
        }
        catch (Exception ex)
        {
            Post(() => Fail($"建立基线失败：{ex.Message}"));
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    /// <summary>
    /// 位置增长对比：读基线 → 测量本次 → 生成报告（增量排序、日均、泄漏线、迁盘建议、C 盘前后）。
    /// 对比完成后把基线刷新为本次（失败不影响显示），与 growth-baseline.ps1 互认。
    /// </summary>
    public async Task AnalyzeAsync()
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }
        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        var sw = Stopwatch.StartNew();
        SetStatus("正在测量各位置（robocopy 统计，WinSxS 较慢，请稍候）……");
        bool completed = false;
        BaselineData? prev = null;
        Dictionary<string, long> current = [];
        long freeNow = 0;
        try
        {
            prev = await Task.Run(() => LoadBaseline(), cts.Token).ConfigureAwait(false);
            current = await Task.Run(() => MeasureAllTargets(cts.Token), cts.Token).ConfigureAwait(false);
            freeNow = await Task.Run(MeasureFreeSpace, cts.Token).ConfigureAwait(false);
            completed = true;
            sw.Stop();
            Post(() => ApplyAnalysis(prev, current, freeNow, sw.Elapsed));
        }
        catch (OperationCanceledException)
        {
            Post(() => { IsCancelled = true; SetStatus("已取消增长对比，结果不完整；基线保持不变。"); });
        }
        catch (Exception ex)
        {
            Post(() => Fail($"增长对比失败：{ex.Message}"));
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
        if (!completed) return;

        // 对比完成后把基线刷新为本次（失败不影响显示）
        try
        {
            long freeForSave = await Task.Run(MeasureFreeSpace, CancellationToken.None).ConfigureAwait(false);
            var sizesForSave = ToNullableSizes(current);
            await Task.Run(() => SaveBaseline(DateTime.Now, freeForSave, sizesForSave), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"保存增长基线失败: {ex.Message}");
        }
    }

    private void ApplyAnalysis(BaselineData? prev, Dictionary<string, long> current, long freeNow, TimeSpan elapsed)
    {
        double days = prev != null ? Math.Max(0.5, (DateTime.Now - prev.CapturedAt).TotalDays) : 0;
        var rows = BuildLocationRows(prev?.Sizes, current, days);
        Locations.ReplaceAll(rows);
        HasBaseline = prev != null;
        BaselineTime = prev?.CapturedAt;
        IntervalDays = days;
        FreeBefore = prev?.FreeBytes ?? -1;
        FreeAfter = freeNow;
        FreeDelta = prev != null ? freeNow - prev.FreeBytes : null;
        RelocationAdvice = BuildRelocationAdvice(current);
        Elapsed = elapsed;
        SetStatus(prev != null
            ? $"C 盘可用 {CacheScanner.FormatSize(prev.FreeBytes)} → {CacheScanner.FormatSize(freeNow)}（净增 {DeltaStr(freeNow - prev.FreeBytes)}） · 基线时间 {prev.CapturedAt:yyyy-MM-dd HH:mm} · 对比完成（用时 {elapsed.TotalSeconds:F1}s）"
            : $"首次运行，已建立基线（C 盘可用 {CacheScanner.FormatSize(freeNow)}）。下次对比将显示各位置增量。");
    }

    /// <summary>按基线位置清单构造行并按增量降序排序（纯函数；未知体积按 0 参与）。</summary>
    internal static List<GrowthLocationRow> BuildLocationRows(IReadOnlyDictionary<string, long>? prev, IReadOnlyDictionary<string, long> current, double days)
    {
        var rows = BaselineTargets.Select(target =>
        {
            long currentBytes = current.TryGetValue(target.Label, out var c) ? c : -1;
            long prevBytes = prev != null && prev.TryGetValue(target.Label, out var p) ? p : -1;
            long? delta = prevBytes < 0 || currentBytes < 0 ? null : currentBytes - prevBytes;
            double? rate = delta.HasValue && days > 0 ? delta.Value / 1048576.0 / days : null;
            return new GrowthLocationRow(target.Label, prevBytes, currentBytes, delta, rate);
        }).ToList();
        rows.Sort((a, b) => ((b.CurrentBytes < 0 ? 0 : b.CurrentBytes) - (b.PrevBytes < 0 ? 0 : b.PrevBytes))
            .CompareTo((a.CurrentBytes < 0 ? 0 : a.CurrentBytes) - (a.PrevBytes < 0 ? 0 : a.PrevBytes)));
        return rows;
    }

    // ------------------------------------------------------------ 最近大文件

    /// <summary>最近 N 天内新写入的大文件（&gt;50 MB）排行，只读。</summary>
    public async Task FindRecentBigFilesAsync()
    {
        if (IsBusy) { SetStatus("已有操作正在进行，请先等待或取消。"); return; }
        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        IsCancelled = false;
        LastError = null;
        int days = RecentDays;
        var sw = Stopwatch.StartNew();
        SetStatus($"正在查找最近 {days} 天写入的大文件（>50 MB）……");
        try
        {
            var files = await Task.Run(() => CollectRecentBigFiles(days, cts.Token), cts.Token).ConfigureAwait(false);
            sw.Stop();
            Post(() =>
            {
                RecentFiles.ReplaceAll(files.Select(f => new RecentBigFileRow(f.Bytes, f.LastWrite, f.FilePath)));
                RelocationAdvice = BuildRecentHints(files);
                Elapsed = sw.Elapsed;
                SetStatus(files.Count == 0
                    ? $"最近 {days} 天没有 >50 MB 的新写入文件"
                    : $"共 {files.Count} 个大文件，合计 {CacheScanner.FormatSize(files.Sum(f => f.Bytes))}（用时 {sw.Elapsed.TotalSeconds:F1}s）");
            });
        }
        catch (OperationCanceledException)
        {
            Post(() => { IsCancelled = true; SetStatus("已取消最近大文件扫描，结果不完整。"); });
        }
        catch (Exception ex)
        {
            Post(() => Fail($"最近大文件扫描失败：{ex.Message}"));
        }
        finally
        {
            cts.Dispose();
            if (_cts == cts) _cts = null;
            Post(() => SetBusy(false));
        }
    }

    // 系统相关扫描根在运行时按实际 Windows/ProgramData 位置构建（通用性：不假设系统在 C 盘）
    private static string[] BuildScanRoots()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return
        [
            "%APPDATA%", "%LOCALAPPDATA%",
            "%USERPROFILE%\\xwechat_files", "%USERPROFILE%\\Documents",
            "%USERPROFILE%\\Downloads", "%USERPROFILE%\\Desktop",
            programData,
            Path.Combine(windows, "Temp"), Path.Combine(windows, "Logs"),
            Path.Combine(windows, "System32", "LogFiles"),
            Path.Combine(windows, "SoftwareDistribution"),
            Path.Combine(windows, "LiveKernelReports"), Path.Combine(windows, "Minidump")
        ];
    }

    private static List<(long Bytes, DateTime LastWrite, string FilePath)> CollectRecentBigFiles(int days, CancellationToken token)
    {
        var cutoff = DateTime.Now.AddDays(-days);
        var results = new List<(long Bytes, DateTime LastWrite, string FilePath)>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            // 跳过 junction/符号链接：AppData 里存在指向祖先的兼容 junction，跟随会环形重复计数
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var root in BuildScanRoots())
        {
            token.ThrowIfCancellationRequested();
            var expanded = Environment.ExpandEnvironmentVariables(root);
            if (!Directory.Exists(expanded)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(expanded).EnumerateFiles("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (file.Length < MinFileSize) continue;
                    if (file.LastWriteTime < cutoff) continue;
                    results.Add((file.Length, file.LastWriteTime, file.FullName));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"增长分析跳过 {expanded}: {ex.Message}");
            }
        }

        // 只保留前 MaxResults 大，避免长列表卡 UI
        results.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        if (results.Count > MaxResults) results.RemoveRange(MaxResults, results.Count - MaxResults);
        return results;
    }

    // ------------------------------------------------------------ 迁盘建议

    private static List<string> BuildRelocationAdvice(Dictionary<string, long> sizes)
    {
        var hints = new List<string>();
        foreach (var (label, pathOrToken) in BaselineTargets)
        {
            if ((sizes.TryGetValue(label, out var v) ? v : -1) <= 0) continue;
            string expanded = pathOrToken == PackagesLocalCacheToken
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages")
                : Environment.ExpandEnvironmentVariables(pathOrToken);
            foreach (var (marker, hint) in RelocationHints)
            {
                if (expanded.Contains(marker, StringComparison.OrdinalIgnoreCase) && !hints.Contains(hint))
                {
                    hints.Add(hint);
                    break;
                }
            }
        }
        return hints.Take(3).ToList();
    }

    private static List<string> BuildRecentHints(List<(long Bytes, DateTime LastWrite, string FilePath)> files)
    {
        var hints = new List<string>();
        foreach (var (marker, hint) in RelocationHints)
        {
            if (files.Any(f => f.FilePath.Contains(marker, StringComparison.OrdinalIgnoreCase)) && !hints.Contains(hint))
                hints.Add(hint);
        }
        return hints.Take(3).ToList();
    }

    // ------------------------------------------------------------ 测量

    private static Dictionary<string, long> MeasureAllTargets(CancellationToken token)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (label, pathOrToken) in BaselineTargets)
        {
            token.ThrowIfCancellationRequested();
            sizes[label] = pathOrToken == PackagesLocalCacheToken
                ? MeasureUwpLocalCacheTotal(token)
                : MeasureLocation(Environment.ExpandEnvironmentVariables(pathOrToken), token);
        }
        return sizes;
    }

    /// <summary>
    /// robocopy list-only 求目录总字节：junction 安全（/XJ）、长路径安全；
    /// 目标 C:\__rcnull__ 因 /L 永不创建。目录不存在返回 -1，测量失败亦 -1。
    /// </summary>
    internal static long MeasureLocation(string dir, CancellationToken token)
    {
        try
        {
            if (MeasureOverride != null) return MeasureOverride(dir, token);
            if (!Directory.Exists(dir)) return -1;
            var (_, output) = CommandRunner.Run("robocopy",
                $"\"{dir}\" \"C:\\__rcnull__\" /L /E /NJH /NFL /NDL /NP /BYTES /R:0 /W:0 /XJ",
                600_000, token);
            var m = RxBytes.Match(output);
            return m.Success ? long.Parse(m.Groups[1].Value) : -1;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"测量 {dir} 失败: {ex.Message}");
            return -1;
        }
    }

    private static long MeasureUwpLocalCacheTotal(CancellationToken token)
    {
        var packagesRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        if (!Directory.Exists(packagesRoot)) return -1;

        long sum = 0;
        bool any = false;
        try
        {
            foreach (var pkg in Directory.EnumerateDirectories(packagesRoot))
            {
                token.ThrowIfCancellationRequested();
                var localCache = Path.Combine(pkg, "LocalCache");
                if (!Directory.Exists(localCache)) continue;
                var size = MeasureLocation(localCache, token);
                if (size >= 0) { sum += size; any = true; }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"测量 UWP LocalCache 失败: {ex.Message}");
        }
        return any ? sum : -1;
    }

    private static long MeasureFreeC()
    {
        try { return new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").AvailableFreeSpace; }
        catch { return 0; }
    }

    private static long MeasureFreeSpace() => FreeSpaceOverride?.Invoke() ?? MeasureFreeC();

    private static Dictionary<string, long?> ToNullableSizes(Dictionary<string, long> sizes) =>
        sizes.ToDictionary(kv => kv.Key, kv => kv.Value >= 0 ? (long?)kv.Value : null);

    private static string DeltaStr(long bytes) =>
        bytes > 0 ? $"+{CacheScanner.FormatSize(bytes)}"
        : bytes < 0 ? $"-{CacheScanner.FormatSize(-bytes)}"
        : "~不变";

    // ------------------------------------------------------------ 基线 JSON（与 growth-baseline.ps1 互认）

    internal static string BaselineFilePath => BaselinePathOverride?.Invoke()
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CacheCleaner", "growth-baseline.json");

    internal static BaselineData? LoadBaseline()
    {
        try
        {
            string path = BaselineFilePath;
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var prop in root.GetProperty("sizes").EnumerateObject())
            {
                // PS 端写 null 表示「测不到」，读侧归一为 -1
                sizes[prop.Name] = prop.Value.ValueKind == JsonValueKind.Number
                    && prop.Value.TryGetInt64(out var v) ? v : -1;
            }
            return new BaselineData(
                root.GetProperty("capturedAt").GetDateTime(),
                root.GetProperty("freeBytesC").GetInt64(),
                sizes);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取增长基线失败: {ex.Message}");
            return null;
        }
    }

    internal static void SaveBaseline(DateTime capturedAt, long freeBytes, IReadOnlyDictionary<string, long?> sizes)
    {
        string path = BaselineFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var dto = new BaselineDto(capturedAt.ToString("s"), freeBytes, new Dictionary<string, long?>(sizes));
        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions
        {
            WriteIndented = true,
            // 位置标签含中文，避免 \u 转义影响 PS 脚本可读性
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        // UTF-8 BOM：与 PS 5.1 Set-Content -Encoding UTF8 的输出保持一致
        File.WriteAllText(path, json, new UTF8Encoding(true));
    }

    private sealed record BaselineDto(string capturedAt, long freeBytesC, Dictionary<string, long?> sizes);

    // ------------------------------------------------------------ 基础设施

    private void RaiseCanExecuteChanged()
    {
        CaptureBaselineCommand.RaiseCanExecuteChanged();
        AnalyzeCommand.RaiseCanExecuteChanged();
        RecentFilesCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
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
}
