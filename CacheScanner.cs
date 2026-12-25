using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CacheCleaner;

public enum RiskLevel
{
    Safe,
    Warn,
    Danger
}

public readonly record struct CleanResult(
    long FreedBytes,
    int DeletedCount,
    int LockedCount,
    int PermissionDeniedCount,
    int OtherFailureCount,
    int PendingRebootCount)
{
    public int TotalFailures => LockedCount + PermissionDeniedCount + OtherFailureCount;
    public int SkippedCount { get; init; }
    public string? Detail { get; init; }
    public IReadOnlyList<string>? LockedSamplePaths { get; init; }

    /// <summary>命令式条目「已执行」次数：成功执行的命令/维护操作，不再冒充 DeletedCount</summary>
    public int ExecutedCount { get; init; }

    /// <summary>结构化计数（替代旧 Detail 文本「已处理只读文件 N 个；保留受保护路径 M 个」，聚合时相加）</summary>
    public int ReadOnlyDeletedCount { get; init; }
    public int ProtectedKeptCount { get; init; }

    /// <summary>保留的目录重解析点个数（提示信息，不计入失败）</summary>
    public int LinkedKeptCount { get; init; }

    /// <summary>尝试登记「重启后删除」被系统拒绝的次数（常见为非管理员无法写 PendingFileRenameOperations），不与「被占用」混计</summary>
    public int RebootScheduleFailedCount { get; init; }

    /// <summary>完整的被占用文件清单（封顶 2000 条），供上层一键登记「重启后删除」</summary>
    public IReadOnlyList<string>? LockedPaths { get; init; }

    /// <summary>按目录聚合的失败分组，供日志与界面做可读汇总</summary>
    public IReadOnlyList<FailureGroup>? FailureGroups { get; init; }

    private const int MaxDetailLength = 600;
    private const int MaxLockedPathList = 2000;

    public static CleanResult operator +(CleanResult a, CleanResult b)
    {
        List<string>? locked = null;
        if (a.LockedSamplePaths is { Count: > 0 } || b.LockedSamplePaths is { Count: > 0 })
        {
            locked = [];
            if (a.LockedSamplePaths != null)
                foreach (var p in a.LockedSamplePaths)
                    if (locked.Count < 16) locked.Add(p);
            if (b.LockedSamplePaths != null)
                foreach (var p in b.LockedSamplePaths)
                    if (locked.Count < 16 && !locked.Contains(p, StringComparer.OrdinalIgnoreCase)) locked.Add(p);
        }

        List<string>? lockedFull = null;
        if (a.LockedPaths is { Count: > 0 } || b.LockedPaths is { Count: > 0 })
        {
            lockedFull = [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in (a.LockedPaths ?? []).Concat(b.LockedPaths ?? []))
                if (lockedFull.Count < MaxLockedPathList && seen.Add(p))
                    lockedFull.Add(p);
        }

        return new(
            a.FreedBytes + b.FreedBytes,
            a.DeletedCount + b.DeletedCount,
            a.LockedCount + b.LockedCount,
            a.PermissionDeniedCount + b.PermissionDeniedCount,
            a.OtherFailureCount + b.OtherFailureCount,
            a.PendingRebootCount + b.PendingRebootCount)
        {
            SkippedCount = a.SkippedCount + b.SkippedCount,
            ExecutedCount = a.ExecutedCount + b.ExecutedCount,
            ReadOnlyDeletedCount = a.ReadOnlyDeletedCount + b.ReadOnlyDeletedCount,
            ProtectedKeptCount = a.ProtectedKeptCount + b.ProtectedKeptCount,
            LinkedKeptCount = a.LinkedKeptCount + b.LinkedKeptCount,
            RebootScheduleFailedCount = a.RebootScheduleFailedCount + b.RebootScheduleFailedCount,
            Detail = MergeDetail(a.Detail, b.Detail),
            LockedSamplePaths = locked,
            LockedPaths = lockedFull,
            FailureGroups = MergeFailureGroups(a.FailureGroups, b.FailureGroups)
        };
    }

    private static string? MergeDetail(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a)) return b;
        if (string.IsNullOrEmpty(b)) return a;
        if (string.Equals(a, b, StringComparison.Ordinal)) return a;
        var merged = $"{a}；{b}";
        return merged.Length <= MaxDetailLength ? merged : merged[..MaxDetailLength] + "…";
    }

    private static IReadOnlyList<FailureGroup>? MergeFailureGroups(IReadOnlyList<FailureGroup>? a, IReadOnlyList<FailureGroup>? b)
    {
        if (a is not { Count: > 0 }) return b;
        if (b is not { Count: > 0 }) return a;
        var order = new List<(FailureKind Kind, string Directory)>();
        var counts = new Dictionary<(FailureKind, string), int>();
        var samples = new Dictionary<(FailureKind, string), List<string>>();
        foreach (var group in a.Concat(b))
        {
            var key = (group.Kind, group.Directory);
            if (!samples.TryGetValue(key, out var list))
            {
                counts[key] = 0;
                samples[key] = list = [];
                order.Add(key);
            }
            counts[key] += group.Count;
            foreach (var s in group.Samples)
                if (list.Count < 3 && !list.Contains(s, StringComparer.OrdinalIgnoreCase))
                    list.Add(s);
        }
        return order.Select(k => new FailureGroup(k.Kind, k.Directory, counts[k], samples[k].ToArray())).ToArray();
    }
}

internal enum BaseFolder
{
    LocalAppData,
    AppData,
    LocalLow,
    Windows,
    UserProfile,
    ProgramData,
    DriveRoot
}

public class CacheItem
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "其他";
    public string Path { get; set; } = "";
    public string Desc { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool Exists { get; set; }
    public bool Checked { get; set; }
    public RiskLevel Risk { get; set; } = RiskLevel.Safe;
    public bool SizeIncompleteOverride { get; set; }
    public bool SizeIncomplete => SizeIncompleteOverride || CacheScanner.IncompleteSizes.ContainsKey(Path);
    public List<string>? GuardProcesses { get; set; }
    public bool AllowCrossDrive { get; set; }
    public bool NeverAutoCheck { get; set; }
    public string? RuleCleanMode { get; set; }
    internal Winapp2Rule? Winapp2 { get; set; }
    internal SqliteTarget? SqliteTarget { get; set; }
}

internal sealed class ScanContext
{
    public string LocalAppData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public string AppData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public string UserProfile { get; } = Environment.GetEnvironmentVariable("USERPROFILE")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string LocalLow { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow");
    public string WindowsDir { get; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public string ProgramData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
}

public static class CacheScanner
{
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> IncompleteSizes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<CancellationToken> ScanToken = new();
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    internal static readonly string SysRoot = InitSysRoot();
    internal static readonly char SysDriveLetter = SysRoot[0];

    public static bool DryRun { get; set; }

    private static string InitSysRoot()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        return string.IsNullOrEmpty(root) ? @"C:\" : root.ToUpperInvariant();
    }

    private static readonly HashSet<string> CacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache", "caches", "cached", "cache2",
        "temp", "tmp",
        "log", "logs",
        "gpucache", "code cache",
        "crashdumps", "minidump"
    };

    private static readonly HashSet<string> SkipRoots = BuildSkipRoots();

    private static HashSet<string> BuildSkipRoots()
    {
        var root = SysRoot.TrimEnd('\\');
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(root, "Windows"),
            Path.Combine(root, "Program Files"),
            Path.Combine(root, "Program Files (x86)"),
            Path.Combine(root, "ProgramData"),
            Path.Combine(root, "System Volume Information"),
            Path.Combine(root, "$Recycle.Bin"),
            Path.Combine(root, "$Windows.~WS"),
            Path.Combine(root, "$Windows.~BT"),
            Path.Combine(root, "Recovery"),
            Path.Combine(root, "Intel"),
            Path.Combine(root, "PerfLogs")
        };
    }

    private static readonly HashSet<string> SkipDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg",
        "node_modules", "venv", ".venv", "env", ".env",
        "bin", "obj", "build", "dist", "target", "out",
        "site-packages", "lib", ".vs", ".vscode", ".idea",
        "packages", ".nuget"
    };

    private const long MinReportSize = 1024 * 1024;
    private const long MinProfileCacheSize = 5 * 1024 * 1024;
    private const int MaxDepth = 8;
    private static readonly string[] ValidPipCacheKeywords = ["pip", "cache", "pypa"];

    public static List<CacheItem> ScanAll(
        IProgress<(int current, int total, string name)>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<CacheItem>? onItem = null)
    {
        ScanToken.Value = cancellationToken;
        IncompleteSizes.Clear();
        // 每条规则量完就回调一次，界面逐条上屏；整轮扫完再一次性显示会让首屏空白一两分钟，像卡死
        var items = new List<CacheItem>();
        void Emit(CacheItem item) { items.Add(item); onItem?.Report(item); }
        // Windows.old 常常几十万文件、要十几到几十秒：一开始就丢到后台量，轮到这条规则时直接取结果
        Task<(long Bytes, bool Complete)>? remnantTask = null;
        if (UpgradeRemnantRoots().Any(Directory.Exists))
            remnantTask = Task.Run(() => MeasureUpgradeRemnants(UpgradeRemnantRoots(), cancellationToken), cancellationToken);
        var ctx = new ScanContext();
        var condaCandidates = GetCondaPkgsCandidates();
        int total = CleaningRules.All.Count + condaCandidates.Count;
        int current = 0;

        ScanDiagnostics.NextStage("KnownRules");
        foreach (var rule in CleaningRules.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current++;
            progress?.Report((current, total, rule.Name));

            var item = new CacheItem
            {
                Name = rule.Name,
                Category = CleaningRules.InferCategory(rule),
                Desc = rule.Desc,
                Risk = rule.Risk,
                GuardProcesses = rule.GuardProcesses is { Count: > 0 } ? [.. rule.GuardProcesses] : null,
                NeverAutoCheck = rule.NeverAutoCheck || AppSettings.NeverAutoCheckNames.Contains(rule.Name),
                RuleCleanMode = rule.Clean
            };

            try
            {
                if (rule.Kind == "special")
                {
                    switch (rule.Name)
                    {
                        case "pip 缓存":
                        {
                            var pipPath = ResolvePipCache();
                            if (pipPath != null && !AppSettings.IsExcluded(pipPath))
                            {
                                item.Path = pipPath;
                                item.AllowCrossDrive = !pipPath.StartsWith(SysRoot, StringComparison.OrdinalIgnoreCase);
                                item.Exists = Directory.Exists(pipPath);
                                if (item.Exists) item.SizeBytes = SumFiles(pipPath);
                            }
                            break;
                        }
                        case "DNS 解析缓存":
                            item.Path = "（命令式清理）";
                            item.Exists = true;
                            break;
                        case "系统还原点（卷影副本）":
                        {
                            var (usedBytes, ok) = QueryShadowStorageUsed();
                            item.Path = "（命令式清理）";
                            item.Exists = ok && usedBytes > 0;
                            item.SizeBytes = usedBytes;
                            break;
                        }
                        case "Windows 升级残留":
                        {
                            // 系统盘根的升级残留（$WINDOWS.~BT 常达数十 GB）必须实测，不能显示 0 B 盲区；
                            // 不可读（如需管理员）时标 SizeIncomplete，让上层提示统计不完整
                            var roots = UpgradeRemnantRoots().ToList();
                            var (remnantBytes, remnantComplete) = remnantTask is not null
                                ? remnantTask.GetAwaiter().GetResult()
                                : MeasureUpgradeRemnants(roots, cancellationToken);
                            LastUpgradeRemnantBytes = remnantBytes;
                            item.Path = string.Join(" · ", roots.Where(Directory.Exists).Select(path => path.TrimEnd('\\')));
                            item.Exists = remnantBytes > 0;
                            item.SizeBytes = remnantBytes;
                            item.SizeIncompleteOverride = !remnantComplete;
                            break;
                        }
                    }

                    Emit(item);
                    continue;
                }

                string? resolved = rule.Kind == "file"
                    ? CombineBase(rule.Path, rule.Base, ctx)
                    : ResolvePath(rule.Path, rule.Base, ctx);

                if (resolved != null && !AppSettings.IsExcluded(resolved))
                {
                    if (rule.Clean != "reportOnly" && PathProtection.IsProtectedOrLinked(resolved))
                    {
                        Emit(item);
                        continue;
                    }

                    item.Path = resolved;
                    item.Exists = rule.Kind == "file" ? File.Exists(resolved) : Directory.Exists(resolved);
                    if (item.Exists)
                    {
                        if (rule.Kind == "file")
                        {
                            item.SizeBytes = new FileInfo(resolved).Length;
                        }
                        else if (rule.SkipSize)
                        {
                            item.SizeBytes = 0;
                        }
                        else if (IsTempRetentionItem(rule.Name))
                        {
                            DateTime? cutoff = GetTempRetentionCutoff();
                            item.SizeBytes = SumFilesFiltered(resolved, "*", SearchOption.AllDirectories, cutoff);
                            if (AppSettings.TempRetentionDays == 0)
                                item.Desc = "系统与用户临时文件（当前设置：清理全部未占用临时文件）";
                            else
                                item.Desc = $"系统与用户临时文件（当前设置：仅清理超过 {AppSettings.TempRetentionDays} 天的临时文件，可在设置中调整）";
                        }
                        else if (rule.FilesPatterns is { Count: > 0 })
                        {
                            DateTime? cutoff = rule.MinAgeDays > 0 ? DateTime.Now.AddDays(-rule.MinAgeDays) : null;
                            var searchOpt = rule.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                            foreach (var pattern in rule.FilesPatterns)
                                item.SizeBytes += SumFilesFiltered(resolved, pattern, searchOpt, cutoff);
                        }
                        else if (rule.MinAgeDays > 0)
                        {
                            var cutoff = DateTime.Now.AddDays(-rule.MinAgeDays);
                            item.SizeBytes = SumFilesFiltered(resolved, "*", SearchOption.AllDirectories, cutoff);
                        }
                        else
                        {
                            item.SizeBytes = SumFiles(resolved);
                        }
                    }
                }

                if ((rule.Kind == "file" || rule.FilesPatterns is { Count: > 0 } || rule.MinAgeDays > 0 || IsTempRetentionItem(rule.Name))
                    && item.Exists && item.SizeBytes == 0)
                    item.Exists = false;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.WriteLine($"扫描 {rule.Name} 失败: {ex.Message}");
                item.Path = "";
            }

            Emit(item);
        }

        ScanDiagnostics.NextStage("ScanCondaPkgs");
        ScanCondaPkgs(items, condaCandidates, progress, ref current, ref total, cancellationToken, onItem);

        ScanDiagnostics.NextStage("ScanUpdaterCaches");
        ScanUpdaterCaches(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanGithubDesktopOldVersions");
        ScanGithubDesktopOldVersions(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanSquirrelOldVersions");
        ChromiumAutoScanner.ScanSquirrelOldVersions(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanWeChatCache");
        ScanWeChatCache(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanAdobeRecoveryCaches");
        ScanAdobeRecoveryCaches(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanBrowserProfileCaches");
        ChromiumAutoScanner.ScanBrowsers(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanDoubaoCaches");
        ChromiumAutoScanner.ScanDoubao(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanElectronAndWebView2");
        ChromiumAutoScanner.ScanAllElectronAndWebView2(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanFirefoxCaches");
        ScanFirefoxCaches(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanUwpCacheFamilies");
        ScanUwpCacheFamilies(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanJetBrains");
        ScanJetBrains(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanCodexOldVersions");
        ScanCodexOldVersions(items, ctx, progress, ref current, ref total, cancellationToken);
        ScanClaudeCodeOldVersions(items, ctx, progress, ref current, ref total);

        ScanDiagnostics.NextStage("ScanGeminiOldVersions");
        ScanGeminiOldVersions(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanLeftoverTraces");
        ScanLeftoverTraces(items, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanDockerWsl");
        ScanDockerWsl(items, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanSqliteCompact");
        SqliteCompactor.ScanTargets(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanWinapp2");
        items.AddRange(Winapp2Importer.ScanActive(BuildKnownPathsSet(items), progress, ref current, ref total, cancellationToken));

        ScanDiagnostics.NextStage("ScanUnknownAgentHomes");
        ScanUnknownAgentHomes(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanProjectArtifacts");
        ScanProjectArtifacts(items, ctx, progress, ref current, ref total, cancellationToken);

        ScanDiagnostics.NextStage("ScanOrphanTempFiles");
        ScanOrphanTempFiles(items, progress, ref current, ref total, cancellationToken);

        DeduplicateByPath(items);
        return items;
    }

    private static void DeduplicateByPath(List<CacheItem> items)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count;)
        {
            var it = items[i];
            if (!it.Exists || string.IsNullOrEmpty(it.Path)
                || it.Path.StartsWith("（命令式清理）", StringComparison.Ordinal)
                || it.Path.StartsWith("（Winapp2", StringComparison.Ordinal)
                || it.SqliteTarget != null)
            {
                i++;
                continue;
            }
            string key;
            try { key = Path.GetFullPath(it.Path).TrimEnd('\\'); }
            catch { i++; continue; }
            if (seenPaths.Add(key)) i++;
            else items.RemoveAt(i);
        }
    }

    private static bool IsTempRetentionItem(string name) =>
        name is "Windows 临时文件" or "系统临时文件";

    private static DateTime? GetTempRetentionCutoff() =>
        AppSettings.TempRetentionDays <= 0 ? null : DateTime.Now.AddDays(-AppSettings.TempRetentionDays);

    private static string CombineBase(string relativePath, BaseFolder baseFolder, ScanContext ctx) =>
        baseFolder switch
        {
            BaseFolder.LocalAppData => Path.Combine(ctx.LocalAppData, relativePath),
            BaseFolder.AppData => Path.Combine(ctx.AppData, relativePath),
            BaseFolder.LocalLow => Path.Combine(ctx.LocalLow, relativePath),
            BaseFolder.Windows => Path.Combine(ctx.WindowsDir, relativePath),
            BaseFolder.UserProfile => Path.Combine(ctx.UserProfile, relativePath),
            BaseFolder.ProgramData => Path.Combine(ctx.ProgramData, relativePath),
            _ => Path.Combine(SysRoot, relativePath)
        };

    private static string? ResolvePath(string relativePath, BaseFolder baseFolder, ScanContext ctx)
    {
        var full = CombineBase(relativePath, baseFolder, ctx);
        return baseFolder switch
        {
            BaseFolder.Windows or BaseFolder.ProgramData or BaseFolder.DriveRoot or BaseFolder.LocalLow =>
                Directory.Exists(full) ? full : null,
            _ => full
        };
    }

    private static string? ResolvePipCache()
    {
        try
        {
            var command = RunCommandOutput("pip", "cache dir", 5000);
            string output = command.Output.Trim();
            if (!command.Ok || string.IsNullOrEmpty(output) || !Directory.Exists(output))
                return null;
            var normalized = output.Replace('/', '\\').ToLowerInvariant();
            return ValidPipCacheKeywords.Any(k => normalized.Contains(k)) ? output : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"获取 pip 缓存路径失败: {ex.Message}");
            return null;
        }
    }

    private static List<string> GetCondaPkgsCandidates()
    {
        var candidates = new List<string>();
        var (ok, output) = RunCommandOutput("conda", "info --base", 8_000);
        if (ok)
        {
            var baseDir = output.Trim().Trim('"');
            if (baseDir.Length > 0 && Directory.Exists(baseDir))
                candidates.Add(Path.Combine(baseDir, "pkgs"));
        }

        foreach (var baseDir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                     SysRoot.TrimEnd('\\')
                 })
        {
            if (string.IsNullOrEmpty(baseDir)) continue;
            foreach (var name in new[] { "anaconda3", "miniconda3", "Miniconda3", "Anaconda3", "miniforge3", "mambaforge" })
                candidates.Add(Path.Combine(baseDir, name, "pkgs"));
        }

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanCondaPkgs(
        List<CacheItem> items,
        List<string> candidates,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken,
        IProgress<CacheItem>? onItem)
    {
        int found = 0;
        foreach (var condaPath in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current++;
            if (!Directory.Exists(condaPath) || AppSettings.IsExcluded(condaPath)) continue;

            long size = SumFiles(condaPath);
            if (size < MinReportSize) continue;

            found++;
            string itemName = found == 1 ? "Conda 包缓存" : $"Conda 包缓存 ({Path.GetFileName(Path.GetDirectoryName(condaPath))})";
            progress?.Report((current, total, itemName));
            var condaItem = new CacheItem
            {
                Name = itemName,
                Category = "开发与AI",
                Path = condaPath,
                Desc = "Anaconda/Miniconda/Miniforge 包缓存目录，优先使用 conda clean 清理",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = size,
                AllowCrossDrive = true
            };
            items.Add(condaItem);
            onItem?.Report(condaItem);
        }
    }

    public static long SumFiles(string path, string pattern = "*", SearchOption searchOption = SearchOption.AllDirectories) =>
        SumFilesFiltered(path, pattern, searchOption, null);

    internal static long SumFilesFiltered(string path, string pattern, SearchOption searchOption, DateTime? cutoff)
    {
        using var metric = ScanDiagnostics.SizeQuery(path, pattern, searchOption);
        if (!Directory.Exists(path)) return 0;
        var result = FileCleaner.MeasureFilesFiltered(path, pattern, searchOption == SearchOption.AllDirectories, cutoff, ScanToken.Value);
        if (!result.Complete) IncompleteSizes.TryAdd(path, 0);
        return result.Bytes;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        int unitIndex = 0;
        double size = bytes;
        while (size >= 1024 && unitIndex < SizeUnits.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }
        return $"{size:F2} {SizeUnits[unitIndex]}";
    }

    public static CleanResult CleanItem(CacheItem item, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long originalSize = item.SizeBytes;
        CleanResult result;
        try { result = CleanItemCore(item, progress, cancellationToken); }
        catch (CleaningCancelledException ex)
        {
            if (!DryRun) item.SizeBytes = Math.Max(0, originalSize - ex.Partial.FreedBytes);
            throw;
        }

        if (!DryRun && result.LockedCount > 0 && result.LockedSamplePaths is { Count: > 0 })
        {
            var lockers = ProcessLockDetector.FindLockingProcesses(result.LockedSamplePaths);
            if (lockers.Count > 0)
            {
                var names = string.Join("、", lockers.Select(l => l.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4));
                var lockHint = $"占用进程：{names}";
                result = result with
                {
                    Detail = string.IsNullOrEmpty(result.Detail) ? lockHint : $"{result.Detail}；{lockHint}"
                };
            }
        }

        if (!DryRun && result.SkippedCount == 0 && result.FreedBytes > 0)
            item.SizeBytes = Math.Max(0, originalSize - result.FreedBytes);

        var rule = CleaningRules.Find(item.Name);
        bool skipPostMeasure = DryRun
            || result.SkippedCount > 0
            || !Directory.Exists(item.Path)
            || rule?.SkipSize == true
            || item.Name == "Windows 组件存储 (WinSxS)"
            || item.Name.StartsWith("UWP ", StringComparison.Ordinal)
            || item.Name.Contains("旧版本", StringComparison.Ordinal)
            || item.Winapp2 != null
            || item.SqliteTarget != null;

        if (!skipPostMeasure)
        {
            try
            {
                if (IsTempRetentionItem(item.Name))
                {
                    var rem = FileCleaner.MeasureFilesFiltered(item.Path, "*", true, GetTempRetentionCutoff(), cancellationToken);
                    if (rem.Complete) item.SizeBytes = rem.Bytes;
                }
                else if (rule?.FilesPatterns is { Count: > 0 })
                {
                    DateTime? cutoff = rule.MinAgeDays > 0 ? DateTime.Now.AddDays(-rule.MinAgeDays) : null;
                    long remBytes = 0;
                    bool complete = true;
                    foreach (var p in rule.FilesPatterns)
                    {
                        var r = FileCleaner.MeasureFilesFiltered(item.Path, p, rule.Recursive, cutoff, cancellationToken);
                        remBytes += r.Bytes;
                        if (!r.Complete) complete = false;
                    }
                    if (complete) item.SizeBytes = remBytes;
                }
                else
                {
                    var remaining = FileCleaner.Measure(item.Path, cancellationToken);
                    if (remaining.Complete) item.SizeBytes = remaining.Bytes;
                }
            }
            catch (OperationCanceledException) { throw new CleaningCancelledException(result, cancellationToken); }
        }

        return result;
    }

    public static bool CanClean(CacheItem item) =>
        !item.Name.StartsWith("未收录工具目录", StringComparison.Ordinal)
        && !item.Name.EndsWith("（用户数据）", StringComparison.Ordinal)
        && item.RuleCleanMode != "reportOnly"
        && CleaningRules.Find(item.Name)?.Clean != "reportOnly";

    private static CleanResult CleanItemCore(CacheItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!CanClean(item))
            return new CleanResult { SkippedCount = 1, Detail = "只读报告或受保护路径，未执行清理" };

        if (!string.IsNullOrEmpty(item.Path) && (Directory.Exists(item.Path) || File.Exists(item.Path)))
        {
            if (AppSettings.IsExcluded(item.Path))
                return new CleanResult { SkippedCount = 1, Detail = "位于用户排除列表，已跳过" };
            if (PathProtection.IsProtectedOrLinked(item.Path))
                return new CleanResult { SkippedCount = 1, Detail = "保留受保护路径或目录链接" };
        }

        var rule = CleaningRules.Find(item.Name);

        var guardList = MergeGuardProcesses(item.GuardProcesses, rule?.GuardProcesses);
        if (guardList.Count > 0)
        {
            var runningSet = ProcessLockDetector.GetRunningProcessNames();
            var running = guardList.Where(p => runningSet.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (running.Count > 0)
            {
                progress?.Report($"跳过 {item.Name}（{string.Join("、", running)} 正在运行）");
                CleanLog.NoteFailure($"进程运行中跳过 [{string.Join("、", running)}]: {item.Path}");
                return new CleanResult { SkippedCount = 1, Detail = $"正在运行：{string.Join("、", running)}" };
            }
        }

        if (item.SqliteTarget != null)
            return SqliteCompactor.Vacuum(item.SqliteTarget.DbPath, cancellationToken);

        if (item.Winapp2 != null)
            return Winapp2Importer.Clean(item.Winapp2, cancellationToken, progress);

        if (item.Name == "DNS 解析缓存")
            return FlushDnsCache(cancellationToken);

        if (item.Name == "系统还原点（卷影副本）")
            return ShrinkShadowStorage(item, progress, cancellationToken);

        if (item.Name == "Windows 升级残留")
            return CleanUpgradeRemnants(progress, cancellationToken);

        // WinSxS 走 DISM 官方维护入口而非普通目录删除：精确匹配系统 WinSxS 根时在目录级路径校验之前分发，
        // 否则会被 PathSafety 的 CriticalExactOrSubtreeDeny 永远拦截（其它路径不受影响，校验规则本身不变宽）
        if (item.Name == "Windows 组件存储 (WinSxS)" && IsWinSxsRootPath(item.Path))
            return RunComponentCleanup(item, progress, cancellationToken);

        if (item.Name == "遗留性能追踪会话")
            return CleanLeftoverTraces(cancellationToken);

        if (item.Name == "散落临时文件")
            return CleanOrphanTempFiles(cancellationToken);

        if (item.Name.StartsWith("[空间分析] ", StringComparison.Ordinal))
            return AdHocCleaner.CleanItem(item, progress, cancellationToken);

        if (item.Name.StartsWith("[项目] ", StringComparison.Ordinal))
        {
            if (!PathSafety.IsSafeToClean(item.Path, allowCrossDrive: true))
                return new CleanResult { SkippedCount = 1, Detail = "路径未通过安全校验" };
            if (Directory.Exists(item.Path)) return CleanDirectory(item.Path, cancellationToken, progress);
            if (File.Exists(item.Path)) return CleanSingleFile(item.Path);
            return default;
        }

        if (item.Name == "Docker 未使用数据")
            return CleanDockerPrune(progress, cancellationToken);

        if (item.Name == "WSL/Docker 虚拟磁盘")
            return CleanWslVhdx(progress, cancellationToken);

        if (item.Name.StartsWith("UWP ", StringComparison.Ordinal))
            return CleanUwpCacheFamily(item, cancellationToken);

        if (item.RuleCleanMode == "keepNewestVersionFiles")
            return CleanKeepNewestFiles(item.Path, cancellationToken);
        if ((item.Name.StartsWith("Codex", StringComparison.Ordinal) && item.Name.EndsWith(" 旧版本", StringComparison.Ordinal))
            || item.Name == "Claude Code 旧版本")
            return CleanKeepNewest(item.Path, cancellationToken);

        if (item.Name == "Gemini 桌面 旧版本" || item.RuleCleanMode == "keepNewestSemver")
            return CleanSemverKeepNewest(item.Path, cancellationToken);

        if (!item.Exists || string.IsNullOrEmpty(item.Path) ||
            (!Directory.Exists(item.Path) && !File.Exists(item.Path)))
            return default;

        // 普通路径条目扫描时统计完整且为 0 B：遍历清理是徒劳的 I/O，直接诚实标记「无需处理」
        // （命令式条目、具名特例、reportOnly 已在上方提前返回；统计不完整的仍照常清理）
        if (item.Exists && item.SizeBytes == 0 && !item.SizeIncomplete && item.Name != "Windows 组件存储 (WinSxS)")
            return new CleanResult { SkippedCount = 1, Detail = "扫描时为空，无需处理" };

        if (!PathSafety.IsSafeToClean(item.Path, item.AllowCrossDrive))
        {
            Debug.WriteLine($"路径安全校验失败，跳过清理: {item.Path}");
            CleanLog.NoteFailure($"路径安全校验拒绝: {item.Path}");
            return new CleanResult { SkippedCount = 1, Detail = "路径未通过安全校验" };
        }

        if (rule?.Kind == "file" || (File.Exists(item.Path) && !Directory.Exists(item.Path)))
            return CleanSingleFile(item.Path);

        if (rule?.FilesPatterns is { Count: > 0 })
        {
            CleanResult patternTotal = default;
            foreach (var pattern in rule.FilesPatterns)
            {
                patternTotal += rule.MinAgeDays > 0
                    ? CleanOldFiles(item.Path, pattern, rule.MinAgeDays, rule.Recursive, cancellationToken)
                    : CleanFiles(item.Path, pattern, rule.Recursive, cancellationToken);
            }

            if (patternTotal.FreedBytes > 0 && !DryRun)
            {
                item.SizeBytes = Math.Max(0, item.SizeBytes - patternTotal.FreedBytes);
                if (item.SizeBytes == 0) item.Exists = false;
            }
            return patternTotal;
        }

        if (rule?.Clean == "command" && !string.IsNullOrWhiteSpace(rule.Command))
        {
            if (DryRun)
            {
                progress?.Report($"预览模式：跳过执行 {rule.Command}");
                return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
            }

            long before = Directory.Exists(item.Path) ? SumFiles(item.Path) : 0;
            progress?.Report($"正在执行 {rule.Command} ...");
            var (ok, output) = RunCommandOutput("cmd", $"/d /s /c \"{rule.Command}\"", rule.CommandTimeoutMs, cancellationToken, progress);
            if (!ok)
            {
                CleanLog.NoteFailure($"命令清理失败 [{rule.Command}]: {output.Trim()}");
                return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = Truncate(output.Trim(), 120) };
            }

            long freed = 0;
            if (Directory.Exists(item.Path))
            {
                long after = SumFiles(item.Path);
                freed = Math.Max(0, before - after);
                item.SizeBytes = after;
            }
            return new CleanResult(freed, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        }

        CleanResult result = item.Name switch
        {
            "pip 缓存" => CleanPipCache(item, progress, cancellationToken),
            "Windows 临时文件" => CleanTempFiles(item.Path, cancellationToken),
            "系统临时文件" => CleanTempFiles(item.Path, cancellationToken),
            "系统内存转储" => CleanSingleFile(item.Path),
            "GitHub Desktop 旧版本" => CleanGithubDesktopOldVersions(item.Path, cancellationToken),
            "回收站" => CleanRecycleBin(cancellationToken),
            "Windows 更新下载缓存" => CleanWindowsUpdateCache(item.Path, progress, cancellationToken),
            "Delivery Optimization 缓存" => CleanDeliveryOptimizationCache(item, progress, cancellationToken),
            "Windows 组件存储 (WinSxS)" => RunComponentCleanup(item, progress, cancellationToken),
            _ when rule?.MinAgeDays > 0 => CleanOldFiles(item.Path, "*", rule.MinAgeDays, true, cancellationToken),
            _ => CleanDirectory(item.Path, cancellationToken, progress),
        };

        if (!DryRun && result.FreedBytes > 0)
        {
            item.SizeBytes = Math.Max(0, item.SizeBytes - result.FreedBytes);
            if (item.SizeBytes == 0) item.Exists = false;
        }

        return result;
    }

    internal static List<string> MergeGuardProcesses(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        var list = new List<string>();
        if (a != null)
            foreach (var p in a)
                if (!string.IsNullOrWhiteSpace(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        if (b != null)
            foreach (var p in b)
                if (!string.IsNullOrWhiteSpace(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        return list;
    }

    private static CleanResult CleanPipCache(CacheItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        long sizeBefore = item.SizeBytes;
        if (DryRun) return new CleanResult(sizeBefore, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        try
        {
            progress?.Report("正在执行 pip cache purge...");
            var command = RunCommandOutput("pip", "cache purge", 30_000, cancellationToken, progress);
            if (!command.Ok)
                return CleanDirectory(item.Path, cancellationToken, progress);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"pip cache purge 失败: {ex.Message}");
            return CleanDirectory(item.Path, cancellationToken, progress);
        }

        long freed = Math.Max(0, sizeBefore - SumFiles(item.Path));
        return new CleanResult(freed, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
    }

    private static CleanResult CleanTempFiles(string path, CancellationToken cancellationToken) =>
        FileCleaner.Clean(path, "*", true, GetTempRetentionCutoff(), true, cancellationToken);

    private static CleanResult CleanFiles(string path, string pattern, bool recursive = false, CancellationToken cancellationToken = default) =>
        FileCleaner.Clean(path, pattern, recursive, null, false, cancellationToken);

    private static CleanResult CleanSingleFile(string filePath)
    {
        if (!File.Exists(filePath)) return default;
        try
        {
            if (PathProtection.IsProtectedOrLinked(filePath))
                return new CleanResult { SkippedCount = 1, Detail = "保留受保护路径或目录链接" };
            long len = new FileInfo(filePath).Length;
            if (DryRun) return new CleanResult(len, 1, 0, 0, 0, 0);
            FileCleaner.DeleteFile(new FileInfo(filePath));
            return new CleanResult(len, 1, 0, 0, 0, 0);
        }
        catch (IOException ex)
        {
            if ((ex.HResult & 0xffff) is not (32 or 33))
                return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = ex.Message };
            bool canSchedule = !DryRun && AppSettings.EnableRebootDelete;
            if (canSchedule && ScheduleDeleteOnReboot(filePath))
                return new CleanResult(0, 0, 0, 0, 0, 1);
            return new CleanResult(0, 0, 1, 0, 0, 0)
            {
                RebootScheduleFailedCount = canSchedule ? 1 : 0,
                LockedSamplePaths = [filePath],
                LockedPaths = [filePath]
            };
        }
        catch (UnauthorizedAccessException) { return new CleanResult(0, 0, 0, 1, 0, 0); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = ex.Message }; }
    }

    private static CleanResult CleanDirectory(string path, CancellationToken cancellationToken, IProgress<string>? progress = null) =>
        FileCleaner.Clean(path, "*", true, null, true, cancellationToken, progress);

    private static void ScanUpdaterCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(ctx.LocalAppData)) return;
        try
        {
            var updaterDirs = Directory.GetDirectories(ctx.LocalAppData, "*-updater");
            if (updaterDirs.Length == 0) return;

            total += updaterDirs.Length;
            foreach (var dir in updaterDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current++;
                if (AppSettings.IsExcluded(dir) || PathProtection.IsProtectedOrLinked(dir)) continue;
                long size = SumFiles(dir);
                if (size < MinReportSize) continue;
                var displayName = Path.GetFileName(dir).Replace("-updater", "");
                progress?.Report((current, total, displayName + " 更新缓存"));
                items.Add(new CacheItem
                {
                    Name = $"{displayName} 更新缓存",
                    Category = "常用软件",
                    Path = dir,
                    Desc = "应用安装包/更新包缓存，清理后不影响使用",
                    Risk = RiskLevel.Safe,
                    Exists = true,
                    SizeBytes = size
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描更新缓存失败: {ex.Message}"); }
    }

    private static void ScanGithubDesktopOldVersions(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var ghDir = Path.Combine(ctx.LocalAppData, "GitHubDesktop");
        if (!Directory.Exists(ghDir) || AppSettings.IsExcluded(ghDir)) return;

        try
        {
            var versions = new DirectoryInfo(ghDir).GetDirectories("app-*")
                .Select(d => (Dir: d, Ver: Version.TryParse(d.Name["app-".Length..], out var v) ? v : null))
                .Where(t => t.Ver != null)
                .OrderByDescending(t => t.Ver)
                .ToList();
            if (versions.Count <= 1) return;

            total++;
            current++;
            progress?.Report((current, total, "GitHub Desktop 旧版本"));
            long totalSize = 0;
            for (int i = 1; i < versions.Count; i++) totalSize += SumFiles(versions[i].Dir.FullName);
            if (totalSize < MinReportSize) return;

            items.Add(new CacheItem
            {
                Name = "GitHub Desktop 旧版本",
                Category = "开发与AI",
                Path = ghDir,
                Desc = $"GitHub Desktop 旧版本目录（{versions.Count - 1} 个旧版本），按版本号保留最新",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = totalSize,
                GuardProcesses = ["GitHubDesktop"]
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 GitHub Desktop 旧版本失败: {ex.Message}"); }
    }

    private static CleanResult CleanGithubDesktopOldVersions(string path, CancellationToken cancellationToken) =>
        CleanSemverKeepNewest(path, cancellationToken);

    private static void ScanWeChatCache(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var wxRoot = Path.Combine(ctx.UserProfile, "xwechat_files");
        if (!Directory.Exists(wxRoot)) return;

        try
        {
            var userDirs = Directory.GetDirectories(wxRoot, "wxid_*");
            if (userDirs.Length == 0) return;

            total += userDirs.Length;
            foreach (var userDir in userDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current++;
                var cacheDir = Path.Combine(userDir, "cache");
                if (!Directory.Exists(cacheDir) || AppSettings.IsExcluded(cacheDir)) continue;

                long size = SumFiles(cacheDir);
                if (size < MinReportSize) continue;

                var wxid = Path.GetFileName(userDir);
                progress?.Report((current, total, $"微信缓存({wxid})"));
                items.Add(new CacheItem
                {
                    Name = $"微信缓存 ({wxid})",
                    Category = "常用软件",
                    Path = cacheDir,
                    Desc = "微信4.0 缓存目录（聊天记录在 msg，不受影响；守卫进程：Weixin）",
                    Risk = RiskLevel.Safe,
                    Exists = true,
                    SizeBytes = size,
                    GuardProcesses = ["Weixin", "WeChat"]
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描微信缓存失败: {ex.Message}"); }
    }

    private static void ScanAdobeRecoveryCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var adobeRoot = Path.Combine(ctx.AppData, "Adobe");
        if (!Directory.Exists(adobeRoot)) return;

        try
        {
            foreach (var settingsDir in Directory.GetDirectories(adobeRoot, "* Settings"))
            {
                foreach (var langDir in Directory.GetDirectories(settingsDir))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var candidates = new[]
                    {
                        Path.Combine(langDir, "x64", "DataRecovery"),
                        Path.Combine(langDir, "DataRecovery")
                    };
                    foreach (var recoveryDir in candidates)
                    {
                        if (!Directory.Exists(recoveryDir) || AppSettings.IsExcluded(recoveryDir)) continue;
                        long size = SumFiles(recoveryDir);
                        if (size < MinProfileCacheSize) continue;

                        total++;
                        current++;
                        var appName = Path.GetFileName(settingsDir).Replace(" Settings", "");
                        List<string> guards = [];
                        if (appName.Contains("Illustrator", StringComparison.OrdinalIgnoreCase)) guards.Add("Illustrator");
                        else if (appName.Contains("Photoshop", StringComparison.OrdinalIgnoreCase)) guards.Add("Photoshop");
                        else if (appName.Contains("InDesign", StringComparison.OrdinalIgnoreCase)) guards.Add("InDesign");
                        else if (appName.Contains("Premiere", StringComparison.OrdinalIgnoreCase)) guards.Add("Adobe Premiere Pro");

                        progress?.Report((current, total, $"{appName} 恢复快照"));
                        items.Add(new CacheItem
                        {
                            Name = $"{appName} 恢复快照",
                            Category = "常用软件",
                            Path = recoveryDir,
                            Desc = "自动保存的崩溃恢复镜像，清理后未保存文档的恢复数据将丢失（已保存文件不受影响）",
                            Risk = RiskLevel.Warn,
                            Exists = true,
                            SizeBytes = size,
                            GuardProcesses = guards.Count > 0 ? guards : null
                        });
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Adobe 恢复快照失败: {ex.Message}"); }
    }

    private static void ScanFirefoxCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var profilesRoot = Path.Combine(ctx.LocalAppData, @"Mozilla\Firefox\Profiles");
        if (!Directory.Exists(profilesRoot)) return;

        var cacheKinds = new (string Dir, string Suffix, string Desc)[]
        {
            ("cache2", "缓存", "Firefox 磁盘缓存"),
            ("OfflineCache", "离线缓存", "Firefox 离线应用缓存（appCache）"),
            ("jumpListCache", "跳转列表缓存", "Firefox 任务栏跳转列表图标缓存"),
            ("thumbnails", "缩略图缓存", "Firefox 新标签页网站缩略图缓存")
        };

        try
        {
            foreach (var profile in Directory.GetDirectories(profilesRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profileName = Path.GetFileName(profile);
                foreach (var (dir, suffix, desc) in cacheKinds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var cacheDir = Path.Combine(profile, dir);
                    if (!Directory.Exists(cacheDir) || AppSettings.IsExcluded(cacheDir)) continue;

                    long size = SumFiles(cacheDir);
                    if (size < MinProfileCacheSize) continue;

                    total++;
                    current++;
                    progress?.Report((current, total, $"Firefox {profileName} {suffix}"));
                    items.Add(new CacheItem
                    {
                        Name = $"Firefox {profileName} {suffix}",
                        Category = "浏览器",
                        Path = cacheDir,
                        Desc = $"{desc}，清理后自动重建，不影响登录与书签",
                        Risk = RiskLevel.Safe,
                        Exists = true,
                        SizeBytes = size,
                        GuardProcesses = ["firefox"]
                    });
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Firefox 缓存失败: {ex.Message}"); }
    }

    private static readonly (string RelPath, string Name, string Desc)[] UwpCacheFamilies =
    [
        (@"AC\INetCache", "UWP 网络缓存", "UWP 应用的 WinINet 缓存，跨全部应用包聚合"),
        (@"AC\Temp", "UWP 临时文件", "UWP 应用 AC\\Temp 下的临时文件"),
        (@"TempState", "UWP 临时状态", "UWP 应用包的 TempState 临时状态"),
    ];

    private static void ScanUwpCacheFamilies(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var packagesRoot = Path.Combine(ctx.LocalAppData, "Packages");
        if (!Directory.Exists(packagesRoot)) return;

        try
        {
            foreach (var (relPath, name, desc) in UwpCacheFamilies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long size = 0;
                foreach (var package in Directory.GetDirectories(packagesRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target = Path.Combine(package, relPath);
                    if (Directory.Exists(target)) size += SumFiles(target);
                }

                if (size < MinProfileCacheSize) continue;

                total++;
                current++;
                progress?.Report((current, total, name));
                items.Add(new CacheItem
                {
                    Name = name,
                    Category = "系统与驱动",
                    Path = packagesRoot,
                    Desc = desc,
                    Risk = RiskLevel.Safe,
                    Exists = true,
                    SizeBytes = size
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 UWP 缓存族失败: {ex.Message}"); }
    }

    private static CleanResult CleanUwpCacheFamily(CacheItem item, CancellationToken cancellationToken)
    {
        string? relPath = item.Name switch
        {
            "UWP 网络缓存" => @"AC\INetCache",
            "UWP 临时文件" => @"AC\Temp",
            "UWP 临时状态" => @"TempState",
            _ => null
        };
        if (relPath == null || string.IsNullOrEmpty(item.Path) || !Directory.Exists(item.Path))
            return default;

        CleanResult total = default;
        try
        {
            foreach (var package in Directory.GetDirectories(item.Path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(package, relPath);
                if (Directory.Exists(target)) total += CleanDirectory(target, cancellationToken);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"清理 UWP 缓存族失败: {ex.Message}"); }
        return total;
    }

    private static void ScanCodexOldVersions(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var codexRoot = Path.Combine(ctx.LocalAppData, @"OpenAI\Codex");
        if (!Directory.Exists(codexRoot)) return;

        AddKeepNewestVersionGroup(items, Path.Combine(codexRoot, "bin"), "Codex 主程序", progress, ref current, ref total);

        var runtimesRoot = Path.Combine(codexRoot, "runtimes");
        if (!Directory.Exists(runtimesRoot)) return;

        try
        {
            foreach (var runtime in Directory.GetDirectories(runtimesRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddKeepNewestVersionGroup(items, runtime, $"Codex {Path.GetFileName(runtime)}", progress, ref current, ref total);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Codex 运行时旧版本失败: {ex.Message}"); }
    }

    private static void AddKeepNewestVersionGroup(
        List<CacheItem> items,
        string dirPath,
        string label,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total)
    {
        if (!Directory.Exists(dirPath) || AppSettings.IsExcluded(dirPath)) return;

        try
        {
            var versions = new DirectoryInfo(dirPath).GetDirectories()
                .OrderByDescending(d => d.LastWriteTime)
                .ToList();
            if (versions.Count <= 1) return;

            long oldSize = 0;
            for (int i = 1; i < versions.Count; i++) oldSize += SumFiles(versions[i].FullName);
            if (oldSize < MinProfileCacheSize) return;

            total++;
            current++;
            progress?.Report((current, total, $"{label} 旧版本"));
            items.Add(new CacheItem
            {
                Name = $"{label} 旧版本",
                Category = "开发与AI",
                Path = dirPath,
                Desc = "自更新遗留的旧版本目录（保留最新），清理后不影响使用",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = oldSize
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描旧版本目录失败 {dirPath}: {ex.Message}"); }
    }

    /// <summary>Claude Code 的版本是单文件可执行程序（versions\2.1.355），按版本号保留最新、清理旧版本文件。</summary>
    private static void ScanClaudeCodeOldVersions(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total)
    {
        var root = Path.Combine(ctx.UserProfile, @".local\share\claude\versions");
        if (!Directory.Exists(root) || AppSettings.IsExcluded(root)) return;
        try
        {
            var versions = new DirectoryInfo(root).GetFiles()
                .Select(f => (File: f, Ver: Version.TryParse(f.Name, out var v) ? v : null))
                .Where(t => t.Ver != null)
                .OrderByDescending(t => t.Ver)
                .ToList();
            if (versions.Count <= 1) return;
            long oldSize = versions.Skip(1).Sum(t => t.File.Length);
            if (oldSize < MinProfileCacheSize) return;
            total++;
            current++;
            progress?.Report((current, total, "Claude Code 旧版本"));
            items.Add(new CacheItem
            {
                Name = "Claude Code 旧版本",
                Category = "开发与AI",
                Path = root,
                Desc = $"自更新遗留的 {versions.Count - 1} 个旧版本可执行文件（按版本号保留最新），清理后不影响使用",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = oldSize,
                RuleCleanMode = "keepNewestVersionFiles"
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Claude Code 旧版本失败: {ex.Message}"); }
    }

    private static CleanResult CleanKeepNewestFiles(string dirPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(dirPath)) return default;
        CleanResult total = default;
        try
        {
            var files = new DirectoryInfo(dirPath).GetFiles()
                .Select(f => (File: f, Ver: Version.TryParse(f.Name, out var v) ? v : null))
                .Where(t => t.Ver != null)
                .OrderByDescending(t => t.Ver)
                .ToList();
            foreach (var (file, _) in files.Skip(1))
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += CleanSingleFile(file.FullName);
            }
        }
        catch (OperationCanceledException) { throw; }
        return total;
    }

    private static CleanResult CleanKeepNewest(string dirPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(dirPath)) return default;
        return CleanVersionDirectories(new DirectoryInfo(dirPath).GetDirectories()
            .OrderByDescending(d => d.LastWriteTime).Select(d => d.FullName).ToList(), cancellationToken);
    }

    private static void ScanGeminiOldVersions(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var geminiRoot = Path.Combine(ctx.LocalAppData, @"Google\Gemini");
        if (!Directory.Exists(geminiRoot) || AppSettings.IsExcluded(geminiRoot)) return;

        try
        {
            var versions = new DirectoryInfo(geminiRoot).GetDirectories("app-*")
                .Select(d => (Dir: d, Ver: Version.TryParse(d.Name["app-".Length..], out var v) ? v : null))
                .Where(t => t.Ver != null)
                .OrderByDescending(t => t.Ver)
                .ToList();
            if (versions.Count <= 1) return;

            cancellationToken.ThrowIfCancellationRequested();
            long oldSize = 0;
            for (int i = 1; i < versions.Count; i++) oldSize += SumFiles(versions[i].Dir.FullName);
            if (oldSize < MinProfileCacheSize) return;

            total++;
            current++;
            progress?.Report((current, total, "Gemini 桌面 旧版本"));
            items.Add(new CacheItem
            {
                Name = "Gemini 桌面 旧版本",
                Category = "开发与AI",
                Path = geminiRoot,
                Desc = $"自更新遗留的 {versions.Count - 1} 个旧版本目录（按版本号保留最新），清理后不影响使用",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = oldSize,
                GuardProcesses = ["Gemini"],
                RuleCleanMode = "keepNewestSemver"
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Gemini 旧版本失败: {ex.Message}"); }
    }

    // 传入全部已排序版本目录（含最新项），由 CleanVersionDirectories 统一 Skip(1) 保留最新，避免二次 Skip 漏删
    private static CleanResult CleanSemverKeepNewest(string appRoot, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(appRoot)) return default;
        var sortedVersions = new DirectoryInfo(appRoot).GetDirectories("app-*")
            .Select(d => (Dir: d.FullName, Ver: Version.TryParse(d.Name["app-".Length..], out var v) ? v : null))
            .Where(t => t.Ver != null)
            .OrderByDescending(t => t.Ver)
            .Select(t => t.Dir)
            .ToList();
        if (sortedVersions.Count <= 1) return default;
        return CleanVersionDirectories(sortedVersions, cancellationToken);
    }

    private static CleanResult CleanVersionDirectories(IReadOnlyList<string> versions, CancellationToken cancellationToken)
    {
        CleanResult total = default;
        try
        {
            foreach (var version in versions.Skip(1))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((File.GetAttributes(version) & FileAttributes.ReparsePoint) != 0)
                {
                    CleanLog.NoteFailure($"保留版本目录链接: {version}");
                    continue;
                }
                total += FileCleaner.Clean(version, "*", true, null, true, cancellationToken);
                if (!DryRun)
                {
                    try { Directory.Delete(version, false); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException ex) { CleanLog.NoteFailure($"无法移除版本目录 {version}: {ex.Message}"); }
                }
            }
        }
        catch (CleaningCancelledException ex) { throw new CleaningCancelledException(total + ex.Partial, cancellationToken); }
        catch (OperationCanceledException) { throw new CleaningCancelledException(total, cancellationToken); }
        return total;
    }

    private static CleanResult CleanOldFiles(string path, string pattern, int ageDays, bool recursive = false, CancellationToken cancellationToken = default) =>
        FileCleaner.Clean(path, pattern, recursive, DateTime.Now.AddDays(-ageDays), false, cancellationToken);

    private static CleanResult CleanWindowsUpdateCache(string downloadDir, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        bool wuauservStopped = false;
        bool bitsStopped = false;
        if (!DryRun)
        {
            progress?.Report("正在停止 Windows Update / BITS 服务...");
            wuauservStopped = ServiceHelper.StopIfRunning("wuauserv", 15_000, cancellationToken);
            bitsStopped = ServiceHelper.StopIfRunning("bits", 15_000, cancellationToken);
        }

        CleanResult result;
        try
        {
            result = CleanDirectory(downloadDir, cancellationToken, progress);
        }
        finally
        {
            if (bitsStopped) ServiceHelper.StartServiceBestEffort("bits", 15_000);
            if (wuauservStopped) ServiceHelper.StartServiceBestEffort("wuauserv", 15_000);
        }
        return result;
    }

    private static CleanResult CleanDeliveryOptimizationCache(CacheItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun) return new CleanResult(item.SizeBytes, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        long before = SumFiles(item.Path);
        progress?.Report("正在执行 Delete-DeliveryOptimizationCache ...");
        bool ok = RunCommand("powershell", "-NoProfile -Command \"Delete-DeliveryOptimizationCache -Force\"", 120_000, cancellationToken, progress);
        if (!ok) return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = "Delete-DeliveryOptimizationCache 执行失败" };

        long after = SumFiles(item.Path);
        item.SizeBytes = Math.Max(0, after);
        return new CleanResult(Math.Max(0, before - after), 0, 0, 0, 0, 0) { ExecutedCount = 1 };
    }

    /// <summary>扫描时实测的升级残留体积；预览清理按它计入「预计释放」，不重新遍历几十万文件。</summary>
    internal static long LastUpgradeRemnantBytes;

    private static CleanResult CleanUpgradeRemnants(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun)
        {
            progress?.Report("预览模式：跳过清理 Windows 升级残留");
            return new CleanResult(LastUpgradeRemnantBytes, 0, 0, 0, 0, 0) { ExecutedCount = 1, Detail = "预览模式：跳过清理 Windows 升级残留" };
        }

        progress?.Report("正在清理 Windows 升级残留（Windows.old / $WINDOWS.~BT 等）...");
        long before = MeasureUpgradeRemnants(UpgradeRemnantRoots(), cancellationToken).Bytes;
        CleanResult total = default;
        foreach (var root in UpgradeRemnantRoots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root) || PathProtection.IsProtectedOrLinked(root)) continue;
            // 直接逐文件删除：这些目录都在系统盘根下、Administrators 有完全/修改权限，
            // 不再依赖可能跑几分钟且结果不透明的 cleanmgr；被占用的文件按清理结果如实计数
            total += FileCleaner.Clean(root, "*", true, null, true, cancellationToken, progress);
            try
            {
                if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        long after = MeasureUpgradeRemnants(UpgradeRemnantRoots(), cancellationToken).Bytes;
        long released = Math.Max(0, before - after);
        if (released == 0 && before > 0)
        {
            // 直接删除一个文件也没删掉时退回系统磁盘清理
            progress?.Report("直接清理未释放空间，改为执行 cleanmgr /autoclean（可能需要数分钟）...");
            var (ok, output) = RunExternalCommand("cleanmgr", "/autoclean", 1_800_000, cancellationToken, progress);
            if (!ok)
            {
                string detail = $"cleanmgr /autoclean 执行失败: {Truncate(output.Trim(), 120)}";
                CleanLog.NoteFailure(detail);
                return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = detail };
            }
            after = MeasureUpgradeRemnants(UpgradeRemnantRoots(), cancellationToken).Bytes;
            released = Math.Max(0, before - after);
            total = total with { FreedBytes = released, Detail = released > 0 ? "已通过系统磁盘清理释放升级残留" : "系统磁盘清理已执行但未释放空间" };
            return total;
        }

        return total with
        {
            FreedBytes = released,
            Detail = released > 0
                ? $"已释放升级残留 {FormatSize(released)}" + (after > 0 ? $"，剩余 {FormatSize(after)} 被占用或受保护" : "")
                : "没有可释放的升级残留"
        };
    }

    private static (long UsedBytes, bool Ok) QueryShadowStorageUsed()
    {
        try
        {
            var command = RunCommandOutput("vssadmin", $"list shadowstorage /for={SysDriveLetter}:", 15_000);
            if (!command.Ok) return (0, false);
            var match = Regex.Match(command.Output, @"(\d+(?:[.,]\d+)?)\s*(KB|MB|GB|TB)", RegexOptions.IgnoreCase);
            if (!match.Success) return (0, false);

            double value = double.Parse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            long bytes = match.Groups[2].Value.ToUpperInvariant() switch
            {
                "TB" => (long)(value * 1024L * 1024 * 1024 * 1024),
                "GB" => (long)(value * 1024L * 1024 * 1024),
                "MB" => (long)(value * 1024L * 1024),
                _ => (long)(value * 1024L)
            };
            return (bytes, true);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"查询卷影副本占用失败: {ex.Message}");
            return (0, false);
        }
    }

    private static CleanResult CleanRecycleBin(CancellationToken cancellationToken)
    {
        var binRoot = Path.Combine(SysRoot, "$Recycle.Bin");
        if (!Directory.Exists(binRoot)) return default;

        CleanResult total = default;
        try
        {
            foreach (var sidDir in Directory.GetDirectories(binRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += CleanDirectory(sidDir, cancellationToken);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"清空回收站失败: {ex.Message}"); }
        return total;
    }

    private static CleanResult ShrinkShadowStorage(CacheItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun)
        {
            progress?.Report("预览模式：跳过执行 vssadmin");
            return new CleanResult(item.SizeBytes, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        }
        progress?.Report("正在重置卷影副本存储上限（3GB）...");
        var (ok, output) = RunCommandOutput("vssadmin",
            $"resize shadowstorage /for={SysDriveLetter}: /on={SysDriveLetter}: /maxsize=3GB",
            120_000, cancellationToken, progress);
        if (!ok)
        {
            CleanLog.NoteFailure($"vssadmin resize 失败: {output.Trim()}");
            return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = Truncate(output.Trim(), 120) };
        }
        long before = item.SizeBytes;
        var (after, qOk) = QueryShadowStorageUsed();
        item.SizeBytes = qOk ? after : 0;
        return new CleanResult(Math.Max(0, before - item.SizeBytes), 0, 0, 0, 0, 0) { ExecutedCount = 1 };
    }

    /// <summary>系统盘根下官方承认的升级残留目录（存在才测）</summary>
    internal static readonly string[] UpgradeRemnantNames =
        ["$WINDOWS.~BT", "$WINDOWS.~WS", "Windows.old", "$GetCurrent", "ESD"];

    internal static IEnumerable<string> UpgradeRemnantRoots() =>
        UpgradeRemnantNames.Select(n => Path.Combine(SysRoot, n));

    internal static (long Bytes, bool Complete) MeasureUpgradeRemnants(IEnumerable<string> roots, CancellationToken cancellationToken)
    {
        long bytes = 0;
        bool complete = true;
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            // Windows.old 动辄几十万文件，单线程逐文件量要一两分钟；多线程遍历只读元数据，口径不变
            var measured = FileCleaner.MeasureTreeParallel(root, cancellationToken);
            bytes += measured.Bytes;
            complete &= measured.Complete;
        }
        return (bytes, complete);
    }

    /// <summary>
    /// internal 命令注入缝：回归测试替换为假实现，验证 DISM/cleanmgr/schtasks 的分发与兜底逻辑；
    /// 正式路径（null）走 CommandRunner，真实命令只由用户在应用里触发。
    /// </summary>
    internal static Func<string, string, int, CancellationToken, (bool Ok, string Output)>? TestCommandHook;

    private static (bool Ok, string Output) RunExternalCommand(string fileName, string arguments, int timeoutMs,
        CancellationToken cancellationToken, IProgress<string>? progress, Action<string>? onOutputLine = null) =>
        TestCommandHook is { } hook
            ? hook(fileName, arguments, timeoutMs, cancellationToken)
            : CommandRunner.RunStreaming(fileName, arguments, timeoutMs, cancellationToken, progress, onOutputLine);

    /// <summary>仅当路径精确等于「系统目录\Windows\WinSxS」（大小写不敏感）时为真；子目录与仿冒路径一律不放宽</summary>
    internal static bool IsWinSxsRootPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            var windowsDir = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            return full.Equals(Path.Combine(windowsDir, "WinSxS"), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static CleanResult RunComponentCleanup(CacheItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun)
        {
            progress?.Report("预览模式：跳过执行 DISM 组件清理");
            return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1, Detail = "预览模式：跳过执行 DISM 组件清理" };
        }
        progress?.Report("正在执行 DISM 组件清理（上限 20 分钟，可随时取消）...");
        cancellationToken.ThrowIfCancellationRequested();

        var result = RunExternalCommand(
            "Dism.exe",
            "/Online /Cleanup-Image /StartComponentCleanup",
            1_200_000,
            cancellationToken,
            progress,
            line =>
            {
                var m = Regex.Match(line, @"(\d+(?:\.\d+)?)%");
                if (m.Success)
                    progress?.Report($"DISM 组件清理进度：{m.Groups[1].Value}%");
            });

        if (!result.Ok)
        {
            bool accessDenied = result.Output.Contains("0x80070005", StringComparison.OrdinalIgnoreCase)
                || result.Output.Contains("拒绝访问", StringComparison.Ordinal)
                || result.Output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);
            if (accessDenied)
            {
                // 本机构建上 DISM 恒报 0x80070005：追加官方计划任务兜底（同一维护机制，由系统在后台执行）
                progress?.Report("DISM 被系统拒绝，尝试触发官方维护任务 StartComponentCleanup ...");
                var scheduled = RunExternalCommand("schtasks",
                    "/Run /TN \"\\Microsoft\\Windows\\Servicing\\StartComponentCleanup\"",
                    30_000, cancellationToken, progress);
                if (scheduled.Ok)
                {
                    const string fallbackDetail = "DISM 权限受限（0x80070005），已触发系统维护任务，组件存储将在后台由 Windows 维护计划清理；释放量未知，完成时间以后台任务为准";
                    return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1, Detail = fallbackDetail };
                }
                const string deniedDetail = "DISM 返回 0x80070005（系统组件存储权限受限），维护任务 StartComponentCleanup 也触发失败；建议改用系统「设置 → 系统 → 存储」的清理建议";
                CleanLog.NoteFailure($"DISM 组件清理失败: {deniedDetail}");
                return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = deniedDetail };
            }
            string detail = Truncate(result.Output.Trim(), 140);
            CleanLog.NoteFailure($"DISM 组件清理失败: {detail}");
            return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = detail };
        }

        item.SizeBytes = 0;
        return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1, Detail = "DISM 组件存储清理完成（组件存储由系统维护，实际释放量以系统统计为准）" };
    }

    public static List<CacheItem> ScanAutoDiscovered(
        List<CacheItem> knownItems,
        IProgress<(int dirsScanned, string currentPath)>? progress = null,
        CancellationToken ct = default)
    {
        ScanToken.Value = ct;
        ScanDiagnostics.NextStage("AutoDiscovery");
        var knownPaths = BuildKnownPathsSet(knownItems);
        var results = new List<CacheItem>();
        int dirsScanned = 0;

        var usersDir = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + "Users";
        if (!Directory.Exists(usersDir)) return results;

        var scanRoots = new List<string>();
        try
        {
            foreach (var userDir in Directory.EnumerateDirectories(usersDir))
            {
                var name = Path.GetFileName(userDir);
                if (name.Equals("Public", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Default User", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("All Users", StringComparison.OrdinalIgnoreCase))
                    continue;
                scanRoots.Add(userDir);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"枚举用户目录失败: {ex.Message}");
            return results;
        }

        foreach (var root in scanRoots)
        {
            ct.ThrowIfCancellationRequested();
            WalkDirectory(root, 0, knownPaths, results, ref dirsScanned, progress, ct);
        }

        return results;
    }

    private static void WalkDirectory(
        string path,
        int depth,
        HashSet<string> knownPaths,
        List<CacheItem> results,
        ref int dirsScanned,
        IProgress<(int dirsScanned, string currentPath)>? progress,
        CancellationToken ct)
    {
        if (depth > MaxDepth) return;
        if (!path.StartsWith(SysRoot, StringComparison.OrdinalIgnoreCase)) return;

        DirectoryInfo[] subDirs;
        try { subDirs = new DirectoryInfo(path).GetDirectories(); }
        catch (UnauthorizedAccessException) { return; }
        catch (OperationCanceledException) { throw; }
        catch { return; }

        foreach (var directory in subDirs)
        {
            ct.ThrowIfCancellationRequested();
            dirsScanned++;

            var dir = directory.FullName;
            var dirName = directory.Name;

            if (SkipDirNames.Contains(dirName)) continue;
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (IsInSkipRoot(dir)) continue;
            if (AppSettings.IsExcluded(dir) || PathProtection.IsProtected(dir)) continue;

            var matchName = dirName.TrimStart('.');
            if (CacheDirNames.Contains(matchName))
            {
                try
                {
                    var normalized = Path.GetFullPath(dir).TrimEnd('\\');
                    if (knownPaths.Contains(normalized)) continue;
                }
                catch { continue; }

                if (!dir.StartsWith(SysRoot, StringComparison.OrdinalIgnoreCase)) continue;
                if (!PathSafety.IsSafeToClean(dir)) continue;

                long size = SumFiles(dir);
                if (size < MinReportSize) continue;

                results.Add(new CacheItem
                {
                    Name = GenerateAutoName(matchName, dir),
                    Category = "自动发现",
                    Path = dir,
                    Desc = GenerateAutoDesc(matchName, dir),
                    Risk = AssessAutoRisk(dir, matchName),
                    Exists = true,
                    SizeBytes = size
                });
                continue;
            }

            if (dirsScanned % 50 == 0)
                progress?.Report((dirsScanned, dir));

            WalkDirectory(dir, depth + 1, knownPaths, results, ref dirsScanned, progress, ct);
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    private static bool IsInSkipRoot(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path).TrimEnd('\\');
            foreach (var root in SkipRoots)
            {
                var rootNorm = root.TrimEnd('\\');
                if (fullPath.Equals(rootNorm, StringComparison.OrdinalIgnoreCase) ||
                    fullPath.StartsWith(rootNorm + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static HashSet<string> BuildKnownPathsSet(List<CacheItem> knownItems)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in knownItems)
        {
            if (!string.IsNullOrEmpty(item.Path) && item.Exists)
            {
                try { set.Add(Path.GetFullPath(item.Path).TrimEnd('\\')); }
                catch { }
            }
        }
        return set;
    }

    private static string GenerateAutoName(string dirName, string fullPath)
    {
        var parentName = Path.GetFileName(Path.GetDirectoryName(fullPath)) ?? "未知应用";
        var typeSuffix = dirName.ToLowerInvariant() switch
        {
            "cache" or "caches" or "cached" or "cache2" => "缓存",
            "temp" or "tmp" => "临时文件",
            "log" or "logs" => "日志",
            "gpucache" => "GPU 缓存",
            "code cache" => "代码缓存",
            "crashdumps" or "minidump" => "崩溃转储",
            _ => "缓存"
        };
        return $"{parentName} {typeSuffix}";
    }

    private static string GenerateAutoDesc(string dirName, string fullPath)
    {
        var parentName = Path.GetFileName(Path.GetDirectoryName(fullPath)) ?? "未知应用";
        var lower = dirName.ToLowerInvariant();
        if (lower is "temp" or "tmp") return $"自动发现的 {parentName} 临时文件目录";
        if (lower is "log" or "logs") return $"自动发现的 {parentName} 日志文件";
        return $"自动发现的 {parentName} 缓存目录";
    }

    private static RiskLevel AssessAutoRisk(string fullPath, string dirName)
    {
        var lower = fullPath.ToLowerInvariant();
        if (lower.Contains(@"\docker\") || lower.Contains(@"\wsl\")) return RiskLevel.Danger;
        if (dirName is "temp" or "tmp" or "log" or "logs") return RiskLevel.Warn;
        return RiskLevel.Safe;
    }

    public static long GetCFreeBytes()
    {
        try { return new DriveInfo(SysRoot).AvailableFreeSpace; }
        catch { return 0; }
    }

    public static (long TotalBytes, long FreeBytes) GetCDriveSpaceInfo()
    {
        try
        {
            var drive = new DriveInfo(SysRoot);
            return (drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch { return (0, 0); }
    }

    private static (bool Ok, string Output) RunCommandOutput(string fileName, string arguments, int timeoutMs = 15_000,
        CancellationToken cancellationToken = default, IProgress<string>? progress = null) =>
        CommandRunner.Run(fileName, arguments, timeoutMs, cancellationToken, progress);

    private static void ScanLeftoverTraces(
        List<CacheItem> items,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sessions = QueryLeftoverTraceSessions(cancellationToken);
        if (sessions.Count == 0) return;

        total++;
        current++;
        progress?.Report((current, total, "遗留性能追踪会话"));
        items.Add(new CacheItem
        {
            Name = "遗留性能追踪会话",
            Category = "系统与驱动",
            Path = "（命令式清理）",
            Desc = $"检测到 {sessions.Count} 个长期运行的诊断追踪会话（{string.Join("、", sessions.Take(2))}{(sessions.Count > 2 ? " 等" : "")}），会持续写盘；清理 = 停止这些会话",
            Risk = RiskLevel.Warn,
            Exists = true,
            SizeBytes = 0
        });
    }

    private static List<string> QueryLeftoverTraceSessions(CancellationToken ct = default)
    {
        var (_, output) = RunCommandOutput("logman", "query -ets", 15_000, ct);
        var sessions = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('-') ||
                trimmed.StartsWith("数据收集器集") || trimmed.StartsWith("Data Collector Set")) continue;
            if (!trimmed.Contains("正在运行") && !trimmed.Contains("Running")) continue;

            string? name = null;
            if (trimmed.Contains("WPR_initiated_")) name = trimmed.Split(' ')[0];
            else if (trimmed.StartsWith("NT Kernel Logger")) name = "NT Kernel Logger";
            if (name != null && !sessions.Contains(name)) sessions.Add(name);
        }
        return sessions;
    }

    private static CleanResult CleanLeftoverTraces(CancellationToken cancellationToken)
    {
        if (DryRun) return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = QueryLeftoverTraceSessions(cancellationToken).Count };
        var sessions = QueryLeftoverTraceSessions(cancellationToken);
        if (sessions.Count == 0) return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 };

        int stopped = 0, failed = 0;
        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RunCommand("logman", $"stop \"{session}\" -ets", 30_000, cancellationToken)) stopped++;
            else failed++;
        }
        return new CleanResult(0, 0, 0, 0, failed, 0) { ExecutedCount = stopped };
    }

    private static readonly string[] OrphanTempPatterns = ["~$*", "~wr*.tmp", "ppt*.tmp", "Thumbs.db", ".DS_Store"];
    private const int OrphanMinAgeDays = 2;

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static string? GetDownloadsFolder()
    {
        var guid = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        try
        {
            if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out var ptr) == 0)
            {
                var path = Marshal.PtrToStringUni(ptr);
                Marshal.FreeCoTaskMem(ptr);
                return string.IsNullOrEmpty(path) ? null : path;
            }
        }
        catch (Exception ex) { Debug.WriteLine($"获取下载目录失败: {ex.Message}"); }
        return null;
    }

    private static IEnumerable<string> OrphanScanRoots()
    {
        foreach (var path in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                     GetDownloadsFolder(),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                 })
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) yield return path;
        }
        var publicRoot = Path.Combine(SysRoot, "Users", "Public");
        if (Directory.Exists(publicRoot)) yield return publicRoot;
        yield return SysRoot.TrimEnd('\\');
    }

    private static void ScanOrphanTempFiles(
        List<CacheItem> items,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long size = 0;
        int count = 0;
        var cutoff = DateTime.Now.AddDays(-OrphanMinAgeDays);
        var sysRootNorm = SysRoot.TrimEnd('\\');

        foreach (var root in OrphanScanRoots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool topOnly = root.Equals(sysRootNorm, StringComparison.OrdinalIgnoreCase);
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = !topOnly,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var pattern in OrphanTempPatterns)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    foreach (var file in new DirectoryInfo(root).EnumerateFiles(pattern, opts))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            if (file.LastWriteTime >= cutoff) continue;
                            if (AppSettings.IsExcluded(file.FullName) || PathProtection.IsProtected(file.FullName)) continue;
                            size += file.Length;
                            count++;
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        if (count == 0) return;

        total++;
        current++;
        progress?.Report((current, total, "散落临时文件"));
        items.Add(new CacheItem
        {
            Name = "散落临时文件",
            Category = "系统与驱动",
            Path = "（命令式清理）",
            Desc = $"桌面/文档/下载等处散落的 ~$ Office 锁文件、~wr*.tmp、Thumbs.db 等孤儿文件 {count} 个（仅处理 {OrphanMinAgeDays} 天前的）",
            Risk = RiskLevel.Warn,
            Exists = true,
            SizeBytes = size
        });
    }

    private static CleanResult CleanOrphanTempFiles(CancellationToken cancellationToken)
    {
        var sysRootNorm = SysRoot.TrimEnd('\\');
        CleanResult total = default;
        foreach (var root in OrphanScanRoots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool topOnly = root.Equals(sysRootNorm, StringComparison.OrdinalIgnoreCase);
            foreach (var pattern in OrphanTempPatterns)
                total += CleanOldFiles(root, pattern, OrphanMinAgeDays, recursive: !topOnly, cancellationToken);
        }
        return total;
    }

    private static void ScanDockerWsl(
        List<CacheItem> items,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var vhdxFiles = CollectVhdxFiles(cancellationToken);
        long vhdxTotal = 0;
        foreach (var f in vhdxFiles)
        {
            try { vhdxTotal += f.Length; } catch { }
        }

        if (vhdxTotal >= 512L * 1024 * 1024)
        {
            total++;
            current++;
            progress?.Report((current, total, "WSL/Docker 虚拟磁盘"));
            items.Add(new CacheItem
            {
                Name = "WSL/Docker 虚拟磁盘",
                Category = "开发与AI",
                Path = "（命令式清理）",
                Desc = $"{vhdxFiles.Count} 个 vhdx 虚拟磁盘，只增不减；清理 = 离线压缩回收空白（需先关闭 WSL/Docker，运行中的发行版会被强制关闭）",
                Risk = RiskLevel.Warn,
                Exists = true,
                SizeBytes = vhdxTotal,
                NeverAutoCheck = true
            });
        }

        var (dockerOk, _) = RunCommandOutput("docker", "info", 10_000, cancellationToken);
        if (!dockerOk) return;

        var (_, dfOutput) = RunCommandOutput("docker", "system df", 15_000, cancellationToken);
        long reclaimable = ParseDockerReclaimable(dfOutput);
        if (reclaimable < 100L * 1024 * 1024) return;

        total++;
        current++;
        progress?.Report((current, total, "Docker 未使用数据"));
        items.Add(new CacheItem
        {
            Name = "Docker 未使用数据",
            Category = "开发与AI",
            Path = "（命令式清理）",
            Desc = "未使用的镜像/容器/卷/构建缓存（docker system prune -a --volumes），运行中的容器不受影响",
            Risk = RiskLevel.Warn,
            Exists = true,
            SizeBytes = reclaimable,
            NeverAutoCheck = true
        });
    }

    private static List<FileInfo> CollectVhdxFiles(CancellationToken cancellationToken)
    {
        var files = new List<FileInfo>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[]
        {
            Path.Combine(localAppData, "Docker", "wsl"),
            Path.Combine(localAppData, "wsl"),
            Path.Combine(localAppData, "Packages")
        };
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            try { files.AddRange(new DirectoryInfo(root).EnumerateFiles("*.vhdx", options)); }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return files;
    }

    private static long ParseDockerReclaimable(string output)
    {
        long total = 0;
        foreach (var line in output.Split('\n'))
        {
            var m = Regex.Match(line, @"([\d.]+)\s*(B|KB|MB|GB|TB)\s*\(\d+%");
            if (!m.Success) continue;
            if (!double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var value))
                continue;
            total += m.Groups[2].Value.ToUpperInvariant() switch
            {
                "TB" => (long)(value * 1024L * 1024 * 1024 * 1024),
                "GB" => (long)(value * 1024L * 1024 * 1024),
                "MB" => (long)(value * 1024L * 1024),
                "KB" => (long)(value * 1024),
                _ => (long)value
            };
        }
        return total;
    }

    private static CleanResult CleanDockerPrune(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun)
        {
            progress?.Report("预览模式：跳过执行 docker system prune");
            return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        }

        var (_, beforeDf) = RunCommandOutput("docker", "system df", 20_000, cancellationToken);
        long beforeBytes = ParseDockerReclaimable(beforeDf);

        progress?.Report("正在执行 docker system prune -a --volumes（可能需要数分钟）...");
        bool ok = RunCommand("docker", "system prune -a --volumes -f", 1_800_000, cancellationToken, progress);
        if (!ok) return new CleanResult(0, 0, 0, 0, 1, 0);

        var (_, afterDf) = RunCommandOutput("docker", "system df", 20_000, cancellationToken);
        long afterBytes = ParseDockerReclaimable(afterDf);
        return new CleanResult(Math.Max(0, beforeBytes - afterBytes), 0, 0, 0, 0, 0) { ExecutedCount = 1 };
    }

    private static CleanResult CleanWslVhdx(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (DryRun)
        {
            progress?.Report("预览模式：跳过 vhdx 压缩（实际执行需先关闭 WSL/Docker）");
            return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        }

        var files = CollectVhdxFiles(cancellationToken);
        if (files.Count == 0) return default;

        long SizeSum()
        {
            long t = 0;
            foreach (var f in files) { try { t += f.Length; } catch { } }
            return t;
        }

        progress?.Report("正在关闭 WSL（Docker Desktop 的 WSL 后端随之停止）...");
        RunCommand("wsl", "--shutdown", 30_000, cancellationToken, progress);

        long before = SizeSum();
        var scriptPath = Path.Combine(Path.GetTempPath(), $"cachecleaner-compact-{Guid.NewGuid():N}.txt");
        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.WriteAllText(scriptPath,
                        $"select vdisk file=\"{file.FullName}\"\r\nattach vdisk readonly\r\ncompact vdisk\r\ndetach vdisk\r\n");
                    if (!RunCommand("diskpart", $"/s \"{scriptPath}\"", 1_800_000, cancellationToken, progress))
                        CleanLog.NoteFailure($"vhdx 压缩失败: {file.FullName}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { CleanLog.NoteFailure($"vhdx 压缩失败 {file.FullName}: {ex.Message}"); }
            }
        }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
        }

        return new CleanResult(Math.Max(0, before - SizeSum()), 0, 0, 0, 0, 0) { ExecutedCount = 1 };
    }

    private static void ScanUnknownAgentHomes(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items)
        {
            if (string.IsNullOrEmpty(it.Path) || it.Path.StartsWith("（", StringComparison.Ordinal)) continue;
            try { covered.Add(Path.GetFullPath(it.Path).TrimEnd('\\')); } catch { }
        }
        foreach (var agent in AgentCatalog.All)
        {
            var home = agent.HomeFullPath;
            if (home != null) covered.Add(home.TrimEnd('\\'));
        }
        foreach (var benign in BenignHomeDirs)
            covered.Add(Path.Combine(ctx.UserProfile, benign).TrimEnd('\\'));

        int reported = 0;
        foreach (var dir in Directory.GetDirectories(ctx.UserProfile))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if (!name.StartsWith('.')) continue;
            if (IsReparsePoint(dir)) continue;

            var full = Path.GetFullPath(dir).TrimEnd('\\');
            if (covered.Contains(full)) continue;

            long size = SumFiles(dir);
            if (size < 200L * 1024 * 1024) continue;

            total++;
            current++;
            progress?.Report((current, total, $"未收录 {name}"));
            items.Add(new CacheItem
            {
                Name = $"未收录工具目录 ({name})",
                Category = "只读报告",
                Path = full,
                Desc = $"家目录下未收录的工具/agent 目录（{FormatSize(size)}，只报告不清理）。确认语义后可在 rules.user.json 中纳入",
                Risk = RiskLevel.Warn,
                Exists = true,
                SizeBytes = size,
                RuleCleanMode = "reportOnly"
            });
            covered.Add(full);

            if (++reported >= 5) break;
        }
    }

    private static readonly HashSet<string> BenignHomeDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".gnupg", ".dotnet", ".docker", ".kube", ".aws", ".config", ".git", ".azure", ".cargo", ".rustup"
    };

    private static void ScanProjectArtifacts(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var types = ProjectRegistry.All;
        if (types.Count == 0) return;

        var found = new List<CacheItem>();
        WalkProjects(ctx.UserProfile, 0, types, found, cancellationToken);

        foreach (var item in found.OrderByDescending(i => i.SizeBytes))
        {
            total++;
            current++;
            progress?.Report((current, total, item.Name));
            items.Add(item);
        }
    }

    private static readonly HashSet<string> PruneInsideNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".venv", "venv", "__pycache__", "target", "vendor",
        "Pods", "DerivedData", ".tox", ".nox", ".gradle", "site-packages", "AppData"
    };

    private const long MinArtifactSize = 1024 * 1024;
    private static readonly TimeSpan ActiveWindow = TimeSpan.FromDays(90);

    private static void WalkProjects(
        string dir,
        int depth,
        IReadOnlyList<ProjectType> types,
        List<CacheItem> found,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        var seenArtifacts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Push(dir);
        while (pending.TryPop(out var projectDirectory))
        {
            dir = projectDirectory;
            cancellationToken.ThrowIfCancellationRequested();

            FileInfo[] markerFiles;
            var directoryInfo = new DirectoryInfo(dir);
            try
            {
                if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                markerFiles = directoryInfo.GetFiles();
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            var markerNames = markerFiles.Select(file => file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var matchedTypes = new List<ProjectType>();
            foreach (var t in types)
            {
                bool hit = markerNames.Contains(t.Marker)
                    || t.Markers.Any(markerNames.Contains)
                    || t.MarkersSuffix.Any(sfx => markerNames.Any(name =>
                        name.EndsWith(sfx, StringComparison.OrdinalIgnoreCase)));
                if (hit) matchedTypes.Add(t);
            }

            var matchedArtifactRoots = new List<string>();
            foreach (var matched in matchedTypes)
            {
                bool active = markerFiles.Any(f =>
                    (string.Equals(f.Name, matched.Marker, StringComparison.OrdinalIgnoreCase)
                     || matched.Markers.Contains(f.Name, StringComparer.OrdinalIgnoreCase)
                     || matched.MarkersSuffix.Any(sfx => f.Name.EndsWith(sfx, StringComparison.OrdinalIgnoreCase)))
                    && f.LastWriteTime > DateTime.Now.Subtract(ActiveWindow));

                foreach (var art in matched.Artifacts)
                {
                    var artifactPath = Path.Combine(dir, art.Path);
                    matchedArtifactRoots.Add(artifactPath);
                    if (!seenArtifacts.Add(artifactPath)) continue;
                    if (AppSettings.IsExcluded(artifactPath) || PathProtection.IsProtectedOrLinked(artifactPath)) continue;

                    if (art.File)
                    {
                        var fi = new FileInfo(artifactPath);
                        if (fi.Exists && fi.Length >= MinArtifactSize)
                            found.Add(MakeArtifactItem(dir, matched, art, artifactPath, fi.Length, active));
                    }
                    else if (Directory.Exists(artifactPath))
                    {
                        long size = SumFiles(artifactPath);
                        if (size >= MinArtifactSize)
                            found.Add(MakeArtifactItem(dir, matched, art, artifactPath, size, active));
                    }
                }
            }

            DirectoryInfo[] subDirs;
            try { subDirs = directoryInfo.GetDirectories(); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var sub in subDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (PruneInsideNames.Contains(sub.Name)) continue;
                if (matchedArtifactRoots.Any(a => PathProtection.IsWithin(sub.FullName, a))) continue;
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (PathProtection.IsProtected(sub.FullName)) continue;
                pending.Push(sub.FullName);
            }
        }
    }

    public static List<CacheItem> ScanProjects(string root, CancellationToken cancellationToken = default)
    {
        ScanToken.Value = cancellationToken;
        if (PathProtection.HasLinkedAncestor(root)) throw new IOException("请选择实际目录，不能使用目录链接。");
        var items = new List<CacheItem>();
        WalkProjects(root, 0, ProjectRegistry.All, items, cancellationToken);
        return items.OrderByDescending(i => i.SizeBytes).ToList();
    }

    private static CacheItem MakeArtifactItem(
        string projectDir, ProjectType type, ProjectArtifact art, string artifactPath, long size, bool active)
    {
        var regen = string.IsNullOrWhiteSpace(art.Regenerate) ? "" : $"，删除后可用「{art.Regenerate}」恢复";
        var age = active ? "活跃项目（90 天内有改动）" : "陈旧项目（90 天未动）";
        return new CacheItem
        {
            Name = $"[项目] {Path.GetFileName(projectDir)} {art.Path}",
            Category = "项目构建",
            Path = artifactPath,
            Desc = $"{type.Id} 项目工件（{age}）{regen}",
            Risk = active ? RiskLevel.Warn : RiskLevel.Safe,
            Exists = true,
            SizeBytes = size,
            AllowCrossDrive = true
        };
    }

    private static bool RunCommand(string fileName, string arguments, int timeoutMs = 8000,
        CancellationToken cancellationToken = default, IProgress<string>? progress = null)
    {
        var result = CommandRunner.Run(fileName, arguments, timeoutMs, cancellationToken, progress);
        if (!result.Ok) CleanLog.NoteFailure($"命令失败 {fileName} {arguments}: {result.Output}");
        return result.Ok;
    }

    private static CleanResult FlushDnsCache(CancellationToken cancellationToken)
    {
        if (DryRun) return new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 };
        bool ok = RunCommand("ipconfig", "/flushdns", 10_000, cancellationToken);
        return new CleanResult(0, 0, 0, 0, ok ? 0 : 1, 0) { ExecutedCount = ok ? 1 : 0 };
    }

    private static void ScanJetBrains(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken cancellationToken)
    {
        var root = Path.Combine(ctx.LocalAppData, "JetBrains");
        if (!Directory.Exists(root)) return;

        try
        {
            var allProductDirs = Directory.GetDirectories(root);
            foreach (var productDir in allProductDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AppSettings.IsExcluded(productDir) || PathProtection.IsProtectedOrLinked(productDir)) continue;
                long size = SumFiles(productDir);
                if (size < MinProfileCacheSize) continue;

                var name = Path.GetFileName(productDir);
                total++;
                current++;
                progress?.Report((current, total, $"JetBrains {name}"));

                var baseName = Regex.Replace(name, @"20\d{2}\.\d$", "");
                bool isOld = allProductDirs
                    .Any(d => Path.GetFileName(d).StartsWith(baseName, StringComparison.OrdinalIgnoreCase)
                              && string.CompareOrdinal(Path.GetFileName(d), name) > 0);

                items.Add(new CacheItem
                {
                    Name = $"JetBrains {name} 系统缓存",
                    Category = "开发与AI",
                    Path = productDir,
                    Desc = isOld
                        ? "旧版本的系统缓存/索引目录，整体清理后不影响新版使用"
                        : "系统缓存/索引目录（config 在 Roaming 不受影响），清理后首次启动重建",
                    Risk = RiskLevel.Safe,
                    Exists = true,
                    SizeBytes = size,
                    GuardProcesses = ["idea64", "pycharm64", "webstorm64", "rider64", "clion64", "goland64", "datagrip64"]
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 JetBrains 缓存失败: {ex.Message}"); }
    }

    public static List<string> DetectRunningTargets()
    {
        var targets = new (string Proc, string Display)[]
        {
            ("msedge", "Edge"), ("chrome", "Chrome"),
            ("firefox", "Firefox"), ("brave", "Brave"), ("vivaldi", "Vivaldi"),
            ("Code", "VS Code"), ("Cursor", "Cursor"), ("Trae CN", "Trae"),
            ("Doubao", "豆包"), ("JianyingPro", "剪映"), ("bilibili", "哔哩哔哩"),
            ("RStudio", "RStudio"), ("Positron", "Positron"), ("Qoder", "Qoder"),
            ("CherryStudio", "CherryStudio"), ("Claude", "Claude Desktop"),
            ("Obsidian", "Obsidian"), ("DingTalk", "钉钉"), ("QQ", "QQ"),
            ("cloudmusic", "网易云音乐"), ("QQMusic", "QQ音乐"), ("wps", "WPS Office"),
            ("BaiduNetdisk", "百度网盘"), ("baiduyunguanjia", "百度网盘"), ("BaiduYunKernel", "百度网盘内核"),
            ("Illustrator", "Illustrator"), ("Photoshop", "Photoshop"),
            ("InDesign", "InDesign"), ("Adobe Premiere Pro", "Premiere Pro"),
            ("WeChat", "微信3"), ("Weixin", "微信4"),
            ("SodaMusic", "汽水音乐"), ("LarkShell", "飞书"), ("Feishu", "飞书")
        };

        var running = new List<string>();
        var names = ProcessLockDetector.GetRunningProcessNames();
        foreach (var (proc, display) in targets)
        {
            if (names.Contains(proc) && !running.Contains(display))
                running.Add(display);
        }
        return running;
    }

    internal static List<(string ProcessName, List<CacheItem> BlockedItems)> DetectBlockingProcessesForItems(IEnumerable<CacheItem> items)
    {
        var running = ProcessLockDetector.GetRunningProcessNames();
        var map = new Dictionary<string, List<CacheItem>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var rule = CleaningRules.Find(item.Name);
            var guards = MergeGuardProcesses(item.GuardProcesses, rule?.GuardProcesses);
            foreach (var proc in guards)
            {
                if (!running.Contains(proc)) continue;
                if (!map.TryGetValue(proc, out var list)) map[proc] = list = [];
                if (!list.Contains(item)) list.Add(item);
            }
        }

        return map
            .Select(kv => (ProcessName: kv.Key, BlockedItems: kv.Value))
            .OrderByDescending(x => x.BlockedItems.Sum(i => i.SizeBytes))
            .ToList();
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...";

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);

    private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

    internal static bool ScheduleDeleteOnReboot(string filePath)
    {
        try { return MoveFileEx(filePath, null, MOVEFILE_DELAY_UNTIL_REBOOT); }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }
}
