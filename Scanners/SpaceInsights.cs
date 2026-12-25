namespace CacheCleaner;

/// <summary>可一次移除的空目录链：自身 + 全部空后代；体积恒为 0，项数有意义</summary>
internal sealed record EmptyDirectoryChain(string Path, int DirectoryCount);

/// <param name="Chains">空目录链（按路径排序；链在其最高可移除处报告一次）</param>
/// <param name="DirectoriesVisited">检查过的目录数</param>
/// <param name="UnreadableSkipped">因不可读而跳过、无法判定的目录数</param>
/// <param name="LinksSkipped">跳过的目录链接（reparse point）条目数</param>
internal sealed record EmptyDirectoryScan(
    IReadOnlyList<EmptyDirectoryChain> Chains,
    int DirectoriesVisited,
    int UnreadableSkipped,
    int LinksSkipped);

/// <summary>空间分析洞察：空目录链发现、大文件陈旧度（非视觉 API）</summary>
internal static class SpaceInsights
{
    /// <summary>
    /// 找出 root 下的空目录链：真空目录，以及「只包含空子目录」的整链。
    /// 链在其最高可移除处报告一次（父目录非空或父为扫描根）；整链可一次移除。
    /// 含文件、目录链接或不可读子项的目录不算空；不跟随链接；响应取消。
    /// </summary>
    internal static EmptyDirectoryScan FindEmptyDirectories(
        string root, CancellationToken token, IProgress<string>? progress = null)
    {
        root = Path.GetFullPath(root);
        if (PathProtection.HasLinkedAncestor(root))
            throw new IOException("请选择实际目录，不能使用目录链接。");

        var rootNode = new Node { Path = root };
        var pending = new Stack<Node>();
        pending.Push(rootNode);
        int visited = 0, unreadable = 0, links = 0;

        // 先建树（pre-order），含链接/文件/不可读标记
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            visited++;
            if (progress != null && visited % 500 == 0)
                progress.Report($"空目录扫描：已检查 {visited:N0} 个目录 · {node.Path}");
            try
            {
                foreach (var info in new DirectoryInfo(node.Path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            node.HasLinkEntry = true;
                            links++;
                            continue;
                        }
                        if ((info.Attributes & FileAttributes.Directory) != 0)
                        {
                            var child = new Node { Path = info.FullName, Parent = node };
                            node.Children.Add(child);
                            pending.Push(child);
                        }
                        else
                        {
                            node.HasFiles = true;
                        }
                    }
                    catch (IOException) { node.HasUnreadable = true; unreadable++; }
                    catch (UnauthorizedAccessException) { node.HasUnreadable = true; unreadable++; }
                }
            }
            catch (IOException) { node.SelfUnreadable = true; unreadable++; }
            catch (UnauthorizedAccessException) { node.SelfUnreadable = true; unreadable++; }
        }

        // 后序聚合：子树目录数 + 是否「全空链」（无文件、无链接、无不可读）
        var order = new List<Node>();
        var post = new Stack<(Node Node, bool Done)>();
        post.Push((rootNode, false));
        while (post.TryPop(out var work))
        {
            if (work.Done) { order.Add(work.Node); continue; }
            post.Push((work.Node, true));
            foreach (var child in work.Node.Children) post.Push((child, false));
        }
        foreach (var node in order)
        {
            bool fileless = !node.HasFiles && !node.HasLinkEntry && !node.SelfUnreadable;
            foreach (var child in node.Children)
            {
                node.SubtreeDirs += child.SubtreeDirs;
                if (!child.Fileless || child.SelfUnreadable) fileless = false;
            }
            node.Fileless = fileless;
        }

        // 链根：自身为空链，且父目录是扫描根或父目录非空链（扫描根本身是上下文，永不报告）
        var chains = order
            .Where(n => n.Fileless && n.Parent != null && (n.Parent == rootNode || !n.Parent.Fileless))
            .Select(n => new EmptyDirectoryChain(n.Path, n.SubtreeDirs))
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new EmptyDirectoryScan(chains, visited, unreadable, links);
    }

    /// <summary>距最后修改的天数（按 UTC 日期差）；不可用时返回 null</summary>
    internal static int? StaleDays(string path)
    {
        try
        {
            DateTime last = Directory.Exists(path)
                ? Directory.GetLastWriteTimeUtc(path)
                : File.GetLastWriteTimeUtc(path);
            if (last.Year <= 1601) return null;
            return Math.Max(0, (int)(DateTime.UtcNow.Date - last.Date).TotalDays);
        }
        catch
        {
            return null;
        }
    }

    internal static string StaleText(string path) =>
        StaleDays(path) is { } days ? StaleText(days) : "上次修改时间未知";

    internal static string StaleText(int days) =>
        days <= 0 ? "上次修改：不足 1 天" : $"上次修改：{days} 天前";

    private sealed class Node
    {
        public required string Path { get; init; }
        public Node? Parent { get; init; }
        public List<Node> Children { get; } = [];
        public bool HasFiles;
        public bool HasLinkEntry;
        public bool HasUnreadable;
        public bool SelfUnreadable;
        public bool Fileless;
        public int SubtreeDirs = 1;
    }
}
