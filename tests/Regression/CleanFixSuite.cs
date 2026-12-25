using System.Diagnostics;
using System.Reflection;

namespace CacheCleaner.Test;

/// <summary>
/// cleanfix 套件：清理失效修复与结果诚实化。
/// 覆盖：WinSxS 提前分发与 schtasks 兜底（命令注入缝）、升级残留实测、失败分组与完整被占用清单、
/// ExecutedCount 语义、0 B 条目跳过、Detail 去重、日志可读格式。
/// 全程不真实执行 DISM/cleanmgr/schtasks/ipconfig，不触碰注册表，只删自建临时目录。
/// </summary>
sealed class CleanFixSuite : ITestSuite
{
    public string Key => "cleanfix";

    static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static object Invoke(string type, string method, params object[] args) =>
        typeof(CacheScanner).Assembly.GetType("CacheCleaner." + type)!
            .GetMethod(method, Hidden)!.Invoke(null, args)!;

    static T ReadStatic<T>(string type, string name) =>
        (T)typeof(CacheScanner).Assembly.GetType("CacheCleaner." + type)!.GetField(name, Hidden)!.GetValue(null)!;

    static void WriteStatic(string type, string name, object? value) =>
        typeof(CacheScanner).Assembly.GetType("CacheCleaner." + type)!.GetField(name, Hidden)!.SetValue(null, value);

    static List<string> FailureNotes() => ReadStatic<List<string>>("CleanLog", "FailureNotes");

    public int Run(string[] args)
    {
        try
        {
            TestWinSxsDispatch();
            TestDismFallbackViaHook();
            TestUpgradeRemnantMeasurement();
            TestFailureGroupsAndLockedPaths();
            TestRebootScheduleFailureReadability();
            TestResultAggregation();
            TestExecutedCountSemantics();
            TestZeroByteSkip();
            TestCleanLogFormat();
            Console.WriteLine("CLEANFIX_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            CacheScanner.DryRun = false;
            WriteStatic("CacheScanner", "TestCommandHook", null);
            WriteStatic("CleanLog", "LogDirOverride", null);
        }
    }

    static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    static void MakeJunction(string junction, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        p.WaitForExit();
        Check.Equal(0, p.ExitCode, "建立 junction 夹具");
    }

    // ---------- 1. WinSxS：具名分发先于路径校验，且仅限精确根 ----------
    static void TestWinSxsDispatch()
    {
        string winSxs = Path.Combine(WinDir, "WinSxS");
        Check.True((bool)Invoke("PathSafety", "IsSafeToClean", winSxs, false) == false, "PathSafety 仍拦截 WinSxS（校验本身未放宽）");
        Check.False((bool)Invoke("PathSafety", "IsSafeToClean", @"C:\Windows\System32\drivers", false), "PathSafety 仍拦截 System32\\drivers");
        Check.True((bool)Invoke("CacheScanner", "IsWinSxsRootPath", winSxs), "IsWinSxsRootPath 认可精确系统根");
        Check.True((bool)Invoke("CacheScanner", "IsWinSxsRootPath", winSxs.ToLowerInvariant()), "IsWinSxsRootPath 大小写不敏感");
        Check.False((bool)Invoke("CacheScanner", "IsWinSxsRootPath", winSxs + @"\Temp"), "WinSxS 子目录不算精确根");
        Check.False((bool)Invoke("CacheScanner", "IsWinSxsRootPath", WinDir), "Windows 目录不算精确根");
        Check.False((bool)Invoke("CacheScanner", "IsWinSxsRootPath", "（命令式清理）"), "命令式占位路径不算精确根");
        Check.False((bool)Invoke("CacheScanner", "IsWinSxsRootPath", ""), "空路径不算精确根");

        CacheScanner.DryRun = true;
        var exact = new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs, Exists = true, SizeBytes = 0 };
        var exactResult = CacheScanner.CleanItem(exact);
        Check.Equal(0, exactResult.SkippedCount, "WinSxS 精确根不再被路径校验拦截");
        Check.Equal(1, exactResult.ExecutedCount, "WinSxS 精确根进入维护分发（预览记已执行）");
        Check.Equal(0, exactResult.DeletedCount, "WinSxS 不再用删除计数冒充");

        var lower = new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs.ToLowerInvariant(), Exists = true, SizeBytes = 0 };
        Check.Equal(1, CacheScanner.CleanItem(lower).ExecutedCount, "WinSxS 条目路径匹配大小写不敏感");

        var wrong = new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = WinDir, Exists = true, SizeBytes = 0 };
        var wrongResult = CacheScanner.CleanItem(wrong);
        Check.Equal(0, wrongResult.ExecutedCount, "非精确根不触发 DISM 分发");
        Check.Equal(1, wrongResult.SkippedCount, "非精确根仍走路径校验并被拦截");
    }

    // ---------- 2. DISM 拒绝访问 → schtasks 官方维护任务兜底（假命令实现） ----------
    static void TestDismFallbackViaHook()
    {
        string winSxs = Path.Combine(WinDir, "WinSxS");
        CacheScanner.DryRun = false;

        var calls = new List<string>();
        WriteStatic("CacheScanner", "TestCommandHook", (Func<string, string, int, CancellationToken, (bool, string)>)((file, _, _, _) =>
        {
            calls.Add(file);
            return file == "Dism.exe" ? (false, "错误：0x80070005 拒绝访问。") : (true, "成功: 已尝试运行任务。");
        }));
        var fallback = CacheScanner.CleanItem(new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs, Exists = true });
        Check.True(calls.Contains("schtasks"), "DISM 0x80070005 后触发官方计划任务兜底（假实现）");
        Check.Equal(1, fallback.ExecutedCount, "兜底成功记为已执行");
        Check.Equal(0, fallback.OtherFailureCount, "兜底成功不算失败");
        Check.True(fallback.Detail?.Contains("已触发系统维护任务") == true && fallback.Detail?.Contains("未知") == true,
            "兜底结果注明释放量未知");

        calls.Clear();
        WriteStatic("CacheScanner", "TestCommandHook", (Func<string, string, int, CancellationToken, (bool, string)>)((file, _, _, _) =>
            file == "Dism.exe" ? (false, "错误：0x80070005 拒绝访问。") : (false, "错误：任务不存在。")));
        var bothFailed = CacheScanner.CleanItem(new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs, Exists = true });
        Check.Equal(1, bothFailed.OtherFailureCount, "兜底也失败时诚实计入失败");
        Check.True(bothFailed.Detail?.Contains("0x80070005") == true, "兜底失败时保留可读原因");

        calls.Clear();
        WriteStatic("CacheScanner", "TestCommandHook", (Func<string, string, int, CancellationToken, (bool, string)>)((file, _, _, _) =>
            file == "Dism.exe" ? (false, "错误：0x800f081f 源文件缺失。") : (true, "")));
        var otherError = CacheScanner.CleanItem(new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs, Exists = true });
        Check.False(calls.Contains("schtasks"), "非拒绝类 DISM 失败不触发计划任务兜底");
        Check.Equal(1, otherError.OtherFailureCount, "非拒绝类失败如实计数");
        Check.True(otherError.Detail?.Contains("0x800f081f") == true, "失败原因透传");

        calls.Clear();
        WriteStatic("CacheScanner", "TestCommandHook", (Func<string, string, int, CancellationToken, (bool, string)>)((file, _, _, _) =>
            file == "Dism.exe" ? (true, "操作已完成。") : (true, "")));
        var success = CacheScanner.CleanItem(new CacheItem { Name = "Windows 组件存储 (WinSxS)", Path = winSxs, Exists = true });
        Check.Equal(1, success.ExecutedCount, "DISM 成功记为已执行");
        Check.Equal(0, success.DeletedCount, "DISM 成功不再冒充删除 1");
        Check.Equal(0, success.OtherFailureCount, "DISM 成功无失败");
        WriteStatic("CacheScanner", "TestCommandHook", null);
    }

    // ---------- 3. 升级残留：名称覆盖 + 实测（含不可读/链接导致统计不完整） ----------
    static void TestUpgradeRemnantMeasurement()
    {
        string[] names = ReadStatic<string[]>("CacheScanner", "UpgradeRemnantNames");
        foreach (var expected in new[] { "$WINDOWS.~BT", "$WINDOWS.~WS", "Windows.old", "$GetCurrent", "ESD" })
            Check.True(names.Contains(expected), $"升级残留测量覆盖 {expected}");

        var item = new CacheItem { Path = "nowhere" };
        Check.False(item.SizeIncomplete, "默认统计完整");
        item.SizeIncompleteOverride = true;
        Check.True(item.SizeIncomplete, "测量不完整可经覆写标记（供上层提示需管理员等）");

        string root = Check.TempDir();
        try
        {
            string bt = Directory.CreateDirectory(Path.Combine(root, "remnant-bt")).FullName;
            File.WriteAllBytes(Path.Combine(bt, "a.bin"), new byte[100]);
            string ws = Directory.CreateDirectory(Path.Combine(root, "remnant-ws")).FullName;
            File.WriteAllBytes(Path.Combine(ws, "b.bin"), new byte[50]);
            string target = Directory.CreateDirectory(Path.Combine(root, "link-target")).FullName;
            MakeJunction(Path.Combine(ws, "jlink"), target);

            var (bytes, complete) = ((long Bytes, bool Complete))Invoke("CacheScanner", "MeasureUpgradeRemnants",
                new[] { bt, ws, Path.Combine(root, "missing") }, CancellationToken.None);
            Check.Equal(150L, bytes, "升级残留实测合计（存在才测，缺失跳过）");
            Check.False(complete, "目录链接导致统计不完整时如实标记");

            CacheScanner.DryRun = true; // 预览不触达真实 cleanmgr，也不重扫真实残留
            var preview = (CleanResult)Invoke("CacheScanner", "CleanUpgradeRemnants", null!, CancellationToken.None);
            Check.Equal(1, preview.ExecutedCount, "升级残留预览记已执行");
            Check.Equal(0, preview.DeletedCount, "升级残留预览不冒充删除");
        }
        finally
        {
            try { Directory.Delete(Path.Combine(root, "remnant-ws", "jlink"), false); } catch { }
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    // ---------- 4. 失败分组 / 完整被占用清单 / 结构化计数 / 链接提示 ----------
    static void TestFailureGroupsAndLockedPaths()
    {
        string root = Check.TempDir();
        var handles = new List<FileStream>();
        bool prevRebootDelete = AppSettings.EnableRebootDelete;
        AppSettings.EnableRebootDelete = false; // 防止测试把临时文件真实登记进系统重启删除队列
        try
        {
            for (int i = 0; i < 12; i++)
            {
                string locked = Path.Combine(root, $"locked{i}.bin");
                File.WriteAllBytes(locked, new byte[10]);
                handles.Add(File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None));
            }
            File.WriteAllBytes(Path.Combine(root, "free.bin"), new byte[30]);
            string readOnly = Path.Combine(root, "ro.txt");
            File.WriteAllText(readOnly, "tiny");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            Directory.CreateDirectory(Path.Combine(root, "LocalHistory"));
            string target = Directory.CreateDirectory(Path.Combine(root, "jtarget")).FullName;
            MakeJunction(Path.Combine(root, "jlink"), target);

            FailureNotes().Clear();
            CacheScanner.DryRun = false;
            var res = (CleanResult)Invoke("FileCleaner", "Clean", root, "*", true, (object?)null!, true, CancellationToken.None, null!);

            Check.Equal(34L, res.FreedBytes, "正常与只读文件被删除并如实计量");
            Check.Equal(2, res.DeletedCount, "删除计数只统计真实删除");
            Check.Equal(1, res.ReadOnlyDeletedCount, "只读文件结构化计数");
            Check.Equal(12, res.LockedCount, "被占用计数准确");
            Check.True(res.LockedPaths != null, "完整被占用清单已保留");
            Check.Equal(12, res.LockedPaths!.Count, "完整清单超过 8 条样本上限仍全量保留（封顶 2000）");
            Check.Equal(8, res.LockedSamplePaths!.Count, "样本清单维持 8 条上限");
            Check.Equal(1, res.ProtectedKeptCount, "受保护子目录结构化计数");
            Check.Equal(1, res.LinkedKeptCount, "目录链接改为提示计数");
            Check.True(res.Detail is null || !res.Detail.Contains("已处理只读文件"), "零值计数文本不再拼进 Detail");

            var groups = res.FailureGroups;
            Check.True(groups != null, "失败分组已生成");
            Check.Equal(1, groups!.Count, "同根同类失败聚合为单组");
            Check.Equal(FailureKind.Locked, groups[0].Kind, "分组原因正确");
            Check.Equal(root, groups[0].Directory, "分组目录为清理根");
            Check.Equal(12, groups[0].Count, "分组计数准确");
            Check.True(groups[0].Samples.Count <= 3, "分组示例至多 3 条");

            var notes = FailureNotes();
            Check.False(notes.Any(n => n.Contains("保留目录链接")), "目录链接不再写进失败明细");
            Check.False(notes.Any(n => n.StartsWith("文件被占用")), "被占用文件不再逐条刷失败明细");
        }
        finally
        {
            AppSettings.EnableRebootDelete = prevRebootDelete;
            foreach (var h in handles) h.Dispose();
            try { Directory.Delete(Path.Combine(root, "jlink"), false); } catch { }
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    // ---------- 4b. 重启删除登记失败单独可读（仅非提权进程运行；提权下 MoveFileEx 会真实写系统重启队列，测试不触碰） ----------
    static void TestRebootScheduleFailureReadability()
    {
        string root = Check.TempDir();
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            bool elevated = new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (elevated)
            {
                Console.WriteLine("SKIP 重启删除登记用例（管理员进程下 MoveFileEx 会真实登记重启队列，测试不触碰）");
                return;
            }
            string locked = Path.Combine(root, "busy.bin");
            File.WriteAllBytes(locked, new byte[8]);
            using var handle = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            bool prev = AppSettings.EnableRebootDelete;
            CacheScanner.DryRun = false;
            try
            {
                AppSettings.EnableRebootDelete = true;
                var res = (CleanResult)Invoke("FileCleaner", "Clean", root, "*", true, (object?)null!, true, CancellationToken.None, null!);
                Check.Equal(1, res.RebootScheduleFailedCount, "登记失败单独计数（需管理员提示）");
                Check.Equal(1, res.LockedCount, "登记失败仍如实计入占用");
                Check.Equal(0, res.PendingRebootCount, "登记失败不虚报待重启");
            }
            finally { AppSettings.EnableRebootDelete = prev; }
        }
        finally { Directory.Delete(root, true); }
    }

    // ---------- 5. operator+ 聚合：分组合并、Detail 去重与上限、清单封顶 ----------
    static void TestResultAggregation()
    {
        var g1 = new FailureGroup(FailureKind.Locked, @"C:\same", 2, ["a", "b"]);
        var g2 = new FailureGroup(FailureKind.Locked, @"C:\same", 3, ["z"]);
        var g3 = new FailureGroup(FailureKind.Denied, @"C:\prot", 178, ["p1", "p2", "p3"]);
        var merged = new CleanResult(1, 0, 2, 0, 0, 0) { FailureGroups = [g1] }
            + new CleanResult(2, 0, 1, 0, 0, 0) { FailureGroups = [g2, g3] };
        Check.Equal(2, merged.FailureGroups!.Count, "不同原因/目录保持独立分组");
        var lockedGroup = merged.FailureGroups!.Single(g => g.Kind == FailureKind.Locked);
        Check.Equal(5, lockedGroup.Count, "同组计数相加");
        Check.Equal(3, lockedGroup.Samples.Count, "合并后示例封顶 3 条");
        Check.Equal(@"C:\prot", merged.FailureGroups!.Single(g => g.Kind == FailureKind.Denied).Directory, "权限组独立保留");

        var sameDetail = new CleanResult(0, 0, 0, 0, 0, 0) { Detail = "相同文本" }
            + new CleanResult(0, 0, 0, 0, 0, 0) { Detail = "相同文本" };
        Check.Equal("相同文本", sameDetail.Detail, "相同 Detail 只保留一份（回收站重复两遍不再出现）");

        var diffDetail = new CleanResult(0, 0, 0, 0, 0, 0) { Detail = "A" }
            + new CleanResult(0, 0, 0, 0, 0, 0) { Detail = "B" };
        Check.Equal("A；B", diffDetail.Detail, "不同 Detail 拼接一次");

        var longA = new string('x', 500);
        var longB = new string('y', 500);
        var capped = new CleanResult(0, 0, 0, 0, 0, 0) { Detail = longA }
            + new CleanResult(0, 0, 0, 0, 0, 0) { Detail = longB };
        Check.True(capped.Detail!.Length <= 601, "Detail 聚合有总长上限");

        var counters = new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 2, ReadOnlyDeletedCount = 1, ProtectedKeptCount = 2, LinkedKeptCount = 3 }
            + new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 3, ReadOnlyDeletedCount = 4, ProtectedKeptCount = 5, LinkedKeptCount = 6 };
        Check.Equal(5, counters.ExecutedCount, "已执行计数相加");
        Check.Equal(5, counters.ReadOnlyDeletedCount, "只读计数相加");
        Check.Equal(7, counters.ProtectedKeptCount, "受保护计数相加");
        Check.Equal(9, counters.LinkedKeptCount, "链接提示计数相加");

        var fullA = Enumerable.Range(0, 1500).Select(i => $@"C:\l\a{i}").ToArray();
        var fullB = Enumerable.Range(0, 1500).Select(i => $@"C:\l\b{i}").ToArray();
        var cappedList = new CleanResult(0, 0, 1500, 0, 0, 0) { LockedPaths = fullA }
            + new CleanResult(0, 0, 1500, 0, 0, 0) { LockedPaths = fullB };
        Check.Equal(2000, cappedList.LockedPaths!.Count, "完整被占用清单封顶 2000");
        Check.Equal(3000, cappedList.LockedCount, "失败计数不受清单封顶影响");
    }

    static void TestExecutedCountSemantics()
    {
        CacheScanner.DryRun = true;
        var dns = CacheScanner.CleanItem(new CacheItem { Name = "DNS 解析缓存", Path = "（命令式清理）", Exists = true });
        Check.Equal(1, dns.ExecutedCount, "DNS 刷新预览记已执行");
        Check.Equal(0, dns.DeletedCount, "DNS 刷新不再冒充删除");

        var shadow = CacheScanner.CleanItem(new CacheItem { Name = "系统还原点（卷影副本）", Path = "（命令式清理）", Exists = true, SizeBytes = 3L * 1024 * 1024 * 1024 });
        Check.Equal(1, shadow.ExecutedCount, "卷影重置预览记已执行");
        Check.Equal(0, shadow.DeletedCount, "卷影重置不再冒充删除");
        Check.Equal(3L * 1024 * 1024 * 1024, shadow.FreedBytes, "卷影预览沿用扫描量");

        CacheScanner.DryRun = false;
        string cmdDir = Directory.CreateDirectory(Path.Combine(Check.TempDir(), "cmd-target")).FullName;
        File.WriteAllBytes(Path.Combine(cmdDir, "marker.bin"), new byte[10]);
        var assembly = typeof(CacheScanner).Assembly;
        var rules = (System.Collections.IList)assembly.GetType("CacheCleaner.CleaningRules")!.GetProperty("All", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var rule = Activator.CreateInstance(assembly.GetType("CacheCleaner.CleaningRule")!)!;
        rule.GetType().GetProperty("Name")!.SetValue(rule, "cleanfix 命令条目");
        rule.GetType().GetProperty("Kind")!.SetValue(rule, "directory");
        rule.GetType().GetProperty("Path")!.SetValue(rule, cmdDir);
        rule.GetType().GetProperty("Clean")!.SetValue(rule, "command");
        rule.GetType().GetProperty("Command")!.SetValue(rule, "exit 0");
        rule.GetType().GetProperty("CommandTimeoutMs")!.SetValue(rule, 15000);
        rules.Add(rule);
        try
        {
            var executed = CacheScanner.CleanItem(new CacheItem { Name = "cleanfix 命令条目", Path = cmdDir, Exists = true, SizeBytes = 10 });
            Check.Equal(1, executed.ExecutedCount, "command 规则成功记已执行");
            Check.Equal(0, executed.DeletedCount, "command 规则不再冒充删除 1");
            Check.Equal(0, executed.OtherFailureCount, "成功命令无失败");
        }
        finally
        {
            rules.Remove(rule);
            Directory.Delete(Path.GetDirectoryName(cmdDir)!, true);
        }
    }

    static void TestZeroByteSkip()
    {
        string root = Check.TempDir();
        try
        {
            CacheScanner.DryRun = false;
            string empty = Directory.CreateDirectory(Path.Combine(root, "empty-cache")).FullName;
            var emptyItem = new CacheItem { Name = "cleanfix 空缓存", Path = empty, Exists = true, SizeBytes = 0 };
            var skipped = CacheScanner.CleanItem(emptyItem);
            Check.Equal(1, skipped.SkippedCount, "0 B 统计完整条目直接跳过");
            Check.True(skipped.Detail?.Contains("无需处理") == true, "跳过标记可读（无需处理）");
            Check.True(Directory.Exists(empty), "0 B 跳过不触碰目录");

            string full = Directory.CreateDirectory(Path.Combine(root, "full-cache")).FullName;
            File.WriteAllBytes(Path.Combine(full, "data.bin"), new byte[40]);
            var fullItem = new CacheItem { Name = "cleanfix 非空缓存", Path = full, Exists = true, SizeBytes = 40 };
            var cleaned = CacheScanner.CleanItem(fullItem);
            Check.Equal(0, cleaned.SkippedCount, "非空条目照常清理");
            Check.Equal(40L, cleaned.FreedBytes, "非空条目释放量准确");

            string incomplete = Directory.CreateDirectory(Path.Combine(root, "incomplete")).FullName;
            var incompleteItem = new CacheItem { Name = "cleanfix 不完整统计", Path = incomplete, Exists = true, SizeBytes = 0 };
            var sizes = ReadStatic<System.Collections.Concurrent.ConcurrentDictionary<string, byte>>("CacheScanner", "IncompleteSizes");
            sizes.TryAdd(incomplete, 0);
            try
            {
                var retry = CacheScanner.CleanItem(incompleteItem);
                Check.Equal(0, retry.SkippedCount, "统计不完整的 0 B 条目不跳过，仍尝试清理");
            }
            finally { sizes.TryRemove(incomplete, out _); }
        }
        finally { Directory.Delete(root, true); }
    }

    static void TestCleanLogFormat()
    {
        string logRoot = Check.TempDir();
        FailureNotes().Clear();
        WriteStatic("CleanLog", "LogDirOverride", (Func<string>)(() => logRoot));
        try
        {
            CleanLog.LogCleanItem("cleanfix 命令条目", "（命令式清理）", new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 });
            CleanLog.LogCleanItem("cleanfix 跳过条目", @"C:\empty", new CleanResult { SkippedCount = 1, Detail = "扫描时为空，无需处理" });
            var total = new CleanResult(0, 0, 12, 0, 1, 0)
            {
                FailureGroups = [new FailureGroup(FailureKind.Locked, @"C:\locked-root", 12, ["a", "b", "c"])],
                LinkedKeptCount = 3
            };
            CleanLog.LogCleanSummary(total, 100, 200);
            string text = File.ReadAllText(Directory.GetFiles(logRoot).Single());
            Check.True(text.Contains("已执行 1"), "命令式执行记为「已执行」");
            Check.False(text.Contains("删除 0"), "零值删除计数不再输出");
            Check.False(text.Contains("已处理只读文件 0 个"), "零值只读计数不再输出");
            Check.False(text.Contains("保留受保护路径 0 个"), "零值受保护计数不再输出");
            Check.True(text.Contains("跳过 1") && text.Contains("无需处理"), "跳过原因如实落盘");
            Check.True(text.Contains("失败分组 1 组"), "失败按目录分组汇总");
            Check.True(text.Contains("[被占用] C:\\locked-root：12 个"), "分组行含原因标签、目录与数量");
            Check.True(text.Contains("示例 a、b、c"), "分组行含至多 3 条示例");
            Check.True(text.Contains("目录链接 3 个"), "目录链接提示单独汇总");
            Check.False(text.Contains("    文件被占用"), "被占用不再逐文件输出");
        }
        finally
        {
            WriteStatic("CleanLog", "LogDirOverride", null);
            Directory.Delete(logRoot, true);
        }
    }
}
