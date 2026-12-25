using System.Diagnostics;

namespace CacheCleaner;

/// <summary>
/// 清理审计日志：落盘到 %LOCALAPPDATA%\CacheCleaner\logs\clean-yyyyMMdd.log。
/// 「清理效果不理想」类问题的第一手诊断材料：逐项释放量、失败明细、C 盘可用空间前后差。
/// 日志写入自身失败绝不影响清理流程。
/// </summary>
public static class CleanLog
{
    private static readonly object Gate = new();
    private static readonly List<string> FailureNotes = new();

    internal static Func<string>? LogDirOverride; // 测试注入：把审计日志重定向到临时目录

    internal static string LogDir => LogDirOverride?.Invoke() ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CacheCleaner", "logs");

    /// <summary>登记一条失败明细（被占用/权限不足等），随清理汇总一并落盘</summary>
    public static void NoteFailure(string note)
    {
        lock (Gate)
        {
            // 失败可能成千上万（如整个目录被锁），封顶防止内存膨胀
            if (FailureNotes.Count < 500) FailureNotes.Add(note);
        }
    }

    /// <summary>记录一次扫描的全部条目（大小、风险、路径）</summary>
    public static void LogScan(IReadOnlyList<CacheItem> items)
    {
        var lines = new List<string>
        {
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] === 扫描：{items.Count} 项 ==="
        };
        foreach (var item in items)
        {
            lines.Add($"  {CacheScanner.FormatSize(item.SizeBytes),12}  [{item.Risk}]  {item.Name}  ->  {item.Path}{(item.SizeIncomplete ? "（统计不完整）" : "")}");
        }
        Write(lines);
    }

    /// <summary>记录清理开始与起始可用空间（预览模式时在日志中标注）</summary>
    public static void LogCleanStart(int itemCount, long freeBytesBefore, bool dryRun)
    {
        lock (Gate) FailureNotes.Clear();
        Write(new List<string>
        {
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] === 清理开始：{itemCount} 项，C 盘可用 {CacheScanner.FormatSize(freeBytesBefore)}{(dryRun ? "（预览模式，未删除）" : "")} ==="
        });
    }

    /// <summary>记录单个条目的清理结果明细：零值计数不输出；命令式执行用「已执行」而非「删除」</summary>
    public static void LogCleanItem(string name, string path, CleanResult result)
    {
        var parts = new List<string> { $"释放 {CacheScanner.FormatSize(result.FreedBytes)}" };
        if (result.DeletedCount > 0) parts.Add($"删除 {result.DeletedCount}");
        else if (result.ExecutedCount > 0) parts.Add($"已执行 {result.ExecutedCount}");
        if (result.LockedCount > 0) parts.Add($"占用 {result.LockedCount}");
        if (result.PermissionDeniedCount > 0) parts.Add($"权限 {result.PermissionDeniedCount}");
        if (result.OtherFailureCount > 0) parts.Add($"其它失败 {result.OtherFailureCount}");
        if (result.PendingRebootCount > 0) parts.Add($"待重启 {result.PendingRebootCount}");
        if (result.SkippedCount > 0) parts.Add($"跳过 {result.SkippedCount}");
        if (result.RebootScheduleFailedCount > 0) parts.Add($"重启删除登记失败 {result.RebootScheduleFailedCount}（需管理员）");
        if (result.LinkedKeptCount > 0) parts.Add($"目录链接 {result.LinkedKeptCount}（未跟随，非失败）");
        if (result.ReadOnlyDeletedCount > 0) parts.Add($"已处理只读文件 {result.ReadOnlyDeletedCount} 个");
        if (result.ProtectedKeptCount > 0) parts.Add($"保留受保护路径 {result.ProtectedKeptCount} 个");
        var detail = string.IsNullOrWhiteSpace(result.Detail) ? "" : " " + result.Detail;
        Write(new List<string>
        {
            $"  [{DateTime.Now:HH:mm:ss}] {name}: {string.Join("，", parts)}{detail}  ({path})"
        });
    }

    public static void LogItemStart(string name, string path) => Write(new List<string>
    {
        $"  [{DateTime.Now:HH:mm:ss}] 正在处理 {name} ({path})"
    });

    /// <summary>记录清理汇总：总量、磁盘可用空间前后差、失败明细，并清空本轮失败缓存</summary>
    public static void LogCleanSummary(CleanResult total, long freeBefore, long freeAfter)
    {
        List<string> notes;
        lock (Gate)
        {
            notes = new List<string>(FailureNotes);
            FailureNotes.Clear();
        }

        var lines = new List<string>
        {
            $"  [{DateTime.Now:HH:mm:ss}] 清理汇总：文件累计 {CacheScanner.FormatSize(total.FreedBytes)}，" +
            $"C 盘可用 {CacheScanner.FormatSize(freeBefore)} -> {CacheScanner.FormatSize(freeAfter)}（净增 {CacheScanner.FormatSize(Math.Max(0, freeAfter - freeBefore))}）"
        };
        if (total.LinkedKeptCount > 0)
            lines.Add($"  提示：保留目录链接 {total.LinkedKeptCount} 个（重解析点，未跟随，不计入失败）");
        if (total.FailureGroups is { Count: > 0 } groups)
        {
            lines.Add($"  失败分组 {groups.Count} 组（涉及 {groups.Sum(g => g.Count)} 个路径）：");
            foreach (var g in groups)
                lines.Add($"    [{g.KindLabel}] {g.Directory}：{g.Count} 个{(g.Samples is { Count: > 0 } s ? $"，示例 {string.Join("、", s)}" : "")}");
        }
        if (notes.Count > 0)
        {
            lines.Add($"  失败明细 {notes.Count} 条：");
            lines.AddRange(notes.Select(n => "    " + n));
        }
        Write(lines);
    }

    private static void Write(List<string> lines)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var file = Path.Combine(LogDir, $"clean-{DateTime.Now:yyyyMMdd}.log");
            lock (Gate)
            {
                File.AppendAllLines(file, lines);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"审计日志写入失败: {ex.Message}");
        }
    }
}
