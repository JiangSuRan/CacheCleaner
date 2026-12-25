using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CacheCleaner;

internal sealed record DuplicateGroup(long FileSize, string HashHex, List<string> Files)
{
    public long ReclaimableBytes => Files.Count > 1 ? FileSize * (Files.Count - 1) : 0;
}

internal static class DuplicateFileScanner
{
    private const int SampleChunkBytes = 4096;

    private static readonly HashSet<string> SkipFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "WinSxS", "System Volume Information", "$Recycle.Bin"
    };

    internal static List<DuplicateGroup> Scan(
        string rootDir,
        long minSizeBytes,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        rootDir = Path.GetFullPath(rootDir);
        if (PathProtection.HasLinkedAncestor(rootDir))
            throw new IOException("请选择实际目录，不能使用目录链接。");

        progress?.Report("阶段 1/3：按文件体积分组...");
        var bySize = new Dictionary<long, List<string>>();
        int scannedFiles = 0;

        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var di = new DirectoryInfo(dir);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var info in di.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var attrs = info.Attributes;
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            if (!SkipFolderNames.Contains(info.Name))
                                stack.Push(info.FullName);
                        }
                        else if (info is FileInfo fi)
                        {
                            scannedFiles++;
                            if (fi.Length < minSizeBytes) continue;
                            if (!bySize.TryGetValue(fi.Length, out var list))
                                bySize[fi.Length] = list = [];
                            list.Add(fi.FullName);
                        }
                    }
                    catch { }
                }
                if (scannedFiles % 500 == 0)
                    progress?.Report($"阶段 1/3：已遍历 {scannedFiles:N0} 个文件...");
            }
            catch { }
        }

        var sizeCandidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
        if (sizeCandidates.Count == 0) return [];

        progress?.Report($"阶段 2/3：对 {sizeCandidates.Sum(x => x.Value.Count):N0} 个同体积文件计算快速指纹...");
        var byPartial = new ConcurrentDictionary<string, ConcurrentBag<string>>(StringComparer.Ordinal);
        var parallelOpts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount),
            CancellationToken = ct
        };

        var allPartialTasks = sizeCandidates.SelectMany(kv => kv.Value.Select(f => (kv.Key, File: f))).ToList();
        int partialDone = 0;
        Parallel.ForEach(allPartialTasks, parallelOpts, item =>
        {
            var hash = ComputePartialHash(item.File, item.Key);
            if (hash != null)
            {
                var key = $"{item.Key}:{hash}";
                byPartial.GetOrAdd(key, _ => []).Add(item.File);
            }
            int done = Interlocked.Increment(ref partialDone);
            if (done % 100 == 0)
                progress?.Report($"阶段 2/3：快速指纹 {done:N0} / {allPartialTasks.Count:N0}");
        });

        var partialCandidates = byPartial.Where(kv => kv.Value.Count > 1)
            .Select(kv => (Size: long.Parse(kv.Key.Split(':')[0]), Files: kv.Value.ToList()))
            .ToList();
        if (partialCandidates.Count == 0) return [];

        progress?.Report($"阶段 3/3：对 {partialCandidates.Sum(x => x.Files.Count):N0} 个疑似重复文件做全量 SHA-256 校验...");
        var byFull = new ConcurrentDictionary<string, ConcurrentBag<(long Size, string File)>>(StringComparer.Ordinal);
        var fullItems = partialCandidates.SelectMany(g => g.Files.Select(f => (g.Size, File: f))).ToList();
        int fullDone = 0;

        Parallel.ForEach(fullItems, parallelOpts, item =>
        {
            var fullHash = ComputeFullSha256(item.File, ct);
            if (fullHash != null)
                byFull.GetOrAdd(fullHash, _ => []).Add(item);
            int done = Interlocked.Increment(ref fullDone);
            if (done % 20 == 0)
                progress?.Report($"阶段 3/3：全量哈希 {done:N0} / {fullItems.Count:N0}");
        });

        var results = new List<DuplicateGroup>();
        foreach (var (hash, bag) in byFull)
        {
            var list = bag.ToList();
            if (list.Count < 2) continue;
            var sortedFiles = list.Select(x => x.File)
                .OrderBy(f => TryLastWriteUtc(f))
                .ThenBy(f => f.Length)
                .ToList();
            results.Add(new DuplicateGroup(list[0].Size, hash, sortedFiles));
        }

        return results.OrderByDescending(g => g.ReclaimableBytes).ToList();
    }

    private static DateTime TryLastWriteUtc(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); } catch { return DateTime.MaxValue; }
    }

    private static string? ComputePartialHash(string filePath, long length)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = SHA256.Create();
            if (length <= SampleChunkBytes * 2)
            {
                return Convert.ToHexString(sha.ComputeHash(fs));
            }
            var buf = new byte[SampleChunkBytes * 2];
            int headRead = fs.Read(buf, 0, SampleChunkBytes);
            fs.Seek(-SampleChunkBytes, SeekOrigin.End);
            int tailRead = fs.Read(buf, SampleChunkBytes, SampleChunkBytes);
            return Convert.ToHexString(sha.ComputeHash(buf, 0, headRead + tailRead));
        }
        catch { return null; }
    }

    private static string? ComputeFullSha256(string filePath, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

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

    internal static bool MoveToRecycleBin(string filePath)
    {
        if (!File.Exists(filePath)) return false;
        if (PathProtection.IsProtectedOrLinked(filePath)) return false;
        return RunOnSta(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = filePath + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        });
    }

    /// <summary>
    /// Shell 的删除/回收站调用在 MTA 线程上行为不可靠（可能不进回收站而直接删除），
    /// 清理引擎跑在线程池上，所以为它临时起一个 STA 线程；调用方已是 STA 则直接执行。
    /// </summary>
    internal static T RunOnSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return action();
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }
}
