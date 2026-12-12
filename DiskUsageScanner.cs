using System.Diagnostics;

namespace CacheCleaner;

internal sealed class DiskUsageEntry
{
    public required string Path { get; init; }
    public bool IsFile { get; init; }
    public long Bytes { get; set; }
    public long DirectFileBytes { get; set; }
    public int Unreadable { get; set; }
    public int LinksSkipped { get; set; }
    public List<DiskUsageEntry> Children { get; } = [];
}

internal sealed record DiskUsageResult(DiskUsageEntry Root, IReadOnlyList<DiskUsageEntry> LargestFiles, long Files, long Directories);

internal static class DiskUsageScanner
{
    internal static DiskUsageResult Scan(string root, IProgress<string>? progress, CancellationToken token)
    {
        root = Path.GetFullPath(root);
        if (PathProtection.HasLinkedAncestor(root)) throw new IOException("请选择实际目录，不能使用目录链接。");

        var top = new DiskUsageEntry { Path = root };
        var topLargest = new PriorityQueue<DiskUsageEntry, long>();
        var largestGate = new object();
        long totalFiles = 0;
        long totalDirectories = 1;
        long lastReportTick = Environment.TickCount64;

        void ConsiderLargest(DiskUsageEntry file)
        {
            lock (largestGate)
            {
                topLargest.Enqueue(file, file.Bytes);
                if (topLargest.Count > 100) topLargest.Dequeue();
            }
        }

        void MaybeReport(string currentPath)
        {
            if (progress == null) return;
            long now = Environment.TickCount64;
            long prev = Volatile.Read(ref lastReportTick);
            if (now - prev >= 200 && Interlocked.CompareExchange(ref lastReportTick, now, prev) == prev)
            {
                progress.Report($"并行扫描中：{Interlocked.Read(ref totalDirectories):N0} 个目录 / {Interlocked.Read(ref totalFiles):N0} 个文件 · {currentPath}");
            }
        }

        var topChildDirs = new List<DiskUsageEntry>();
        try
        {
            foreach (var info in new DirectoryInfo(top.Path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var attributes = info.Attributes;
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        top.Children.Add(new DiskUsageEntry { Path = info.FullName, IsFile = true, LinksSkipped = 1 });
                        continue;
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        var child = new DiskUsageEntry { Path = info.FullName };
                        top.Children.Add(child);
                        topChildDirs.Add(child);
                    }
                    else
                    {
                        var file = new DiskUsageEntry { Path = info.FullName, IsFile = true, Bytes = ((FileInfo)info).Length };
                        top.Bytes += file.Bytes;
                        top.DirectFileBytes += file.Bytes;
                        Interlocked.Increment(ref totalFiles);
                        ConsiderLargest(file);
                    }
                }
                catch (IOException) { top.Children.Add(new DiskUsageEntry { Path = info.FullName, Unreadable = 1 }); }
                catch (UnauthorizedAccessException) { top.Children.Add(new DiskUsageEntry { Path = info.FullName, Unreadable = 1 }); }
            }
        }
        catch (IOException) { top.Unreadable++; }
        catch (UnauthorizedAccessException) { top.Unreadable++; }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(6, Math.Max(2, Environment.ProcessorCount / 2)),
            CancellationToken = token
        };

        Parallel.ForEach(topChildDirs, parallelOptions, childRoot =>
        {
            ScanSubtree(childRoot, token, ref totalFiles, ref totalDirectories, ConsiderLargest, MaybeReport);
        });

        foreach (var child in top.Children)
        {
            top.Bytes += child.Bytes;
            top.Unreadable += child.Unreadable;
            top.LinksSkipped += child.LinksSkipped;
        }

        return new DiskUsageResult(
            top,
            topLargest.UnorderedItems.Select(i => i.Element).OrderByDescending(i => i.Bytes).ToList(),
            totalFiles,
            totalDirectories);
    }

    private static void ScanSubtree(
        DiskUsageEntry subRoot,
        CancellationToken token,
        ref long totalFiles,
        ref long totalDirectories,
        Action<DiskUsageEntry> considerLargest,
        Action<string> maybeReport)
    {
        var stack = new Stack<(DiskUsageEntry Entry, bool Finish)>();
        stack.Push((subRoot, false));
        var localLargest = new PriorityQueue<DiskUsageEntry, long>();
        long localFiles = 0, localDirs = 0;

        while (stack.TryPop(out var work))
        {
            token.ThrowIfCancellationRequested();
            var entry = work.Entry;
            if (work.Finish)
            {
                foreach (var child in entry.Children)
                {
                    entry.Bytes += child.Bytes;
                    entry.Unreadable += child.Unreadable;
                    entry.LinksSkipped += child.LinksSkipped;
                }
                continue;
            }
            localDirs++;
            stack.Push((entry, true));
            try
            {
                foreach (var info in new DirectoryInfo(entry.Path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = info.Attributes;
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            entry.Children.Add(new DiskUsageEntry { Path = info.FullName, IsFile = true, LinksSkipped = 1 });
                            continue;
                        }
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            var child = new DiskUsageEntry { Path = info.FullName };
                            entry.Children.Add(child);
                            stack.Push((child, false));
                        }
                        else
                        {
                            var file = new DiskUsageEntry { Path = info.FullName, IsFile = true, Bytes = ((FileInfo)info).Length };
                            entry.Bytes += file.Bytes;
                            entry.DirectFileBytes += file.Bytes;
                            localFiles++;
                            localLargest.Enqueue(file, file.Bytes);
                            if (localLargest.Count > 100) localLargest.Dequeue();
                        }
                    }
                    catch (IOException) { entry.Children.Add(new DiskUsageEntry { Path = info.FullName, Unreadable = 1 }); }
                    catch (UnauthorizedAccessException) { entry.Children.Add(new DiskUsageEntry { Path = info.FullName, Unreadable = 1 }); }
                }
            }
            catch (IOException) { entry.Unreadable++; }
            catch (UnauthorizedAccessException) { entry.Unreadable++; }

            if ((localDirs & 0x3F) == 0)
            {
                Interlocked.Add(ref totalDirectories, localDirs);
                Interlocked.Add(ref totalFiles, localFiles);
                localDirs = 0;
                localFiles = 0;
                maybeReport(entry.Path);
            }
        }

        if (localDirs > 0) Interlocked.Add(ref totalDirectories, localDirs);
        if (localFiles > 0) Interlocked.Add(ref totalFiles, localFiles);
        foreach (var (elem, _) in localLargest.UnorderedItems)
            considerLargest(elem);
    }
}
