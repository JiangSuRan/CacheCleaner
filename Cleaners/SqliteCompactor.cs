using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CacheCleaner;

internal sealed record SqliteTarget(string DbPath, string AppLabel, string[] GuardProcesses, long EstimatedReclaimable);

internal static class SqliteCompactor
{
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 0x00000001;
    private const int SQLITE_OPEN_READWRITE = 0x00000002;
    private const long MinReportReclaimBytes = 2L * 1024 * 1024;
    private const long MinLargeDbBytes = 25L * 1024 * 1024;

    private static readonly Lazy<bool> Available = new(() =>
    {
        try
        {
            if (NativeLibrary.TryLoad("winsqlite3.dll", out var handle))
            {
                NativeLibrary.Free(handle);
                return true;
            }
        }
        catch { }
        return false;
    });

    internal static bool IsAvailable => Available.Value;

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_close_v2(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSqlUtf8, int nByte, out IntPtr ppStmt, out IntPtr pzTail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errmsg);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern void sqlite3_free(IntPtr ptr);

    private static byte[] ToUtf8Z(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var buf = new byte[bytes.Length + 1];
        Buffer.BlockCopy(bytes, 0, buf, 0, bytes.Length);
        return buf;
    }

    internal static long EstimateReclaimableBytes(string dbPath)
    {
        if (!IsAvailable || !File.Exists(dbPath)) return 0;
        long walSize = File.Exists(dbPath + "-wal") ? TryGetFileLength(dbPath + "-wal") : 0;
        IntPtr db = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(ToUtf8Z(dbPath), out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK)
                return 0;
            sqlite3_busy_timeout(db, 300);
            long pageSize = QueryInt64(db, "PRAGMA page_size;");
            long freePages = QueryInt64(db, "PRAGMA freelist_count;");
            if (pageSize <= 0) return 0;
            return Math.Max(0, pageSize * freePages) + walSize;
        }
        catch { return 0; }
        finally
        {
            if (db != IntPtr.Zero) try { sqlite3_close_v2(db); } catch { }
        }
    }

    internal static CleanResult Vacuum(string dbPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsAvailable)
            return new CleanResult { SkippedCount = 1, Detail = "系统缺少 winsqlite3.dll，跳过数据库压缩" };
        if (!File.Exists(dbPath)) return default;
        if (PathProtection.IsProtectedOrLinked(dbPath))
            return new CleanResult { SkippedCount = 1, Detail = "保留受保护路径或目录链接" };

        long beforeTotal = TotalDbSize(dbPath);
        if (CacheScanner.DryRun)
        {
            long est = EstimateReclaimableBytes(dbPath);
            return new CleanResult(est, est > 0 ? 1 : 0, 0, 0, 0, 0) { Detail = "预览：预计回收 SQLite 空闲页" };
        }

        IntPtr db = IntPtr.Zero;
        try
        {
            int rc = sqlite3_open_v2(ToUtf8Z(dbPath), out db, SQLITE_OPEN_READWRITE, IntPtr.Zero);
            if (rc != SQLITE_OK)
                return new CleanResult(0, 0, 1, 0, 0, 0) { Detail = "无法打开数据库（可能正在被占用）", LockedSamplePaths = [dbPath] };

            sqlite3_busy_timeout(db, 2000);

            var integrity = QueryString(db, "PRAGMA quick_check;");
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                return new CleanResult { SkippedCount = 1, Detail = $"数据库完整性检查未通过（{integrity ?? "未知"}），已跳过避免损坏" };

            ct.ThrowIfCancellationRequested();
            if (!Exec(db, "VACUUM;", out var err))
            {
                bool locked = err.Contains("locked", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("busy", StringComparison.OrdinalIgnoreCase);
                if (locked)
                    return new CleanResult(0, 0, 1, 0, 0, 0) { Detail = $"数据库被占用：{err}", LockedSamplePaths = [dbPath] };
                CleanLog.NoteFailure($"SQLite VACUUM 失败 {dbPath}: {err}");
                return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = err };
            }

            Exec(db, "PRAGMA optimize;", out _);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            CleanLog.NoteFailure($"SQLite VACUUM 异常 {dbPath}: {ex.Message}");
            return new CleanResult(0, 0, 0, 0, 1, 0) { Detail = ex.Message };
        }
        finally
        {
            if (db != IntPtr.Zero) try { sqlite3_close_v2(db); } catch { }
        }

        long afterTotal = TotalDbSize(dbPath);
        long freed = Math.Max(0, beforeTotal - afterTotal);
        return new CleanResult(freed, 1, 0, 0, 0, 0)
        {
            Detail = $"无损压缩完成：{CacheScanner.FormatSize(beforeTotal)} -> {CacheScanner.FormatSize(afterTotal)}"
        };
    }

    internal static void ScanTargets(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        if (!IsAvailable) return;

        var candidates = new List<(string DbPath, string Label, string[] Guards)>();

        var browsers = new (string RelRoot, string Label, string[] Guards)[]
        {
            (@"Microsoft\Edge\User Data", "Edge", ["msedge"]),
            (@"Google\Chrome\User Data", "Chrome", ["chrome"]),
            (@"BraveSoftware\Brave-Browser\User Data", "Brave", ["brave"]),
            (@"Vivaldi\User Data", "Vivaldi", ["vivaldi"])
        };
        string[] chromiumDbs = ["History", "Favicons", "Web Data", "Network Action Predictor", "Shortcuts", "Top Sites"];

        foreach (var (relRoot, label, guards) in browsers)
        {
            ct.ThrowIfCancellationRequested();
            var userData = Path.Combine(ctx.LocalAppData, relRoot);
            if (!Directory.Exists(userData)) continue;
            IEnumerable<string> profiles;
            try { profiles = Directory.GetDirectories(userData); } catch { continue; }
            foreach (var profile in profiles)
            {
                var pName = Path.GetFileName(profile);
                if (!pName.Equals("Default", StringComparison.OrdinalIgnoreCase)
                    && !pName.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var dbName in chromiumDbs)
                {
                    var dbPath = Path.Combine(profile, dbName);
                    if (File.Exists(dbPath))
                        candidates.Add((dbPath, $"{label} {pName} {dbName}", guards));
                }
            }
        }

        var ffRoot = Path.Combine(ctx.AppData, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(ffRoot))
        {
            string[] ffDbs = ["places.sqlite", "favicons.sqlite", "cookies.sqlite", "content-prefs.sqlite"];
            try
            {
                foreach (var profile in Directory.GetDirectories(ffRoot))
                {
                    var pName = Path.GetFileName(profile);
                    foreach (var dbName in ffDbs)
                    {
                        var dbPath = Path.Combine(profile, dbName);
                        if (File.Exists(dbPath))
                            candidates.Add((dbPath, $"Firefox {pName} {dbName}", ["firefox"]));
                    }
                }
            }
            catch { }
        }

        var ideStates = new (string RelPath, string Label, string[] Guards)[]
        {
            (@"Code\User\globalStorage\state.vscdb", "VS Code 全局状态库", ["Code"]),
            (@"Cursor\User\globalStorage\state.vscdb", "Cursor 全局状态库", ["Cursor"]),
            (@"Positron\User\globalStorage\state.vscdb", "Positron 全局状态库", ["Positron"]),
            (@"Trae CN\User\globalStorage\state.vscdb", "Trae CN 全局状态库", ["Trae CN"])
        };
        foreach (var (rel, label, guards) in ideStates)
        {
            var dbPath = Path.Combine(ctx.AppData, rel);
            if (File.Exists(dbPath))
                candidates.Add((dbPath, label, guards));
        }

        foreach (var (dbPath, label, guards) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (AppSettings.IsExcluded(dbPath) || PathProtection.IsProtectedOrLinked(dbPath)) continue;

            long fileSize = TotalDbSize(dbPath);
            if (fileSize < 4L * 1024 * 1024) continue;

            long reclaimable = EstimateReclaimableBytes(dbPath);
            if (reclaimable < MinReportReclaimBytes && !(fileSize >= MinLargeDbBytes && reclaimable >= 512L * 1024))
                continue;

            total++;
            current++;
            progress?.Report((current, total, $"SQLite 压缩 · {label}"));
            items.Add(new CacheItem
            {
                Name = $"[SQLite 优化] {label}",
                Category = "SQLite 优化",
                Path = dbPath,
                Desc = $"无损 VACUUM 压缩 SQLite 空闲页（当前库 {CacheScanner.FormatSize(fileSize)}，不丢失书签/历史/设置）",
                Risk = RiskLevel.Safe,
                Exists = true,
                SizeBytes = reclaimable,
                GuardProcesses = [.. guards],
                RuleCleanMode = "sqlite",
                SqliteTarget = new SqliteTarget(dbPath, label, guards, reclaimable)
            });
        }
    }

    private static long TotalDbSize(string dbPath) =>
        TryGetFileLength(dbPath) + TryGetFileLength(dbPath + "-wal") + TryGetFileLength(dbPath + "-shm");

    private static long TryGetFileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private static long QueryInt64(IntPtr db, string sql)
    {
        if (sqlite3_prepare_v2(db, ToUtf8Z(sql), -1, out var stmt, out _) != SQLITE_OK) return 0;
        try { return sqlite3_step(stmt) == SQLITE_ROW ? sqlite3_column_int64(stmt, 0) : 0; }
        finally { sqlite3_finalize(stmt); }
    }

    private static string? QueryString(IntPtr db, string sql)
    {
        if (sqlite3_prepare_v2(db, ToUtf8Z(sql), -1, out var stmt, out _) != SQLITE_OK) return null;
        try
        {
            if (sqlite3_step(stmt) != SQLITE_ROW) return null;
            var ptr = sqlite3_column_text(stmt, 0);
            return ptr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(ptr);
        }
        finally { sqlite3_finalize(stmt); }
    }

    private static bool Exec(IntPtr db, string sql, out string error)
    {
        error = "";
        int rc = sqlite3_exec(db, ToUtf8Z(sql), IntPtr.Zero, IntPtr.Zero, out var errPtr);
        if (errPtr != IntPtr.Zero)
        {
            try { error = Marshal.PtrToStringUTF8(errPtr) ?? ""; }
            finally { sqlite3_free(errPtr); }
        }
        return rc == SQLITE_OK;
    }
}
