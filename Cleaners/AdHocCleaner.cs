using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace CacheCleaner;

/// <summary>用户指定路径的清理方式</summary>
internal enum AdHocMode
{
    /// <summary>移入回收站（文件与目录均可；默认方式）</summary>
    RecycleBin,

    /// <summary>清空目录内容、保留目录本身（仅目录）</summary>
    EmptyDirectory,

    /// <summary>永久删除（仅当调用方明确选择）</summary>
    PermanentDelete
}

/// <summary>校验结论：允许 / 仅允许清空内容 / 拒绝</summary>
internal enum AdHocDecision
{
    Allow,
    /// <summary>目录本身可以处理，但含受保护后代 → 仅允许清空内容、保留目录</summary>
    AllowEmptyOnly,
    Deny
}

/// <param name="Decision">结论</param>
/// <param name="Reason">中文原因（拒绝理由或限制说明）</param>
/// <param name="IsDirectory">路径当前是否为存在的目录</param>
/// <param name="AllowedModes">该路径允许的清理方式</param>
/// <param name="Note">补充说明（可为 null）</param>
internal sealed record AdHocVerdict(
    AdHocDecision Decision,
    string Reason,
    bool IsDirectory,
    IReadOnlyList<AdHocMode> AllowedModes,
    string? Note = null)
{
    public bool Allowed => Decision != AdHocDecision.Deny;
}

/// <summary>
/// 空间分析 → 清理的引擎：把用户在占用分析中发现的位置（目录/文件）转成待清理项并清理。
/// 安全校验复用 PathSafety / PathProtection；默认进回收站，回收站失败绝不静默降级为永久删除。
/// </summary>
internal static class AdHocCleaner
{
    /// <summary>
    /// 清理会话的当前方式（默认回收站）。界面设置「永久删除」时才改为 PermanentDelete。
    /// 集成挂钩（CacheScanner.CleanItemCore）经由此属性取方式。
    /// </summary>
    internal static AdHocMode SessionMode { get; set; } = AdHocMode.RecycleBin;

    /// <summary>测试注入缝：替换真实回收站容量读取</summary>
    internal static Func<string, (long CapacityBytes, long UsedBytes, bool Known)>? RecycleCapacityOverride;

    /// <summary>测试注入缝：替换真实 SHFileOperation 回收站调用</summary>
    internal static Func<string, bool>? ShellRecycleHook;

    private static readonly HashSet<string> SystemRootFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "dumpstack.log", "dumpstack.log.tmp"
    };

    private static readonly Guid DownloadsFolderGuid = new("374DE290-123F-4565-9164-39C4925E467B");

    // ---------------------------------------------------------------- 校验

    /// <summary>判断任意路径能否转成清理项；拒绝盘根、系统目录、用户核心目录、受保护/链接路径等</summary>
    internal static AdHocVerdict Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Deny("路径为空");
        if (!Path.IsPathFullyQualified(path)) return Deny("需要完整绝对路径");
        string full;
        try
        {
            full = Path.GetFullPath(path).TrimEnd('\\');
        }
        catch (Exception ex)
        {
            return Deny($"路径无效：{ex.Message}");
        }

        var driveRoot = Path.GetPathRoot(full) ?? "";
        if (full.Length <= 3 || full.Equals(driveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return Deny("不能清理盘根目录");

        // 页面文件/休眠文件/交换文件直接位于盘根
        if (IsDirectChildOfDriveRoot(full, driveRoot) && SystemRootFileNames.Contains(Path.GetFileName(full)))
            return Deny("系统核心文件（页面/休眠/交换文件等），绝对不能删除");

        if (PathProtection.IsProtected(full))
            return Deny("受只读保护（reportOnly 规则或 Agent neverTouch 覆盖），不能清理");

        if (HasReparseAttribute(full))
            return Deny("目录链接/符号链接，不能直接清理（请处理其实际位置）");
        if (PathProtection.HasLinkedAncestor(full))
            return Deny("位于目录链接之下，不能清理");

        if (!PathSafety.IsSafeToClean(full, allowCrossDrive: true))
            return Deny("路径未通过安全校验（系统目录、Program Files、过浅或不被允许的位置）");

        // 回收站内部条目不能当普通路径删，会绕过回收站计数
        if (!string.IsNullOrEmpty(driveRoot)
            && PathProtection.IsWithin(full, Path.Combine(driveRoot.TrimEnd('\\'), "$Recycle.Bin")))
            return Deny("回收站内部内容请使用专门的「清空回收站」功能处理");

        var core = UserCoreFolders().FirstOrDefault(c => c.Path.Equals(full, StringComparison.OrdinalIgnoreCase));
        if (core.Path != null)
            return Deny($"用户核心目录「{core.Label}」，不能整目录清理；请选择其下的具体子目录");

        // 其他用户的用户目录一律不碰
        var usersRoot = Path.Combine(CacheScanner.SysRoot.TrimEnd('\\'), "Users");
        if (PathProtection.IsWithin(full, usersRoot))
        {
            var profile = Norm(Environment.GetEnvironmentVariable("USERPROFILE")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (!PathProtection.IsWithin(full, profile))
                return Deny("其他用户的用户目录，请由该用户登录后处理");
        }

        if (AppSettings.IsExcluded(full))
            return Deny("位于用户排除列表，已按设置保护");

        bool isFile = File.Exists(full);
        bool isDir = !isFile && Directory.Exists(full);
        if (isDir && PathProtection.HasProtectedDescendant(full))
            return new AdHocVerdict(
                AdHocDecision.AllowEmptyOnly, "目录包含受只读保护的内容", true,
                [AdHocMode.EmptyDirectory], "仅可清空内容、保留目录本身");
        if (!isFile && !isDir)
            return new AdHocVerdict(
                AdHocDecision.Allow, "路径当前不存在，执行时将重新校验", false,
                [AdHocMode.RecycleBin, AdHocMode.PermanentDelete]);
        if (isDir)
            return new AdHocVerdict(
                AdHocDecision.Allow, "允许清理", true,
                [AdHocMode.RecycleBin, AdHocMode.EmptyDirectory, AdHocMode.PermanentDelete]);
        return new AdHocVerdict(
            AdHocDecision.Allow, "允许清理", false,
            [AdHocMode.RecycleBin, AdHocMode.PermanentDelete]);
    }

    private static AdHocVerdict Deny(string reason) =>
        new(AdHocDecision.Deny, reason, false, [], null);

    private static bool HasReparseAttribute(string full)
    {
        try { return (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    private static bool IsDirectChildOfDriveRoot(string full, string driveRoot)
    {
        var parent = Path.GetDirectoryName(full);
        return parent != null && parent.TrimEnd('\\').Equals(driveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>用户/应用核心目录（只拒根本身，子目录按常规规则处理）</summary>
    private static List<(string Path, string Label)> UserCoreFolders()
    {
        var profile = Environment.GetEnvironmentVariable("USERPROFILE")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new List<(string, string)>
        {
            (profile, "用户主目录"),
            (Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "桌面"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "文档"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "图片"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "音乐"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "视频"),
            (KnownFolderPath(DownloadsFolderGuid) ?? Path.Combine(profile ?? "", "Downloads"), "下载"),
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "应用数据 Local"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "应用数据 Roaming"),
            (Path.Combine(profile ?? "", "AppData", "LocalLow"), "应用数据 LocalLow"),
        }
        .Select(p => (Path: Norm(p.Item1), p.Item2))
        .Where(p => p.Item1.Length > 0)
        .DistinctBy(p => p.Item1, StringComparer.OrdinalIgnoreCase)
        .ToList();
    }

    private static string Norm(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return path.TrimEnd('\\'); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static string? KnownFolderPath(Guid id)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out ptr) != 0) return null;
            return Marshal.PtrToStringUni(ptr);
        }
        catch { return null; }
        finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
    }

    // ------------------------------------------------------- 待清理项与适配

    /// <summary>把通过校验的路径转成待清理 CacheItem（类别「空间分析」，Warn 级，默认不勾选，大小实测）</summary>
    internal static CacheItem ToCleanItem(string path, AdHocVerdict? verdict = null)
    {
        string full = Norm(path);
        verdict ??= Validate(full);
        bool isFile = File.Exists(full);
        bool isDir = !isFile && Directory.Exists(full);
        long size = isFile || isDir ? MeasureTarget(isFile, isDir, full, CancellationToken.None) : 0;
        string leaf = Path.GetFileName(full);
        if (leaf.Length == 0) leaf = full;
        string stale = isFile ? "，" + SpaceInsights.StaleText(full) : "";
        string desc = verdict.Decision switch
        {
            AdHocDecision.Deny => $"空间分析发现的位置：{verdict.Reason}（不可清理）",
            AdHocDecision.AllowEmptyOnly => $"空间分析发现的位置：{verdict.Note}{stale}",
            _ => isFile
                ? $"空间分析发现的位置：默认移入回收站{stale}"
                : $"空间分析发现的位置：默认整目录移入回收站{stale}",
        };
        return new CacheItem
        {
            Name = $"[空间分析] {leaf}",
            Category = "空间分析",
            Path = full,
            Desc = desc,
            SizeBytes = size,
            Exists = isFile || isDir,
            Checked = false,
            Risk = RiskLevel.Warn,
            NeverAutoCheck = true,
            AllowCrossDrive = true
        };
    }

    internal static string ModeText(AdHocMode mode) => mode switch
    {
        AdHocMode.RecycleBin => "移入回收站",
        AdHocMode.EmptyDirectory => "清空目录内容",
        _ => "永久删除",
    };

    /// <summary>该位置建议的默认方式（含受保护内容时只能清空，否则回收站）</summary>
    internal static AdHocMode RecommendMode(AdHocVerdict verdict) =>
        verdict.Decision == AdHocDecision.AllowEmptyOnly ? AdHocMode.EmptyDirectory : AdHocMode.RecycleBin;

    /// <summary>
    /// 清理会话适配器：按 SessionMode 清理 ToCleanItem 产生的条目，并同步条目大小与存在状态。
    /// 例外：AllowEmptyOnly 的目录遇 SessionMode=PermanentDelete 时，自动降级为清空内容、保留目录本身。
    /// 界面层只需 CacheItem 与本方法，不必了解 AdHocMode。
    /// 取消约定与其他清理项一致：抛 CleaningCancelledException（携带部分完成统计）。
    /// </summary>
    internal static CleanResult CleanItem(CacheItem item, IProgress<string>? progress = null, CancellationToken token = default)
    {
        var mode = SessionMode;
        if (mode == AdHocMode.PermanentDelete
            && Validate(item.Path).Decision == AdHocDecision.AllowEmptyOnly)
            mode = AdHocMode.EmptyDirectory;

        CleanResult result = Clean(item.Path, mode, progress, token);
        if (!CacheScanner.DryRun && result.FreedBytes > 0)
            item.SizeBytes = Math.Max(0, item.SizeBytes - result.FreedBytes);
        if (!CacheScanner.DryRun && mode != AdHocMode.EmptyDirectory
            && !File.Exists(item.Path) && !Directory.Exists(item.Path))
            item.Exists = false;
        if (token.IsCancellationRequested)
            throw new CleaningCancelledException(result, token);
        return result;
    }

    // ---------------------------------------------------------------- 清理

    /// <summary>清理用户指定的任意路径。遵守 CacheScanner.DryRun；取消时返回部分统计而不抛异常。</summary>
    internal static CleanResult Clean(string path, AdHocMode mode, IProgress<string>? progress = null, CancellationToken token = default)
    {
        var verdict = Validate(path);
        string full = Norm(path);
        if (verdict.Decision == AdHocDecision.Deny)
            return Finish(full, new CleanResult { SkippedCount = 1, Detail = $"已拒绝：{verdict.Reason}" });
        if (!verdict.AllowedModes.Contains(mode))
            return Finish(full, new CleanResult { SkippedCount = 1, Detail = $"该位置不支持「{ModeText(mode)}」（{verdict.Reason}）" });
        if (token.IsCancellationRequested)
            return Finish(full, new CleanResult { SkippedCount = 1, Detail = "已取消：未执行清理" });

        bool isFile = File.Exists(full);
        bool isDir = !isFile && Directory.Exists(full);
        if (!isFile && !isDir)
            return Finish(full, new CleanResult { SkippedCount = 1, Detail = "路径不存在或已消失，未执行清理" });

        // 执行前再拦一次（内容可能在校验后变化；FileCleaner 内部还有同款保护）
        if (PathProtection.IsProtectedOrLinked(full))
            return Finish(full, new CleanResult { SkippedCount = 1, Detail = "保留受保护路径或目录链接" });

        if (CacheScanner.DryRun)
            return Finish(full, new CleanResult(MeasureTarget(isFile, isDir, full, token), 1, 0, 0, 0, 0));

        CleanResult result;
        try
        {
            result = mode switch
            {
                AdHocMode.RecycleBin => DuplicateFileScanner.RunOnSta(() => Recycle(full, isFile, progress, token)),
                AdHocMode.EmptyDirectory => FileCleaner.Clean(full, "*", true, null, true, token, progress),
                _ => Permanent(full, isFile, progress, token),
            };
        }
        catch (OperationCanceledException oce)
        {
            var partial = oce is CleaningCancelledException cce ? cce.Partial : default(CleanResult);
            return partial with
            {
                Detail = string.IsNullOrEmpty(partial.Detail)
                    ? "已取消：返回部分完成统计"
                    : $"{partial.Detail}；已取消"
            };
        }
        return Finish(full, result);

        CleanResult Finish(string target, CleanResult r)
        {
            if (!CacheScanner.DryRun)
                CleanLog.LogCleanItem($"[空间分析:{ModeText(mode)}] {Path.GetFileName(target)}", target, r);
            return r;
        }
    }

    private static long MeasureTarget(bool isFile, bool isDir, string full, CancellationToken token) =>
        isFile ? new FileInfo(full).Length
        : isDir ? FileCleaner.Measure(full, token).Bytes
        : 0;

    // EmptyDirectory 分支内联在 Clean 的 switch 中（FileCleaner：清空文件 + 移除空子目录，保留根目录与链接/受保护子树）
    private static CleanResult Permanent(string full, bool isFile, IProgress<string>? progress, CancellationToken token)
    {
        if (isFile)
        {
            var info = new FileInfo(full);
            long len = info.Length;
            try
            {
                FileCleaner.DeleteFile(info);
                return new CleanResult(len, 1, 0, 0, 0, 0);
            }
            catch (UnauthorizedAccessException ex)
            {
                CleanLog.NoteFailure($"权限不足 {full}: {ex.Message}");
                return new CleanResult { PermissionDeniedCount = 1, Detail = "权限不足，未删除" };
            }
            catch (IOException ex)
            {
                return ClassifyFileFailure(full, ex);
            }
        }

        // 目录：先按 FileCleaner 清空（准确的占用/权限/待重启计数），再移除目录本身
        var inner = FileCleaner.Clean(full, "*", true, null, true, token, progress);
        try
        {
            Directory.Delete(full, false);
            return inner with { Detail = $"{inner.Detail}；目录本身已删除" };
        }
        catch (IOException)
        {
            return inner with { Detail = $"{inner.Detail}；目录本身未能删除（可能仍有被占用文件或新写入内容）" };
        }
        catch (UnauthorizedAccessException)
        {
            return inner with { Detail = $"{inner.Detail}；目录本身因权限不足未删除", PermissionDeniedCount = inner.PermissionDeniedCount + 1 };
        }
    }

    /// <summary>移入回收站。失败/无法确认进入回收站时一律报失败，绝不降级为永久删除。</summary>
    private static CleanResult Recycle(string full, bool isFile, IProgress<string>? progress, CancellationToken token)
    {
        var driveRoot = Path.GetPathRoot(full) ?? "";
        if (!IsRecycleSupported(driveRoot, out string refuse))
            return new CleanResult
            {
                OtherFailureCount = 1,
                Detail = $"回收站不可用：{refuse}。未执行任何删除；如确认不再需要，可改选「永久删除」。"
            };

        long size = MeasureTarget(isFile, !isFile, full, token);

        // 容量预检：FOF_NOCONFIRMATION 下超容会让 Windows 直接永久删除或清空回收站旧文件，
        // 两种都是未经用户选择的不可逆损失，事后增量校验拦不住，必须在执行前拒绝。
        var capacity = RecycleCapacity(driveRoot);
        if (size > capacity.CapacityBytes - capacity.UsedBytes)
        {
            return new CleanResult
            {
                SkippedCount = 1,
                Detail = $"超过该卷回收站剩余容量（剩余约 {CacheScanner.FormatSize(Math.Max(0, capacity.CapacityBytes - capacity.UsedBytes))}，"
                    + $"本项 {CacheScanner.FormatSize(size)}），继续会被 Windows 直接永久删除或清空回收站旧文件，已拒绝执行；"
                    + "可先清空回收站，或改选「永久删除」。"
            };
        }

        var before = QueryRecycleBinStats(driveRoot);
        progress?.Report($"正在移入回收站：{full}");
        if (!ShellRecycle(full))
        {
            var failure = ClassifyRecycleFailure(full, isFile);
            return failure with { Detail = "移入回收站失败，原位置保留；不会自动降级为永久删除" };
        }
        token.ThrowIfCancellationRequested();

        // 增量校验：回收站条目数或体积必须增长，否则视为「未真正进回收站」
        var after = QueryRecycleBinStats(driveRoot);
        if (after.Items <= before.Items && after.Size <= before.Size)
            return new CleanResult
            {
                OtherFailureCount = 1,
                Detail = "原位置已移除，但回收站状态未增长，无法确认进入回收站"
                    + "（回收站可能容量不足或被设置为直接删除）。需核实回收站或改选「永久删除」。"
            };
        return new CleanResult(size, 1, 0, 0, 0, 0);
    }

    /// <summary>卷是否支持回收站（固定磁盘 + 未禁用 + 可读状态）</summary>
    internal static bool IsRecycleSupported(string driveRoot, out string refuseReason)
    {
        refuseReason = "";
        if (string.IsNullOrEmpty(driveRoot)) { refuseReason = "无法确定所在卷"; return false; }
        if (GetDriveType(driveRoot) != 3 /* DRIVE_FIXED */)
        {
            refuseReason = "该卷不是本地固定磁盘（可移动/网络卷通常没有回收站）";
            return false;
        }
        if (NukeSetting(driveRoot) is { } bad)
        {
            refuseReason = bad;
            return false;
        }
        var query = QueryRecycleBinStats(driveRoot);
        if (query.Error != 0)
        {
            refuseReason = $"无法读取该卷回收站状态（错误码 {query.Error}）";
            return false;
        }
        return true;
    }

    /// <summary>
    /// 读取卷回收站容量与已用体积。容量取 BitBucket Volume 键的 MaxCapacity（REG_DWORD/字符串，单位 MB）；
    /// 键值不存在时 Known=false，按「卷总大小的 5%」给保守估计（估计失败则容量按 0，宁可拒绝）。
    /// </summary>
    internal static (long CapacityBytes, long UsedBytes, bool Known) RecycleCapacity(string driveRoot)
    {
        if (RecycleCapacityOverride != null) return RecycleCapacityOverride(driveRoot);
        var query = QueryRecycleBinStats(driveRoot);
        try
        {
            var keyName = BitBucketVolumeKeyName(driveRoot);
            if (keyName != null)
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + keyName);
                if (key?.GetValue("MaxCapacity") is { } raw)
                {
                    long mb = raw switch
                    {
                        int i => i,
                        long l => l,
                        string s when long.TryParse(s.Trim(), out long parsed) => parsed,
                        _ => -1
                    };
                    if (mb > 0) return (mb * 1048576, query.Size, true);
                }
            }
        }
        catch { }
        long estimate = 0;
        try { estimate = new DriveInfo(driveRoot).TotalSize / 20; } catch { }
        return (estimate, query.Size, false);
    }

    /// <summary>BitBucket\Volume 下的卷键名：GetVolumeNameForVolumeMountPoint 返回 \\?\Volume{GUID}，注册表键只取 {GUID}</summary>
    private static string? BitBucketVolumeKeyName(string driveRoot)
    {
        try
        {
            var volumeName = new StringBuilder(100);
            if (!GetVolumeNameForVolumeMountPoint(driveRoot, volumeName, (uint)volumeName.Capacity)) return null;
            string volume = volumeName.ToString().TrimEnd('\\');
            int brace = volume.IndexOf('{');
            return brace < 0 ? null : volume.Substring(brace);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取卷回收站状态（条目数/体积），供清理校验与测试使用</summary>
    internal static (long Items, long Size, int Error) QueryRecycleBinStats(string driveRoot)
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            int hr = SHQueryRecycleBin(driveRoot, ref info);
            return (info.i64NumItems, info.i64Size, hr);
        }
        catch
        {
            return (0, 0, -1);
        }
    }

    /// <summary>回收站「直接删除/禁用」设置探测（HKCU BitBucket Volume 键）</summary>
    private static string? NukeSetting(string driveRoot)
    {
        try
        {
            var keyName = BitBucketVolumeKeyName(driveRoot);
            if (keyName == null) return null;
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + keyName);
            if (key == null) return null;
            if (key.GetValue("NukeOnDelete") is int nuke && nuke != 0)
                return "该卷回收站被设置为「删除时不移入回收站」";
            var cap = key.GetValue("MaxCapacity");
            if ((cap is int i && i == 0) || (cap is string s && s.Trim() == "0"))
                return "该卷回收站容量为 0（已禁用）";
        }
        catch { }
        return null;
    }

    private static CleanResult ClassifyRecycleFailure(string full, bool isFile)
    {
        // 目录级失败无法逐文件探测，统一按其它失败处理；文件级探测占用/权限
        if (!isFile) return new CleanResult { OtherFailureCount = 1 };
        try
        {
            using var probe = new FileStream(full, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            return new CleanResult { PermissionDeniedCount = 1 };
        }
        catch (IOException)
        {
            return new CleanResult { LockedCount = 1, LockedSamplePaths = [full] };
        }
        return new CleanResult { OtherFailureCount = 1 };
    }

    private static CleanResult ClassifyFileFailure(string full, IOException error)
    {
        bool sharing = (error.HResult & 0xffff) is 32 or 33;
        if (sharing)
        {
            CleanLog.NoteFailure($"文件被占用 {full}: {error.Message}");
            return new CleanResult { LockedCount = 1, Detail = "文件被占用，未删除", LockedSamplePaths = [full] };
        }
        CleanLog.NoteFailure($"文件读写失败 {full}: {error.Message}");
        return new CleanResult { OtherFailureCount = 1, Detail = $"删除失败：{error.Message}" };
    }

    // ---------------------------------------------------------------- Shell

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string lpRootPathName);

    private static bool ShellRecycle(string target)
    {
        if (PathProtection.IsProtectedOrLinked(target)) return false;
        if (ShellRecycleHook != null) return ShellRecycleHook(target);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = target + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }
}
