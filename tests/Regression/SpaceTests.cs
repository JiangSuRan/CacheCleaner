using System.Reflection;
using CacheCleaner;

/// <summary>空间分析 → 清理链路测试：RuleCoverage / SpaceInsights / AdHocCleaner。</summary>
internal sealed class SpaceSuite : ITestSuite
{
    public string Key => "space";

    private sealed class ImmediateProgress(Action<string> action) : IProgress<string>
    {
        public void Report(string text) => action(text);
    }

    public int Run(string[] args)
    {
        string fixtures = Check.TempDir();
        try
        {
            RunAll(fixtures, args);
            Console.WriteLine("SPACE_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            AdHocCleaner.SessionMode = AdHocMode.RecycleBin;
            CacheScanner.DryRun = false;
            try
            {
                foreach (var file in Directory.EnumerateFiles(fixtures, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                Directory.Delete(fixtures, true);
            }
            catch { }
        }
    }

    private static void RunAll(string fixtures, string[] args)
    {
        // 真实 reportOnly 规则（受保护子树）用于 PathProtection 集成用例
        string roChild = Path.Combine(fixtures, "ro-parent", "ro-child");
        Directory.CreateDirectory(roChild);
        File.WriteAllText(Path.Combine(roChild, "secret"), "keep");
        string roParent = Directory.CreateDirectory(Path.Combine(fixtures, "ro-parent")).FullName;
        File.WriteAllBytes(Path.Combine(roParent, "normal"), new byte[20]);
        var addedRule = AddFixtureReadOnlyRule(roChild);
        try
        {
            TestRuleCoverage(fixtures, roChild, roParent);
            TestEmptyDirectories(fixtures);
            TestStaleness(fixtures);
            TestValidate(fixtures, roChild, roParent);
            TestClean(fixtures, roParent);
            TestRecycleCapacity(fixtures);
            TestRecycleRunsOnSta(fixtures);
            TestRecycleLive(args, fixtures);
        }
        finally
        {
            var rules = (System.Collections.IList)typeof(CleaningRules)
                .GetProperty("All", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            rules.Remove(addedRule);
            PathProtection.InvalidateCache();
        }
    }

    private static CleaningRule AddFixtureReadOnlyRule(string protectedDir)
    {
        var rules = (System.Collections.IList)typeof(CleaningRules)
            .GetProperty("All", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var rule = new CleaningRule { Name = "space 只读夹具规则", Path = protectedDir, Clean = "reportOnly" };
        rules.Add(rule);
        PathProtection.InvalidateCache();
        return rule;
    }

    private static string CreateJunction(string junction, string target)
    {
        using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/d /c mklink /J \"{junction}\" \"{target}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        command.WaitForExit();
        Check.Equal(0, command.ExitCode, "建立隔离目录链接测试夹具");
        return junction;
    }

    // ---------------------------------------------------------- RuleCoverage

    private static void TestRuleCoverage(string fixtures, string roChild, string roParent)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixtures, "coverage")).FullName;
        string cleanableRoot = Directory.CreateDirectory(Path.Combine(root, "cleanable", "sub")).FullName;
        // 后代方向探测目录：只含可清理规则，不与只读夹具混放
        string childProbe = Directory.CreateDirectory(Path.Combine(root, "child-probe", "cache")).FullName;
        var known = new List<CacheItem>
        {
            new() { Name = "夹具可清理规则", Path = Path.Combine(root, "cleanable"), Exists = true, RuleCleanMode = "directory" },
            new() { Name = "夹具只读报告", Path = Path.Combine(root, "ro-scan"), Exists = true, RuleCleanMode = "reportOnly" },
            new() { Name = "夹具子目录规则", Path = Path.Combine(root, "child-probe", "cache"), Exists = true, RuleCleanMode = "directory" },
        };

        var self = RuleCoverage.Describe(Path.Combine(cleanableRoot, "deeper"), known);
        Check.True(self.Kind == RuleCoverageKind.CleanableSelf && self.CanUseExistingRule
            && self.Summary.Contains("夹具可清理规则"), "被可清理规则覆盖（自身/祖先方向）");

        var child = RuleCoverage.Describe(Path.Combine(root, "child-probe"), known);
        Check.True(child.Kind == RuleCoverageKind.CleanableChild && child.Summary == "部分子目录有规则"
            && !child.CanUseExistingRule, "后代方向识别出规则子目录");

        var roSelf = RuleCoverage.Describe(Path.Combine(root, "ro-scan", "x"), known);
        Check.True(roSelf.Kind == RuleCoverageKind.ReadOnlySelf && roSelf.Summary.Contains("夹具只读报告"),
            "被只读规则（knownItems）覆盖标记为只读");

        var roReal = RuleCoverage.Describe(Path.Combine(roChild, "kid"), new List<CacheItem>
        {
            new() { Name = "space 只读夹具规则", Path = roChild, Exists = true, RuleCleanMode = "reportOnly" },
        });
        Check.True(roReal.Kind == RuleCoverageKind.ReadOnlySelf && roReal.IsProtected,
            "只读规则覆盖且真实保护（reportOnly 注册进 PathProtection）");

        var roParentCover = RuleCoverage.Describe(roParent, Array.Empty<CacheItem>());
        Check.True(roParentCover.Kind == RuleCoverageKind.ReadOnlyChild && roParentCover.HasReadOnlyWithin,
            "父目录识别出真实只读子树");

        string profile = Environment.GetEnvironmentVariable("USERPROFILE")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var agentProtected = RuleCoverage.Describe(Path.Combine(profile, ".codex", "skills", "space-fix"), Array.Empty<CacheItem>());
        Check.True(agentProtected.Kind == RuleCoverageKind.ProtectedSelf && agentProtected.IsProtected,
            "Agent neverTouch 受保护根被识别");

        string junction = CreateJunction(Path.Combine(root, "junction"), Path.Combine(fixtures, "link-target"));
        try
        {
            var linked = RuleCoverage.Describe(Path.Combine(junction, "inner"), Array.Empty<CacheItem>());
            Check.True(linked.Kind == RuleCoverageKind.LinkedAncestor, "目录链接之下标记为链接覆盖");

            var uncovered = RuleCoverage.Describe(Directory.CreateDirectory(Path.Combine(root, "plain")).FullName,
                Array.Empty<CacheItem>());
            Check.True(uncovered.Kind == RuleCoverageKind.Uncovered && uncovered.Summary == "用途待确认"
                && !uncovered.IsProtected, "无覆盖");
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    // ---------------------------------------------------------- 空目录 / 陈旧度

    private static void TestEmptyDirectories(string fixtures)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixtures, "empty-scan")).FullName;
        string plain = Directory.CreateDirectory(Path.Combine(root, "plain-empty")).FullName;
        string chain = Directory.CreateDirectory(Path.Combine(root, "chain", "a", "b")).FullName;
        string hasFile = Directory.CreateDirectory(Path.Combine(root, "hasfile")).FullName;
        File.WriteAllBytes(Path.Combine(hasFile, "keep.txt"), new byte[3]);
        Directory.CreateDirectory(Path.Combine(root, "chain2", "a", "b"));
        Directory.CreateDirectory(Path.Combine(root, "chain2", "c"));
        File.WriteAllBytes(Path.Combine(root, "chain2", "c", "data"), new byte[5]);

        // junction：唯一内容是链接的目录不算空；目标目录内容不参与扫描
        string target = Directory.CreateDirectory(Path.Combine(fixtures, "empty-target")).FullName;
        string withLink = Directory.CreateDirectory(Path.Combine(root, "withlink")).FullName;
        string junction = CreateJunction(Path.Combine(withLink, "junction"), target);
        try
        {
            var scan = SpaceInsights.FindEmptyDirectories(root, CancellationToken.None);
            var paths = scan.Chains.ToDictionary(c => c.Path, c => c.DirectoryCount, StringComparer.OrdinalIgnoreCase);
            Check.True(paths.TryGetValue(plain, out int plainCount) && plainCount == 1, "普通空目录报告且链长 1");
            Check.True(paths.TryGetValue(Path.Combine(root, "chain"), out int chainCount) && chainCount == 3,
                "嵌套全空链合并为一条整链（可一次移除 3 个目录）");
            Check.True(!paths.ContainsKey(Path.Combine(root, "chain", "a")), "链的中间目录不重复报告");
            Check.True(paths.TryGetValue(Path.Combine(root, "chain2", "a"), out int chain2Count) && chain2Count == 2,
                "含文件分支阻断链向上合并");
            Check.True(!paths.ContainsKey(root) && !paths.ContainsKey(hasFile) && !paths.ContainsKey(Path.Combine(root, "chain2"))
                && !paths.ContainsKey(withLink), "含文件/含链接目录与扫描根不算空");
            Check.True(scan.Chains.All(c => !c.Path.StartsWith(target, StringComparison.OrdinalIgnoreCase)),
                "不深入链接目标目录");
            Check.Equal(1, scan.LinksSkipped, "链接条目计数");
            Check.Equal(0, scan.UnreadableSkipped, "正常夹具无不可读");
            Check.True(scan.Chains.All(c => c.DirectoryCount > 0), "空目录体积恒 0、项数有意义（链长为正）");

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Check.Throws<OperationCanceledException>(
                    () => SpaceInsights.FindEmptyDirectories(root, cts.Token), "空目录扫描响应取消");
            }
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    private static void TestStaleness(string fixtures)
    {
        string stale = Path.Combine(fixtures, "stale.bin");
        File.WriteAllBytes(stale, new byte[9]);
        File.SetLastWriteTime(stale, DateTime.Now.AddDays(-187));
        int? days = SpaceInsights.StaleDays(stale);
        Check.True(days is >= 186 and <= 188, $"陈旧度按天计算（实际 {days} 天）");
        string text = SpaceInsights.StaleText(stale);
        Check.True(text.Contains("187") || text.Contains("188"), $"陈旧度文案（{text}）");

        string fresh = Path.Combine(fixtures, "fresh.bin");
        File.WriteAllBytes(fresh, new byte[1]);
        Check.True((SpaceInsights.StaleDays(fresh) ?? -1) <= 1, "新文件陈旧度接近 0");
    }

    // ---------------------------------------------------------- Validate

    private static void TestValidate(string fixtures, string roChild, string roParent)
    {
        void Deny(string path, string why) =>
            Check.True(!AdHocCleaner.Validate(path).Allowed, why);

        string profile = Environment.GetEnvironmentVariable("USERPROFILE")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Deny(@"C:\", "盘根被拒");
        Deny(Path.GetPathRoot(fixtures)!, "夹具所在盘根被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Windows 目录被拒");
        Deny(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"), "System32 被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files 被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + " (x86)", "Program Files (x86) 被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData 根被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + "\\custom", "ProgramData 普通子目录被拒（安全校验白名单外）");
        Deny(profile, "用户主目录被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "桌面被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "文档被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "图片被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "音乐被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "视频被拒");
        Deny(Path.Combine(profile, "Downloads"), "下载被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalAppData 根被拒");
        Deny(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Roaming 根被拒");
        Deny(Path.Combine(profile, ".codex", "skills", "space-fix"), "Agent neverTouch 子树被拒");
        Deny(Path.Combine(roChild, "secret"), "只读规则子树被拒");
        Deny(Path.Combine(Path.GetPathRoot(fixtures)!, "pagefile.sys"), "盘根页面文件被拒");
        Deny(@"C:\$Recycle.Bin\some-sid\deleted", "回收站内部内容被拒");

        string linkRoot = Directory.CreateDirectory(Path.Combine(fixtures, "validate-links")).FullName;
        string junction = CreateJunction(Path.Combine(linkRoot, "junction"), Directory.CreateDirectory(Path.Combine(fixtures, "validate-target")).FullName);
        try
        {
            Deny(junction, "链接本身被拒");
            Deny(Path.Combine(junction, "x"), "链接之下路径被拒");
        }
        finally
        {
            Directory.Delete(junction);
        }

        // 通过用例
        string plain = Directory.CreateDirectory(Path.Combine(fixtures, "plain")).FullName;
        var okDir = AdHocCleaner.Validate(plain);
        Check.True(okDir.Decision == AdHocDecision.Allow && okDir.IsDirectory
            && okDir.AllowedModes.Contains(AdHocMode.RecycleBin)
            && okDir.AllowedModes.Contains(AdHocMode.EmptyDirectory)
            && okDir.AllowedModes.Contains(AdHocMode.PermanentDelete), "临时夹具普通目录通过且三种方式可用");

        var okFile = AdHocCleaner.Validate(Path.Combine(plain, "new.bin"));
        Check.True(okFile.Allowed && !okFile.IsDirectory
            && !okFile.AllowedModes.Contains(AdHocMode.EmptyDirectory)
            && okFile.AllowedModes.Contains(AdHocMode.RecycleBin)
            && okFile.AllowedModes.Contains(AdHocMode.PermanentDelete), "不存在的文件路径通过且不含清空方式");

        var emptyOnly = AdHocCleaner.Validate(roParent);
        Check.True(emptyOnly.Decision == AdHocDecision.AllowEmptyOnly
            && emptyOnly.AllowedModes.SequenceEqual([AdHocMode.EmptyDirectory])
            && AdHocCleaner.RecommendMode(emptyOnly) == AdHocMode.EmptyDirectory,
            "含只读后代 → 降级为仅可清空内容");

        // 被拒路径的清理不执行任何删除
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var refused = AdHocCleaner.Clean(windowsDir, AdHocMode.EmptyDirectory);
        Check.True(refused.SkippedCount == 1 && refused.FreedBytes == 0 && Directory.Exists(windowsDir),
            "拒绝路径清理返回 Skip 且原目录完好");
    }

    // ---------------------------------------------------------- Clean

    private static void TestClean(string fixtures, string roParent)
    {
        Directory.CreateDirectory(Path.Combine(fixtures, "clean", "target", "sub"));
        string dir = Path.Combine(fixtures, "clean", "target");
        Directory.CreateDirectory(Path.Combine(dir, "emptychild"));
        File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[30]);

        CacheScanner.DryRun = true;
        var preview = AdHocCleaner.Clean(dir, AdHocMode.EmptyDirectory);
        Check.True(preview.FreedBytes == 130 && preview.DeletedCount == 1
            && File.Exists(Path.Combine(dir, "a.bin")) && Directory.Exists(Path.Combine(dir, "sub")),
            "预览只统计不删除");
        CacheScanner.DryRun = false;

        var emptied = AdHocCleaner.Clean(dir, AdHocMode.EmptyDirectory);
        Check.True(emptied.FreedBytes == 130 && emptied.DeletedCount == 2 && emptied.LockedCount == 0,
            "清空内容准确计量（文件数与字节）");
        Check.True(Directory.Exists(dir) && !File.Exists(Path.Combine(dir, "a.bin"))
            && !Directory.Exists(Path.Combine(dir, "sub")), "清空保留目录本身");

        // 永久删除：文件
        string file = Path.Combine(fixtures, "clean", "gone.bin");
        File.WriteAllBytes(file, new byte[256]);
        var permanent = AdHocCleaner.Clean(file, AdHocMode.PermanentDelete);
        Check.True(permanent.FreedBytes == 256 && permanent.DeletedCount == 1 && !File.Exists(file),
            "文件永久删除计量准确");

        // 永久删除：目录整树
        string wholeDir = Directory.CreateDirectory(Path.Combine(fixtures, "clean", "wholedir")).FullName;
        File.WriteAllBytes(Path.Combine(wholeDir, "x"), new byte[50]);
        var wholeResult = AdHocCleaner.Clean(wholeDir, AdHocMode.PermanentDelete);
        Check.True(wholeResult.FreedBytes == 50 && !Directory.Exists(wholeDir), "整目录永久删除");

        // 回收站预览：只统计
        string recycleFile = Path.Combine(fixtures, "clean", "recycle-preview.bin");
        File.WriteAllBytes(recycleFile, new byte[64]);
        CacheScanner.DryRun = true;
        var recyclePreview = AdHocCleaner.Clean(recycleFile, AdHocMode.RecycleBin);
        CacheScanner.DryRun = false;
        Check.True(recyclePreview.FreedBytes == 64 && File.Exists(recycleFile), "回收站预览只统计");

        // 被占用文件：Locked 计数，不抛异常
        string lockDir = Directory.CreateDirectory(Path.Combine(fixtures, "locked")).FullName;
        string lockedFile = Path.Combine(lockDir, "held.bin");
        File.WriteAllBytes(lockedFile, new byte[10]);
        File.WriteAllBytes(Path.Combine(lockDir, "free.bin"), new byte[40]);
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r1 = AdHocCleaner.Clean(lockDir, AdHocMode.EmptyDirectory);
            Check.True(r1.LockedCount == 1 && r1.FreedBytes == 40 && File.Exists(lockedFile),
                "占用文件计入 Locked 且不抛异常");
            var r2 = AdHocCleaner.Clean(lockDir, AdHocMode.PermanentDelete);
            Check.True(r2.LockedCount == 1 && Directory.Exists(lockDir) && File.Exists(lockedFile),
                "整目录永久删除遇占用保留目录与占用文件");
            if (AdHocCleaner.IsRecycleSupported(Path.GetPathRoot(lockedFile)!, out string refuse))
            {
                var r3 = AdHocCleaner.Clean(lockedFile, AdHocMode.RecycleBin);
                Check.True(r3.LockedCount == 1 && r3.FreedBytes == 0 && File.Exists(lockedFile),
                    "占用文件回收站失败归类为 Locked");
            }
            else
            {
                Console.WriteLine($"SKIP 占用文件回收站用例（本机回收站不可用：{refuse}）");
            }
        }
        var r4 = AdHocCleaner.Clean(lockDir, AdHocMode.PermanentDelete);
        Check.True(!Directory.Exists(lockDir), "释放句柄后可整目录删除");

        // 含受保护内容的目录：清空保留受保护子树
        var restricted = AdHocCleaner.Clean(roParent, AdHocMode.EmptyDirectory);
        Check.True(restricted.FreedBytes == 20 && File.Exists(Path.Combine(roParent, "ro-child", "secret"))
            && Directory.Exists(roParent), "清空降级保留只读子树");

        // 取消：入口取消不执行；中途取消返回部分统计
        string cancelDir = Directory.CreateDirectory(Path.Combine(fixtures, "cancel")).FullName;
        for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(cancelDir, i.ToString()), new byte[10]);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var cancelled = AdHocCleaner.Clean(cancelDir, AdHocMode.EmptyDirectory, null, cts.Token);
            Check.True(cancelled.SkippedCount == 1 && cancelled.Detail!.Contains("取消")
                && File.Exists(Path.Combine(cancelDir, "0")), "入口取消不执行不抛异常");
        }
        using (var cts = new CancellationTokenSource())
        {
            var partial = AdHocCleaner.Clean(cancelDir, AdHocMode.EmptyDirectory,
                new ImmediateProgress(_ => cts.Cancel()), cts.Token);
            Check.True(partial.FreedBytes == 10 && Directory.GetFiles(cancelDir).Length == 2
                && partial.Detail!.Contains("取消"), "中途取消返回部分完成统计");
        }

        // ToCleanItem + CleanItem 适配器
        string adapterFile = Path.Combine(fixtures, "adapter.bin");
        File.WriteAllBytes(adapterFile, new byte[64]);
        var item = AdHocCleaner.ToCleanItem(adapterFile);
        Check.True(item.Name.StartsWith("[空间分析] ", StringComparison.Ordinal) && item.Category == "空间分析"
            && item.Risk == RiskLevel.Warn && item.NeverAutoCheck && !item.Checked
            && item.SizeBytes == 64 && item.Exists && item.Path == adapterFile, "ToCleanItem 语义");
        Check.True(item.Desc.Contains("回收站"), "描述含默认方式");
        AdHocCleaner.SessionMode = AdHocMode.PermanentDelete;
        var adapterResult = AdHocCleaner.CleanItem(item);
        AdHocCleaner.SessionMode = AdHocMode.RecycleBin;
        Check.True(adapterResult.FreedBytes == 64 && !File.Exists(adapterFile)
            && !item.Exists && item.SizeBytes == 0, "CleanItem 按会话方式清理并同步条目");

        // 适配器修正：EmptyOnly 目录遇会话「永久删除」自动降级为清空内容、保留目录本身
        File.WriteAllBytes(Path.Combine(roParent, "adapter-empty.bin"), new byte[30]);
        AdHocCleaner.SessionMode = AdHocMode.PermanentDelete;
        var emptyOnlyItem = AdHocCleaner.ToCleanItem(roParent);
        long measuredTotal = emptyOnlyItem.SizeBytes; // 实测含只读子文件（30 + secret 4）
        var emptyOnlyResult = AdHocCleaner.CleanItem(emptyOnlyItem);
        AdHocCleaner.SessionMode = AdHocMode.RecycleBin;
        Check.True(emptyOnlyResult.SkippedCount == 0 && emptyOnlyResult.FreedBytes == 30
            && Directory.Exists(roParent) && File.Exists(Path.Combine(roParent, "ro-child", "secret"))
            && emptyOnlyItem.Exists && emptyOnlyItem.SizeBytes == Math.Max(0, measuredTotal - 30),
            "适配器：EmptyOnly 目录永久删除自动降级为清空");
    }

    // ---------------------------------------------------------- 回收站容量预检

    private static void TestRecycleCapacity(string fixtures)
    {
        // 真实读取（只验证解析路径与 Known 语义，不执行删除）
        string driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        var real = AdHocCleaner.RecycleCapacity(driveRoot);
        Check.True(real.CapacityBytes > 0 && real.UsedBytes >= 0,
            $"回收站容量读取（Known={real.Known}，容量≈{real.CapacityBytes / 1048576.0:F0} MB，已用 {CacheScanner.FormatSize(real.UsedBytes)}）");

        Directory.CreateDirectory(Path.Combine(fixtures, "capacity"));
        string capFile = Path.Combine(fixtures, "capacity", "big.bin");
        File.WriteAllBytes(capFile, new byte[4096]);
        int shellCalls = 0;
        AdHocCleaner.RecycleCapacityOverride = _ => (1000, 0, true); // 剩余 1000 字节 < 本项 4096
        AdHocCleaner.ShellRecycleHook = _ => { shellCalls++; return true; };
        try
        {
            var refused = AdHocCleaner.Clean(capFile, AdHocMode.RecycleBin);
            Check.True(refused.SkippedCount == 1 && refused.FreedBytes == 0 && shellCalls == 0
                && File.Exists(capFile) && refused.Detail!.Contains("永久删除"),
                "容量不足：拒绝执行、不调 SHFileOperation、原文件仍在、提示永久删除");

            AdHocCleaner.RecycleCapacityOverride = _ => (1000000, 0, true);
            var passed = AdHocCleaner.Clean(capFile, AdHocMode.RecycleBin);
            Check.True(shellCalls == 1 && passed.SkippedCount == 0 && File.Exists(capFile)
                && passed.OtherFailureCount == 1,
                "容量充足：正常执行不被容量拦截（事后校验拒绝 hook 伪造成功）");
        }
        finally
        {
            AdHocCleaner.RecycleCapacityOverride = null;
            AdHocCleaner.ShellRecycleHook = null;
        }
    }

    // ---------------------------------------------------------- 回收站调用的线程套间

    private static void TestRecycleRunsOnSta(string fixtures)
    {
        var onPool = Task.Run(() => DuplicateFileScanner.RunOnSta(
            () => Thread.CurrentThread.GetApartmentState())).GetAwaiter().GetResult();
        Check.Equal(ApartmentState.STA, onPool, "线程池（MTA）上的 Shell 调用被转到 STA 线程执行");

        Check.Equal(Environment.CurrentManagedThreadId, DuplicateFileScanner.RunOnSta(
            () => Thread.CurrentThread.ManagedThreadId), "已是 STA 线程时直接执行，不另起线程");

        var relayed = Task.Run(() => Check.Throws<IOException>(() => DuplicateFileScanner.RunOnSta<int>(
            () => throw new IOException("sta")), "STA 线程上的异常透传")).GetAwaiter().GetResult();
        Check.Equal("sta", relayed.Message, "STA 线程上的异常原样抛回调用方");

        string staFile = Path.Combine(fixtures, "sta", "a.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(staFile)!);
        File.WriteAllBytes(staFile, new byte[16]);
        ApartmentState? seen = null;
        AdHocCleaner.RecycleCapacityOverride = _ => (1000000, 0, true);
        AdHocCleaner.ShellRecycleHook = _ => { seen = Thread.CurrentThread.GetApartmentState(); return false; };
        try
        {
            var failed = Task.Run(() => AdHocCleaner.Clean(staFile, AdHocMode.RecycleBin)).GetAwaiter().GetResult();
            Check.Equal(ApartmentState.STA, seen, "从线程池发起的「移入回收站」落在 STA 线程");
            Check.True(failed.OtherFailureCount == 1 && failed.FreedBytes == 0 && File.Exists(staFile),
                "回收站调用失败时原文件保留");
        }
        finally
        {
            AdHocCleaner.RecycleCapacityOverride = null;
            AdHocCleaner.ShellRecycleHook = null;
        }
    }

    // ---------------------------------------------------------- 回收站实删（显式开关）

    private static void TestRecycleLive(string[] args, string fixtures)
    {
        if (!args.Contains("--recycle-live"))
        {
            Console.WriteLine("SKIP 回收站实删用例（未加 --recycle-live；会向真实回收站放入夹具文件）");
            return;
        }
        string driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        if (!AdHocCleaner.IsRecycleSupported(driveRoot, out string refuse))
        {
            Console.WriteLine($"SKIP 回收站实删用例（本机该卷不支持：{refuse}）");
            return;
        }
        var before = AdHocCleaner.QueryRecycleBinStats(driveRoot);

        string liveFile = Path.Combine(fixtures, "live-file.bin");
        File.WriteAllBytes(liveFile, new byte[64]);
        var fileResult = AdHocCleaner.Clean(liveFile, AdHocMode.RecycleBin);
        Check.True(fileResult.DeletedCount == 1 && fileResult.FreedBytes == 64
            && !File.Exists(liveFile), "回收站：文件原位置消失且计量准确");

        string liveDir = Directory.CreateDirectory(Path.Combine(fixtures, "live-dir")).FullName;
        File.WriteAllBytes(Path.Combine(liveDir, "inner"), new byte[32]);
        var dirResult = AdHocCleaner.Clean(liveDir, AdHocMode.RecycleBin);
        Check.True(dirResult.DeletedCount == 1 && !Directory.Exists(liveDir), "回收站：整目录原位置消失");

        var after = AdHocCleaner.QueryRecycleBinStats(driveRoot);
        Check.True(after.Items > before.Items, $"回收站条目数增长（{before.Items} -> {after.Items}），确认夹具进入真实回收站");
        Console.WriteLine("注：回收站实删用例已运行，夹具文件（约 100 字节）留在真实回收站中。");
    }
}
