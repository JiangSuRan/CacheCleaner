using System.Diagnostics;
using System.IO.Enumeration;

namespace CacheCleaner;

internal sealed class CleaningCancelledException(CleanResult partial, CancellationToken token)
    : OperationCanceledException("已取消，当前项目已完成部分处理", token)
{
    internal CleanResult Partial { get; } = partial;
}

internal static class FileCleaner
{
    private const int MaxRebootQueuePerItem = 200;
    private const int MaxLockedPathList = 2000;

    internal static (long Bytes, bool Complete) Measure(string path, CancellationToken token) =>
        MeasureFilesFiltered(path, "*", true, null, token, null, skipProtected: false);

    internal static (long Bytes, bool Complete) MeasureFiles(string path, string pattern, bool recursive, CancellationToken token) =>
        MeasureFilesFiltered(path, pattern, recursive, null, token, null, skipProtected: false);

    internal static (long Bytes, bool Complete) MeasureFilesFiltered(
        string path,
        string pattern,
        bool recursive,
        DateTime? cutoff,
        CancellationToken token,
        IReadOnlyList<string>? excludePatterns = null,
        bool skipProtected = false)
    {
        long bytes = 0;
        bool complete = true;
        if (!Directory.Exists(path)) return (0, true);
        if (skipProtected && (PathProtection.IsProtected(path) || PathProtection.HasLinkedAncestor(path)))
            return (0, true);

        bool checkChildProtection = skipProtected && PathProtection.HasProtectedDescendant(path);
        var stack = new Stack<string>();
        stack.Push(path);

        while (stack.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) { complete = false; continue; }
                if (skipProtected && directory != path && (checkChildProtection || directory.Contains("LocalHistory", StringComparison.OrdinalIgnoreCase))
                    && PathProtection.IsProtected(directory))
                    continue;

                foreach (var file in new DirectoryInfo(directory).EnumerateFiles(pattern))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (cutoff.HasValue && file.LastWriteTime >= cutoff.Value) continue;
                        if (excludePatterns is { Count: > 0 } && MatchesAnyExclude(file.FullName, file.Name, excludePatterns))
                            continue;
                        bytes += file.Length;
                    }
                    catch (IOException) { complete = false; }
                    catch (UnauthorizedAccessException) { complete = false; }
                }

                if (recursive)
                    foreach (var child in Directory.EnumerateDirectories(directory))
                        stack.Push(child);
            }
            catch (IOException) { complete = false; }
            catch (UnauthorizedAccessException) { complete = false; }
        }
        return (bytes, complete);
    }

    /// <summary>
    /// 多线程只读量一棵目录树的总字节数：与串行 MeasureFilesFiltered 同口径（跳过目录链接、不可读计不完整），
    /// 用于 Windows.old 这类几十万文件的大目录，避免单线程量体积把首轮扫描拖到两分钟。
    /// </summary>
    internal static (long Bytes, bool Complete) MeasureTreeParallel(string root, CancellationToken token)
    {
        if (!Directory.Exists(root)) return (0, true);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return (0, false);
        var queue = new System.Collections.Concurrent.ConcurrentQueue<string>();
        queue.Enqueue(root);
        int pending = 1;
        long bytes = 0;
        int incomplete = 0;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 8);
        var tasks = new Task[workers];
        for (int w = 0; w < workers; w++)
        {
            tasks[w] = Task.Run(() =>
            {
                var spin = new SpinWait();
                while (true)
                {
                    if (token.IsCancellationRequested) return;
                    if (queue.TryDequeue(out var directory))
                    {
                        try
                        {
                            long local = 0;
                            bool bad = false;
                            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
                            {
                                if (token.IsCancellationRequested) return;
                                try
                                {
                                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                                    local += file.Length;
                                }
                                catch (IOException) { bad = true; }
                                catch (UnauthorizedAccessException) { bad = true; }
                            }
                            if (local > 0) Interlocked.Add(ref bytes, local);
                            if (bad) Interlocked.Increment(ref incomplete);
                            int children = 0;
                            foreach (var child in Directory.EnumerateDirectories(directory))
                            {
                                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) { Interlocked.Increment(ref incomplete); continue; }
                                queue.Enqueue(child);
                                children++;
                            }
                            if (children > 0) Interlocked.Add(ref pending, children);
                        }
                        catch (IOException) { Interlocked.Increment(ref incomplete); }
                        catch (UnauthorizedAccessException) { Interlocked.Increment(ref incomplete); }
                        Interlocked.Decrement(ref pending);
                    }
                    else
                    {
                        if (Volatile.Read(ref pending) <= 0) return;
                        spin.SpinOnce();
                    }
                }
            }, token);
        }
        try { Task.WaitAll(tasks); }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException)) { }
        token.ThrowIfCancellationRequested();
        return (bytes, incomplete == 0);
    }

    internal static bool MatchesAnyExclude(string fullPath, string fileName, IReadOnlyList<string> excludePatterns)
    {
        for (int i = 0; i < excludePatterns.Count; i++)
        {
            var ex = excludePatterns[i];
            if (string.IsNullOrEmpty(ex)) continue;
            if (FileSystemName.MatchesSimpleExpression(ex, fileName, ignoreCase: true)
                || FileSystemName.MatchesSimpleExpression(ex, fullPath, ignoreCase: true))
                return true;
        }
        return false;
    }

    internal static void DeleteFile(FileInfo file)
    {
        var original = file.Attributes;
        bool readOnly = (original & FileAttributes.ReadOnly) != 0;
        if (readOnly) file.Attributes = original & ~FileAttributes.ReadOnly;
        try { file.Delete(); }
        catch
        {
            if (readOnly && File.Exists(file.FullName))
                try { File.SetAttributes(file.FullName, original); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static CleanResult Clean(string path, string pattern, bool recursive, DateTime? cutoff,
        bool removeEmptyDirectories, CancellationToken token, IProgress<string>? progress = null) =>
        CleanFiltered(path, pattern, recursive, cutoff, removeEmptyDirectories, token, progress, null);

    internal static CleanResult CleanFiltered(string path, string pattern, bool recursive, DateTime? cutoff,
        bool removeEmptyDirectories, CancellationToken token, IProgress<string>? progress,
        IReadOnlyList<string>? excludePatterns)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(path)) return default;
        if (PathProtection.HasLinkedAncestor(path) || PathProtection.IsProtected(path))
            return new CleanResult { SkippedCount = 1, Detail = "保留受保护路径或目录链接" };

        long freed = 0;
        int deleted = 0, locked = 0, denied = 0, other = 0, pending = 0, protectedCount = 0, readOnlyDeleted = 0, linkedKept = 0, scheduleFailed = 0;
        var lockedSamples = new List<string>(8);
        var lockedAll = new List<string>();
        var groupSamples = new Dictionary<FailureKind, List<string>>();
        bool checkChildProtection = PathProtection.HasProtectedDescendant(path);

        int KindFailureCount(FailureKind kind) => kind switch
        {
            FailureKind.Locked => locked,
            FailureKind.Denied => denied,
            _ => other
        };

        void AddGroupSample(FailureKind kind, string entry)
        {
            if (!groupSamples.TryGetValue(kind, out var list)) groupSamples[kind] = list = [];
            if (list.Count < 3) list.Add(entry);
        }

        // 只读/受保护计数走结构化字段（聚合时相加），不再拼接重复的 Detail 文本
        CleanResult Result() => new(freed, deleted, locked, denied, other, pending)
        {
            ReadOnlyDeletedCount = readOnlyDeleted,
            ProtectedKeptCount = protectedCount,
            LinkedKeptCount = linkedKept,
            RebootScheduleFailedCount = scheduleFailed,
            FailureGroups = groupSamples.Count > 0
                ? groupSamples.Select(kv => new FailureGroup(kv.Key, path, KindFailureCount(kv.Key), kv.Value.ToArray())).ToArray()
                : null,
            LockedPaths = lockedAll.Count > 0 ? lockedAll.ToArray() : null,
            LockedSamplePaths = lockedSamples.Count > 0 ? lockedSamples.ToArray() : null
        };

        void CheckCancellation()
        {
            if (token.IsCancellationRequested)
                throw new CleaningCancelledException(Result(), token);
        }

        var visited = new List<string>();
        var stack = new Stack<string>();
        stack.Push(path);
        var watch = Stopwatch.StartNew();
        long lastReport = -1;

        // 权限/系统保护类失败只进分组做诚实汇总（多为 Defender 等受保护目录，成百条逐文件记录是噪声）；
        // 其它失败保留单条记录，因为错误信息各不相同
        void Failure(string entry, Exception error)
        {
            if (error is UnauthorizedAccessException)
            {
                denied++;
                AddGroupSample(FailureKind.Denied, entry);
            }
            else
            {
                other++;
                AddGroupSample(FailureKind.Other, entry);
                CleanLog.NoteFailure($"无法处理 {entry}: {error.Message}");
            }
        }

        while (stack.TryPop(out var directory))
        {
            CheckCancellation();
            try
            {
                if (directory != path && (checkChildProtection || directory.Contains("LocalHistory", StringComparison.OrdinalIgnoreCase))
                    && PathProtection.IsProtected(directory))
                {
                    protectedCount++;
                    continue;
                }
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    // 目录链接是提示不是失败：计数并进汇总提示行，不再混入失败明细
                    linkedKept++;
                    continue;
                }
                visited.Add(directory);
                foreach (var info in new DirectoryInfo(directory).EnumerateFiles(pattern))
                {
                    CheckCancellation();
                    var file = info.FullName;
                    try
                    {
                        if (!CacheScanner.DryRun || cutoff.HasValue) info.Refresh();
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (checkChildProtection && PathProtection.IsProtected(file)) { protectedCount++; continue; }
                        if (cutoff.HasValue && info.LastWriteTime >= cutoff.Value) continue;
                        if (excludePatterns is { Count: > 0 } && MatchesAnyExclude(file, info.Name, excludePatterns))
                            continue;
                        long size = info.Length;
                        bool readOnly = info.IsReadOnly;
                        if (!CacheScanner.DryRun) DeleteFile(info);
                        if (readOnly) readOnlyDeleted++;
                        freed += size;
                        deleted++;
                    }
                    catch (UnauthorizedAccessException ex) { Failure(file, ex); }
                    catch (IOException ex)
                    {
                        bool sharingViolation = (ex.HResult & 0xffff) is 32 or 33;
                        if (sharingViolation)
                        {
                            if (lockedSamples.Count < 8) lockedSamples.Add(file);
                            bool canSchedule = !CacheScanner.DryRun && AppSettings.EnableRebootDelete && pending < MaxRebootQueuePerItem;
                            if (canSchedule && CacheScanner.ScheduleDeleteOnReboot(file))
                                pending++;
                            else
                            {
                                locked++;
                                // 已尝试登记但被拒（如非管理员写不了 PendingFileRenameOperations）：单独可读，不与占用原因混计
                                if (canSchedule) scheduleFailed++;
                                AddGroupSample(FailureKind.Locked, file);
                                // 完整被占用清单（封顶 2000）：供上层一键登记「重启后删除」
                                if (lockedAll.Count < MaxLockedPathList) lockedAll.Add(file);
                            }
                        }
                        else
                        {
                            other++;
                            CleanLog.NoteFailure($"文件读写失败 {file}: {ex.Message}");
                        }
                    }

                    long bucket = watch.ElapsedMilliseconds / 250;
                    if (bucket != lastReport)
                    {
                        lastReport = bucket;
                        progress?.Report($"已处理 {deleted} 个文件 · {CacheScanner.FormatSize(freed)} · {Path.GetFileName(directory)}");
                    }
                }
                if (recursive)
                {
                    foreach (var child in Directory.EnumerateDirectories(directory))
                    {
                        CheckCancellation();
                        stack.Push(child);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException ex) { Failure(directory, ex); }
            catch (UnauthorizedAccessException ex) { Failure(directory, ex); }
        }

        if (removeEmptyDirectories && !CacheScanner.DryRun)
        {
            for (int i = visited.Count - 1; i >= 0; i--)
            {
                CheckCancellation();
                var directory = visited[i];
                if (directory == path) continue;
                try { Directory.Delete(directory, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException ex) { Failure(directory, ex); }
            }
        }
        return Result();
    }
}
