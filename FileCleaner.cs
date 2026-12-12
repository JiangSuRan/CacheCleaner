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
        int deleted = 0, locked = 0, denied = 0, other = 0, pending = 0, protectedCount = 0, readOnlyDeleted = 0;
        var lockedSamples = new List<string>(8);
        bool checkChildProtection = PathProtection.HasProtectedDescendant(path);

        CleanResult Result() => new(freed, deleted, locked, denied, other, pending)
        {
            Detail = $"已处理只读文件 {readOnlyDeleted} 个；保留受保护路径 {protectedCount} 个",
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

        void Failure(string entry, Exception error)
        {
            if (error is UnauthorizedAccessException) denied++; else other++;
            CleanLog.NoteFailure($"无法处理 {entry}: {error.Message}");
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
                    CleanLog.NoteFailure($"保留目录链接: {directory}");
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
                            if (!CacheScanner.DryRun && AppSettings.EnableRebootDelete
                                && pending < MaxRebootQueuePerItem
                                && CacheScanner.ScheduleDeleteOnReboot(file))
                                pending++;
                            else
                            {
                                locked++;
                                CleanLog.NoteFailure($"文件被占用 {file}: {ex.Message}");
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
