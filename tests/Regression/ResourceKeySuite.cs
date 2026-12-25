using System.Text.RegularExpressions;

/// <summary>
/// 设计系统键的静态检查：视图与 code-behind 引用的每一个资源键都必须在某处定义过，
/// 设计系统字典之间不得有同名键，浅色与深色两张 token 表的键集合必须一致。
/// DynamicResource 引用到不存在的键不会报错，只会静默失效，所以只能靠扫描源码兜底。
/// </summary>
internal sealed class ResourceKeySuite : ITestSuite
{
    private static readonly Regex Defined = new(@"x:Key=""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex Referenced = new(@"\{(?:Static|Dynamic)Resource\s+([^{}]+?)\}", RegexOptions.Compiled);
    private static readonly Regex CodeDefined = new(
        @"\bResources\.Add\(\s*""([^""]+)""|\bResources\[\s*""([^""]+)""\s*\]\s*=[^=]", RegexOptions.Compiled);
    private static readonly Regex CodeReferenced = new(
        @"\b(?:FindResource|TryFindResource)\(\s*""([^""]+)""\s*\)"
        + @"|\bSetResourceReference\(\s*[^,()]+,\s*""([^""]+)""\s*\)"
        + @"|\bResources\[\s*""([^""]+)""\s*\]\s*[^=]", RegexOptions.Compiled);

    private static readonly string[] Skipped = ["bin", "obj", "_tmp", "tests", "publish", "installer", ".git", ".vs", ".claude"];

    // 两张 token 表运行时二选一，同名是设计使然，重名检测时算同一处定义
    private static readonly string LightTokens = Path.Combine("Themes", "Tokens.Light.xaml");
    private static readonly string DarkTokens = Path.Combine("Themes", "Tokens.Dark.xaml");

    public string Key => "xamlkeys";

    public int Run(string[] args)
    {
        string root = RepoRoot();
        var files = SourceFiles(root).ToList();
        var definitions = new List<(string Key, string Where)>();
        var references = new List<(string Key, string Where)>();

        foreach (string file in files)
        {
            string where = Path.GetRelativePath(root, file);
            bool xaml = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
            int line = 0;
            foreach (string text in File.ReadLines(file))
            {
                line++;
                if (xaml)
                {
                    foreach (Match match in Defined.Matches(text)) definitions.Add((match.Groups[1].Value, where));
                    foreach (Match match in Referenced.Matches(text)) references.Add((match.Groups[1].Value, $"{where}:{line}"));
                }
                else
                {
                    foreach (Match match in CodeDefined.Matches(text))
                        definitions.Add((First(match), where));
                    foreach (Match match in CodeReferenced.Matches(text))
                        references.Add((First(match), $"{where}:{line}"));
                }
            }
        }

        var defined = definitions.Select(definition => definition.Key).ToHashSet(StringComparer.Ordinal);
        var missing = references.Where(r => !defined.Contains(r.Key)).DistinctBy(r => r.Key).ToList();
        foreach (var (key, where) in missing.Take(30)) Console.WriteLine("MISSING " + key + " ← " + where);

        // 页面在自己的 Resources 里遮蔽全局键是合法的；平铺合并进 App 的设计系统字典之间重名则会静默互相覆盖
        var duplicated = definitions.Where(definition => Path.GetDirectoryName(definition.Where) == "Themes")
            .GroupBy(definition => definition.Key)
            .Where(group => group.Select(definition => Source(definition.Where)).Distinct().Count() > 1)
            .Select(group => (group.Key, Files: string.Join(", ", group.Select(definition => definition.Where).Distinct())))
            .ToList();
        foreach (var (key, sources) in duplicated.Take(30)) Console.WriteLine("DUPLICATE " + key + " ← " + sources);

        var light = definitions.Where(d => d.Where == LightTokens).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var dark = definitions.Where(d => d.Where == DarkTokens).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var unsynced = new SortedSet<string>(light, StringComparer.Ordinal);
        unsynced.SymmetricExceptWith(dark);
        foreach (string key in unsynced.Take(60)) Console.WriteLine("THEMEONLY " + key);

        Check.True(files.Count >= 20 && defined.Count >= 150 && references.Count >= 300 && light.Count >= 50,
            $"扫描到了源码与资源键（文件 {files.Count}，已定义 {defined.Count}，引用 {references.Count}，token {light.Count}）");
        Check.Equal(0, missing.Count, $"引用的资源键都有定义（未定义 {missing.Count} 个）");
        Check.Equal(0, duplicated.Count, $"设计系统字典之间没有同名键（重复 {duplicated.Count} 个）");
        Check.Equal(0, unsynced.Count, $"浅色与深色 token 表的键集合一致（浅 {light.Count}，深 {dark.Count}，不一致 {unsynced.Count} 个）");
        Console.WriteLine($"XAMLKEYS_OK files={files.Count} keys={defined.Count} references={references.Count}");
        return 0;
    }

    private static string First(Match match) => match.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;

    private static string Source(string where) => where == LightTokens || where == DarkTokens ? "Themes.Tokens" : where;

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CacheCleaner.csproj"))) return directory.FullName;
        throw new DirectoryNotFoundException("找不到 CacheCleaner.csproj 所在的仓库根目录");
    }

    private static IEnumerable<string> SourceFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            foreach (string file in Directory.EnumerateFiles(directory))
                if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    yield return file;
            foreach (string child in Directory.EnumerateDirectories(directory))
                if (!Skipped.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase)) pending.Push(child);
        }
    }
}
