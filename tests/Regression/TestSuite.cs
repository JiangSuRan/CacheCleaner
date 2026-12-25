using System.Reflection;

/// <summary>
/// 独立测试套件的入口约定：测试程序集内实现 ITestSuite 的类按 "--&lt;Key&gt;" 分发，
/// 新增套件只加文件，不改 Program.cs。
/// </summary>
internal interface ITestSuite
{
    /// <summary>命令行开关名，不含 "--"。</summary>
    string Key { get; }

    int Run(string[] args);
}

internal static class TestSuite
{
    public static bool TryRun(string key, string[] args, out int code)
    {
        foreach (var type in typeof(ITestSuite).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(ITestSuite).IsAssignableFrom(type)) continue;
            var suite = (ITestSuite)Activator.CreateInstance(type)!;
            if (!string.Equals(suite.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            try { code = suite.Run(args); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL --{key}: {ex}");
                code = 1;
            }
            return true;
        }
        Console.Error.WriteLine($"未找到测试套件：--{key}");
        code = 2;
        return true;
    }
}

internal static class Check
{
    public static void True(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    public static void False(bool condition, string description) => True(!condition, description);

    public static void Equal<T>(T expected, T actual, string description) =>
        True(EqualityComparer<T>.Default.Equals(expected, actual), $"{description}（期望 {expected}，实际 {actual}）");

    public static TException Throws<TException>(Action action, string description) where TException : Exception
    {
        try { action(); }
        catch (TException ex) { Console.WriteLine("PASS " + description); return ex; }
        throw new Exception("FAIL " + description + "（未抛出 " + typeof(TException).Name + "）");
    }

    /// <summary>建一个一次性夹具目录，调用方负责整个删除。</summary>
    public static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "cachecleaner-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
