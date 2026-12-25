namespace CacheCleaner;

internal static class PathProtection
{
    private static readonly object Gate = new();
    private static string[]? _protectedRoots;

    private static string[] GetProtectedRoots()
    {
        var cached = _protectedRoots;
        if (cached != null) return cached;
        lock (Gate)
        {
            return _protectedRoots ??= ProtectedPaths()
                .Select(Normalize)
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    internal static void InvalidateCache()
    {
        lock (Gate) _protectedRoots = null;
    }

    internal static bool IsWithin(string path, string root)
    {
        var full = Normalize(path);
        var parent = Normalize(root);
        if (full.Length == 0 || parent.Length == 0) return false;
        return full.Equals(parent, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return ""; }
    }

    private static IEnumerable<string> ProtectedPaths()
    {
        var ctx = new ScanContext();
        foreach (var rule in CleaningRules.All.Where(r => r.Clean == "reportOnly" && r.Kind != "special"))
        {
            var root = rule.Base switch
            {
                BaseFolder.LocalAppData => ctx.LocalAppData,
                BaseFolder.AppData => ctx.AppData,
                BaseFolder.UserProfile => ctx.UserProfile,
                BaseFolder.Windows => ctx.WindowsDir,
                BaseFolder.ProgramData => ctx.ProgramData,
                BaseFolder.LocalLow => ctx.LocalLow,
                _ => CacheScanner.SysRoot
            };
            yield return Path.Combine(root, rule.Path);
        }
        foreach (var agent in AgentCatalog.All)
            if (agent.HomeFullPath is { } home)
                foreach (var relative in agent.NeverTouch)
                    yield return Path.Combine(home, relative);
    }

    internal static bool IsProtected(string path)
    {
        var full = Normalize(path);
        if (full.Length == 0) return false;
        if (full.Split(Path.DirectorySeparatorChar)
            .Any(p => p.Equals("LocalHistory", StringComparison.OrdinalIgnoreCase)))
            return true;
        // reportOnly 的用户数据目录里仍允许清理明确的浏览器/Service Worker 可再生缓存子目录
        if (IsRegenerableCacheInsideProtected(full)) return false;
        var roots = GetProtectedRoots();
        for (int i = 0; i < roots.Length; i++)
        {
            var root = roots[i];
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly HashSet<string> CacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CacheStorage", "Cache", "Code Cache", "GPUCache", "DawnCache", "ScriptCache"
    };

    /// <summary>
    /// 用户数据保护根内仍被放行的缓存子目录：
    /// WebStorage&lt;来源&gt;\CacheStorage、profile_explorer 下的 Cache/Code Cache/CacheStorage、
    /// Service Worker\CacheStorage。只匹配这些明确的 Chromium 缓存目录名，不含 IndexedDB/Local Storage 等用户状态。
    /// </summary>
    private static bool IsRegenerableCacheInsideProtected(string full)
    {
        var parts = full.Split(Path.DirectorySeparatorChar);
        for (int i = 1; i < parts.Length; i++)
        {
            if (!CacheDirNames.Contains(parts[i])) continue;
            for (int j = 0; j < i; j++)
            {
                if (parts[j].Equals("WebStorage", StringComparison.OrdinalIgnoreCase)
                    || parts[j].Equals("profile_explorer", StringComparison.OrdinalIgnoreCase)
                    || parts[j].Equals("Service Worker", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    internal static bool HasProtectedDescendant(string directoryPath)
    {
        var full = Normalize(directoryPath);
        if (full.Length == 0) return false;
        var prefix = full + Path.DirectorySeparatorChar;
        var roots = GetProtectedRoots();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool HasLinkedAncestor(string path)
    {
        try
        {
            for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if (current.Length <= 3) break;
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        catch { }
        return false;
    }

    internal static bool IsProtectedOrLinked(string path) => IsProtected(path) || HasLinkedAncestor(path);
}
