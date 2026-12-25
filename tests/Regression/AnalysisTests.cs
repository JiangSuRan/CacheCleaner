using CacheCleaner;
using CacheCleaner.Presentation.Duplicates;
using CacheCleaner.Presentation.Growth;
using CacheCleaner.Presentation.SpaceAnalysis;

/// <summary>三个分析页（空间分析 / 重复文件 / 增长诊断）页面模型与纯算法测试：--analysis。</summary>
internal sealed class AnalysisSuite : ITestSuite
{
    public string Key => "analysis";

    public int Run(string[] args)
    {
        string fixtures = Check.TempDir();
        try
        {
            RunAllAsync(fixtures).GetAwaiter().GetResult();
            Console.WriteLine("ANALYSIS_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            GrowthAnalysis.BaselinePathOverride = null;
            GrowthAnalysis.MeasureOverride = null;
            GrowthAnalysis.FreeSpaceOverride = null;
            try
            {
                foreach (var file in Directory.EnumerateFiles(fixtures, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                Directory.Delete(fixtures, true);
            }
            catch { }
        }
    }

    private static async Task RunAllAsync(string fixtures)
    {
        TestTreemap();
        await TestSpaceExplorerAsync(fixtures);
        await TestDuplicatesAsync(fixtures);
        await TestGrowthAsync(fixtures);
    }

    // ------------------------------------------------------------ 树图

    private static void TestTreemap()
    {
        var items = new List<(string Key, double Weight)>
        {
            ("a", 6), ("b", 6), ("c", 4), ("d", 3), ("e", 2), ("f", 1), ("g", 1)
        };
        const double W = 800, H = 600;
        var tiles = TreemapLayout.Layout(items, W, H);
        Check.Equal(7, tiles.Count, "树图输出全部正权重项");
        Check.True(Math.Abs(tiles.Sum(t => t.Width * t.Height) - W * H) < 1e-6, "树图面积和等于视口面积");
        Check.True(Math.Abs(tiles.Min(t => t.X)) < 1e-9 && Math.Abs(tiles.Min(t => t.Y)) < 1e-9
            && Math.Abs(tiles.Max(t => t.X + t.Width) - W) < 1e-6 && Math.Abs(tiles.Max(t => t.Y + t.Height) - H) < 1e-6,
            "树图块并集恰为整个视口");
        bool noOverlap = true;
        for (int i = 0; i < tiles.Count && noOverlap; i++)
        {
            for (int j = i + 1; j < tiles.Count; j++)
            {
                var (a, b) = (tiles[i], tiles[j]);
                double ox = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                double oy = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                if (ox > 1e-9 && oy > 1e-9) { noOverlap = false; break; }
            }
        }
        Check.True(noOverlap, "树图块互不重叠");
        double worst = tiles.Max(t => Math.Max(t.Width, t.Height) / Math.Min(t.Width, t.Height));
        Check.True(worst <= 4.0, $"树图块长宽比有界（最差 {worst:F2} ≤ 4）");

        var again = TreemapLayout.Layout(items, W, H);
        Check.True(tiles.Select(t => (t.Key, t.X, t.Y, t.Width, t.Height, t.Weight))
            .SequenceEqual(again.Select(t => (t.Key, t.X, t.Y, t.Width, t.Height, t.Weight))),
            "同一输入两次布局结果完全一致（确定性）");

        Check.Equal(0, TreemapLayout.Layout([], 100, 100).Count, "空输入返回空");
        Check.Equal(0, TreemapLayout.Layout(items, 0, 100).Count, "宽度为 0 返回空");
        Check.Equal(0, TreemapLayout.Layout(items, 100, 0).Count, "高度为 0 返回空");
        Check.Equal(0, TreemapLayout.Layout(items, -5, 100).Count, "负宽度返回空");
        Check.Equal(0, TreemapLayout.Layout([], 100, 100).Count, "空列表返回空");
        Check.Equal(0, TreemapLayout.Layout(new List<(string, double)> { ("z", 0), ("w", -3) }, 100, 100).Count,
            "全部非正权重返回空");
        var filtered = TreemapLayout.Layout(new List<(string, double)> { ("a", 5), ("zero", 0), ("neg", -1) }, 200, 100);
        Check.True(filtered.Count == 1 && filtered[0].Key == "a", "非正权重项不输出");
        var single = TreemapLayout.Layout(new List<(string, double)> { ("only", 7) }, 400, 300);
        Check.True(single.Count == 1 && Math.Abs(single[0].Width - 400) < 1e-9 && Math.Abs(single[0].Height - 300) < 1e-9,
            "单项占满视口");
        Check.Throws<ArgumentNullException>(() => TreemapLayout.Layout(null!, 100, 100), "null 输入抛参数异常");
    }

    // ------------------------------------------------------------ 空间分析页模型

    private static async Task TestSpaceExplorerAsync(string fixtures)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixtures, "space")).FullName;
        string big = Directory.CreateDirectory(Path.Combine(root, "big")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(big, "sub")).FullName;
        string small = Directory.CreateDirectory(Path.Combine(root, "small")).FullName;
        string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        File.WriteAllBytes(Path.Combine(big, "a.bin"), new byte[2000]);
        File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(small, "c.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(root, "top.bin"), new byte[500]);

        var known = new List<CacheItem>
        {
            new() { Name = "夹具规则", Path = big, Exists = true, RuleCleanMode = "directory" }
        };
        var model = new SpaceExplorer(known);
        await model.ScanAsync(root);

        Check.True(!model.IsBusy && model.LastError == null, "扫描完成后不忙碌且无错误");
        Check.True(model.StatusText.Contains("完成"), "状态文字报告完成");
        Check.Equal(root, model.ScanRoot, "ScanRoot 记录实际扫描根");
        Check.Equal(root, model.Current, "Current 为扫描根");
        Check.Equal(1, model.Breadcrumb.Count, "面包屑初始只有扫描根");

        var names = model.Children.Select(r => r.Name).ToList();
        Check.True(names.SequenceEqual(["big", "small", "empty", "本目录直接存放的文件（合计）"]),
            $"Children 按体积降序、扫描根补直接文件合计行（实际 {string.Join(",", names)}）");
        var bigRow = model.Children[0];
        Check.Equal(3000L, bigRow.Bytes, "目录行体积为子树合计");
        Check.False(bigRow.IsFile, "目录行 IsFile=false");
        Check.True(Math.Abs(bigRow.ShareInParent - 3000 / 3600.0) < 1e-9, "占比按父目录合计计算");
        var aggregateRow = model.Children[^1];
        Check.True(aggregateRow.IsFile && aggregateRow.Bytes == 500, "直接文件合计行 IsFile=true 且体积正确");
        Check.True(bigRow.StaleText.StartsWith("上次修改", StringComparison.Ordinal), "行带陈旧度文字");
        Check.Equal(4, model.LargestFiles.Count, "大文件榜包含全部文件");
        Check.True(model.LargestFiles.All(r => r.IsFile), "大文件榜只含文件");
        Check.Equal("a.bin", model.LargestFiles[0].Name, "大文件榜按体积降序");

        Check.False(bigRow.CoverageLoaded, "覆盖摘要延迟加载");
        await model.LoadCoverageAsync(bigRow);
        Check.True(bigRow.CoverageLoaded && bigRow.CoverageSummary.Contains("夹具规则"), "覆盖摘要按需计算");
        var noRules = new SpaceExplorer();
        await noRules.ScanAsync(root);
        Check.True(noRules.Children[0].CoverageLoaded && noRules.Children[0].CoverageSummary.Contains("缓存扫描"),
            "无已知规则时覆盖摘要直接提示先扫描");

        // 导航：下钻 / 上溯 / 面包屑
        model.NavigateInto(bigRow);
        Check.Equal(big, model.Current, "下钻进入子目录");
        Check.Equal(2, model.Breadcrumb.Count, "面包屑记录下钻层级");
        var inner = model.Children.Select(r => r.Name).ToList();
        Check.True(inner.SequenceEqual(["sub", "本目录直接存放的文件（合计）"]),
            $"子目录内按体积降序、末尾直接文件合计行（{string.Join(",", inner)}）");
        Check.True(model.Children[^1].Bytes == 2000, "子目录合计行为该层直接文件合计");
        model.NavigateUp();
        Check.Equal(root, model.Current, "上溯回到扫描根");
        Check.Equal(1, model.Breadcrumb.Count, "上溯收缩面包屑");
        model.NavigateInto(model.Children[0]);
        model.NavigateTo(0);
        Check.Equal(root, model.Current, "面包屑跳转回根");
        model.NavigateTo(99);
        Check.Equal(root, model.Current, "越界面包屑跳转被拒绝且位置不变");
        model.NavigateInto(model.Children[^1]);
        Check.Equal(root, model.Current, "文件行不能下钻");

        // 树图：基于当前目录直接子项
        model.SetViewport(400, 300);
        Check.Equal(3, model.TreemapTiles.Count, "树图只包含正体积子项");
        Check.True(Math.Abs(model.TreemapTiles.Sum(t => t.Width * t.Height) - 400 * 300) < 1e-6, "树图铺满视口");
        Check.True(model.TreemapTiles.All(t => t.Key == big || t.Key == small || t.Key == root),
            "树图键为子项路径（含直接文件合计行）");

        // 空目录链（扫描后新增夹具，洞察重新扫盘）
        Directory.CreateDirectory(Path.Combine(root, "chain", "deep"));
        var chains = await model.FindEmptyDirectoriesAsync();
        Check.True(chains != null && chains.Chains.Any(c => c.Path == empty), "空目录链包含普通空目录");
        Check.True(chains!.Chains.Any(c => c.Path == Path.Combine(root, "chain")), "嵌套空链合并到最高可移除处");
        Check.True(model.EmptyChains != null && model.EmptyChains.Count == chains.Chains.Count, "EmptyChains 属性同步");

        // 项目产物扫描
        string projects = Directory.CreateDirectory(Path.Combine(fixtures, "space-projects")).FullName;
        string proj = Directory.CreateDirectory(Path.Combine(projects, "app")).FullName;
        File.WriteAllText(Path.Combine(proj, "package.json"), "{}");
        string nodeModules = Directory.CreateDirectory(Path.Combine(proj, "node_modules")).FullName;
        using (var fs = File.Create(Path.Combine(nodeModules, "data"))) fs.SetLength(1024 * 1024);
        var projectItems = await model.ScanProjectsAsync(projects);
        Check.Equal(1, projectItems.Count, "项目扫描返回产物条目");
        Check.True(projectItems[0].Name.StartsWith("[项目] ", StringComparison.Ordinal), "项目条目名称带 [项目] 前缀");
        Check.Equal(1, model.ProjectItems.Count, "ProjectItems 集合同步更新");

        // 转清理：盘根 / 系统目录 / 空路径拒绝；普通临时目录通过
        string candidate = Directory.CreateDirectory(Path.Combine(root, "candidate")).FullName;
        File.WriteAllBytes(Path.Combine(candidate, "junk.bin"), new byte[128]);
        bool anyAccepted = model.TryPrepareForCleaning(
            new[] { candidate, Path.GetPathRoot(root)!, Environment.GetFolderPath(Environment.SpecialFolder.Windows), "  " },
            out var cleanItems, out var rejected);
        Check.True(anyAccepted && cleanItems.Count == 1, "普通临时子目录转入待清理项");
        var cleanItem = cleanItems[0];
        Check.True(cleanItem.Name.StartsWith("[空间分析] ", StringComparison.Ordinal)
            && cleanItem.Name.EndsWith("candidate", StringComparison.Ordinal), "条目名称以 [空间分析] 开头");
        Check.False(cleanItem.Checked, "转出的条目默认不勾选");
        Check.Equal("空间分析", cleanItem.Category, "条目类别为空间分析");
        Check.Equal(128L, cleanItem.SizeBytes, "条目体积实测");
        Check.Equal(3, rejected.Count, "盘根/系统目录/空路径被拒绝");
        Check.True(rejected.Any(r => r.Reason.Contains("盘根")), "盘根拒绝给中文原因");
        Check.True(rejected.Any(r => r.Reason.Contains("安全校验")), "Windows 目录被安全校验拒绝");
        Check.True(rejected.Any(r => r.Reason.Contains("路径为空")), "空路径给可读错误");
        IReadOnlyList<CacheItem>? raised = null;
        model.ItemsReadyForCleaning += list => raised = list;
        Check.Equal(1, model.AddToCleaningList(new[] { candidate }), "AddToCleaningList 返回接受数量");
        Check.True(raised != null && raised.Count == 1, "ItemsReadyForCleaning 事件触发");

        // 参数校验与可读错误
        await model.ScanAsync("");
        Check.True(model.LastError != null && !model.IsBusy, "空扫描根给出可读错误且不忙碌");
        await model.ScanAsync(Path.Combine(fixtures, "missing-dir"));
        Check.True(model.LastError!.Contains("不存在"), "不存在的目录给出可读错误");
        var freshModel = new SpaceExplorer();
        Check.True(await freshModel.FindEmptyDirectoriesAsync() == null && freshModel.LastError != null,
            "未扫描就查空目录给出可读错误");
        Check.Throws<ArgumentNullException>(() => model.TryPrepareForCleaning(null!, out _, out _), "null 路径集合抛参数异常");

        // 取消：保留上一次结果并标注不完整（夹具足够大，取消先于扫描完成）
        string cancelRoot = Directory.CreateDirectory(Path.Combine(fixtures, "cancel-space")).FullName;
        for (int d = 0; d < 20; d++)
        {
            string dir = Directory.CreateDirectory(Path.Combine(cancelRoot, "d" + d)).FullName;
            for (int f = 0; f < 60; f++) File.WriteAllBytes(Path.Combine(dir, "f" + f), new byte[16]);
        }
        var cancelModel = new SpaceExplorer();
        await cancelModel.ScanAsync(cancelRoot);
        Check.True(!cancelModel.IsCancelled && cancelModel.Children.Count == 20, "取消测试前置：首次扫描完成");
        var scanTask = cancelModel.ScanAsync(cancelRoot);
        cancelModel.Cancel();
        await scanTask;
        Check.True(cancelModel.IsCancelled, "中途取消标记 IsCancelled");
        Check.True(cancelModel.StatusText.Contains("已取消") && cancelModel.StatusText.Contains("不完整"),
            "取消标注「已取消，结果不完整」");
        Check.True(cancelModel.LastError == null, "取消不落错误");
        Check.Equal(20, cancelModel.Children.Count, "取消保留已得到的部分结果");
    }

    // ------------------------------------------------------------ 重复文件页模型

    private static async Task TestDuplicatesAsync(string fixtures)
    {
        byte[] content = new byte[300];
        Array.Fill(content, (byte)0x5A);

        string root = Directory.CreateDirectory(Path.Combine(fixtures, "dups")).FullName;
        string a1 = Path.Combine(root, "a1.bin");
        string a2 = Path.Combine(root, "a2.bin");
        File.WriteAllBytes(a1, content);
        File.WriteAllBytes(a2, content);
        File.WriteAllBytes(Path.Combine(root, "unique.bin"), new byte[80]);
        File.SetLastWriteTime(a1, DateTime.Now.AddDays(-2));
        File.SetLastWriteTime(a2, DateTime.Now);

        var model = new DuplicateFinderModel { MinSizeBytes = 64, ScanRoot = root };
        await model.ScanAsync();
        Check.True(model.LastError == null && !model.IsBusy, "重复扫描完成无错误");
        Check.Equal(1, model.GroupCount, "识别出一组重复文件");
        Check.True(model.Groups[0].Label.Contains("2 份"), "组标签含份数");
        var group = model.Groups[0];
        Check.Equal(2, group.Files.Count, "同内容两份归为一组");
        Check.Equal(300L, group.FileSize, "组内单文件体积正确");
        Check.True(group.Files[0].Modified > DateTime.MinValue, "行带修改时间");
        Check.True(model.ReclaimableBytes == 300, "可回收体积上限");
        Check.Equal(0, model.SelectedCount, "初始无勾选");

        model.SmartSelect(keepOldest: true);
        Check.False(group.Files.First(f => f.Path == a1).IsSelected, "保留最旧：最旧一份未勾选");
        Check.True(group.Files.First(f => f.Path == a2).IsSelected, "保留最旧：较新副本被勾选");
        Check.Equal(1, model.SelectedCount, "智能选择后勾选数");
        Check.Equal(300L, model.SelectedBytes, "智能选择后勾选体积");
        model.SmartSelect(keepOldest: false);
        Check.True(!group.Files.First(f => f.Path == a2).IsSelected && group.Files.First(f => f.Path == a1).IsSelected,
            "保留最新语义相反");
        foreach (var file in group.Files) file.IsSelected = true;
        Check.Equal(2, model.SelectedCount, "手动勾选统计即时更新");

        // 组保护：全部被勾选时自动保留最新一份，绝不整组删光
        int guardCalls = 0;
        model.DeleteOverride = _ => { Interlocked.Increment(ref guardCalls); return true; };
        await model.DeleteSelectedAsync();
        Check.Equal(1, guardCalls, "组保护后只删除一份");
        Check.True(model.StatusText.Contains("保留最新一份"), "组保护写入状态文字");
        Check.Equal(0, model.GroupCount, "整组勾选删除后组解散");

        // 删除成功：组收缩、不足 2 份解散、报告释放量（注入假删除，绝不进真实回收站）
        string successRoot = Directory.CreateDirectory(Path.Combine(fixtures, "dups3")).FullName;
        string c1 = Path.Combine(successRoot, "c1.bin");
        string c2 = Path.Combine(successRoot, "c2.bin");
        File.WriteAllBytes(c1, content);
        File.WriteAllBytes(c2, content);
        File.SetLastWriteTime(c1, DateTime.Now.AddDays(-2));
        File.SetLastWriteTime(c2, DateTime.Now);
        var successModel = new DuplicateFinderModel { MinSizeBytes = 64, ScanRoot = successRoot };
        await successModel.ScanAsync();
        successModel.SmartSelect(keepOldest: true);
        int okCalls = 0;
        successModel.DeleteOverride = p => { Interlocked.Increment(ref okCalls); return p == c2; };
        await successModel.DeleteSelectedAsync();
        Check.Equal(1, okCalls, "删除只针对勾选副本调用注入点");
        Check.Equal(300L, successModel.FreedLastRun, "报告释放量");
        Check.Equal(0, successModel.FailedLastRun, "无失败");
        Check.Equal(0, successModel.GroupCount, "不足 2 份的组解散");
        Check.True(File.Exists(c1) && File.Exists(c2), "注入假删除不动真实文件");

        // 删除失败：计入失败数、组不收缩、保留勾选
        string root2 = Directory.CreateDirectory(Path.Combine(fixtures, "dups2")).FullName;
        string b1 = Path.Combine(root2, "b1.bin");
        string b2 = Path.Combine(root2, "b2.bin");
        File.WriteAllBytes(b1, content);
        File.WriteAllBytes(b2, content);
        File.SetLastWriteTime(b1, DateTime.Now.AddDays(-2));
        File.SetLastWriteTime(b2, DateTime.Now);
        var model2 = new DuplicateFinderModel { MinSizeBytes = 64, ScanRoot = root2 };
        await model2.ScanAsync();
        model2.SmartSelect(keepOldest: true);
        model2.DeleteOverride = _ => false;
        await model2.DeleteSelectedAsync();
        Check.Equal(1, model2.FailedLastRun, "删除失败计入失败数");
        Check.Equal(1, model2.GroupCount, "失败不收缩组");
        Check.Equal(2, model2.Groups[0].Files.Count, "失败保留全部副本");
        Check.Equal(1, model2.SelectedCount, "失败保留勾选");

        // 取消
        string root3 = Directory.CreateDirectory(Path.Combine(fixtures, "dups-cancel")).FullName;
        for (int i = 0; i < 400; i++)
            File.WriteAllBytes(Path.Combine(root3, "f" + i + ".bin"), new byte[4096]);
        var model3 = new DuplicateFinderModel { MinSizeBytes = 1024, ScanRoot = root3 };
        bool cancelRequested = false;
        model3.PropertyChanged += (_, e) =>
        {
            // 扫描线程报出第一句进度时才取消，取消一定落在扫描进行中，不受机器负载影响
            if (e.PropertyName != nameof(DuplicateFinderModel.StatusText) || cancelRequested) return;
            cancelRequested = true;
            model3.Cancel();
        };
        await model3.ScanAsync();
        Check.True(cancelRequested, "取消请求确实发出");
        Check.True(model3.IsCancelled && model3.StatusText.Contains("取消"), "重复扫描可取消");

        // 参数校验
        var model4 = new DuplicateFinderModel();
        await model4.ScanAsync("");
        Check.True(model4.LastError != null, "空扫描根给出可读错误");
        model4.MinSizeBytes = 0;
        model4.ScanRoot = root;
        await model4.ScanAsync();
        Check.True(model4.LastError != null && model4.LastError.Contains("阈值"), "非法阈值给出可读错误");
    }

    // ------------------------------------------------------------ 增长诊断页模型

    private static async Task TestGrowthAsync(string fixtures)
    {
        string baseDir = Directory.CreateDirectory(Path.Combine(fixtures, "growth")).FullName;
        string baselinePath = Path.Combine(baseDir, "growth-baseline.json");
        long freeNow = 10L * 1024 * 1024 * 1024;
        long tempSize = 1000;
        var measure = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        string userTemp = Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Temp").TrimEnd('\\');
        measure[userTemp] = tempSize;
        GrowthAnalysis.BaselinePathOverride = () => baselinePath;
        GrowthAnalysis.FreeSpaceOverride = () => freeNow;
        GrowthAnalysis.MeasureOverride = (path, _) =>
            measure.TryGetValue(path.TrimEnd('\\'), out var v) ? v : -1;

        // 无基线状态 + 基线落盘
        Check.True(GrowthAnalysis.LoadBaseline() == null, "无基线文件时读取返回 null");
        var model = new GrowthAnalysis();
        await model.AnalyzeAsync();
        Check.True(model.LastError == null, "首次对比无错误");
        Check.False(model.HasBaseline, "首次对比无基线");
        Check.True(model.BaselineTime == null && model.FreeDelta == null, "无基线时不给基线时间与差值");
        Check.True(model.StatusText.Contains("基线"), "无基线时状态提示建立基线");
        Check.True(File.Exists(baselinePath), "首次对比后写出基线文件");
        Check.False(File.ReadAllText(baselinePath).Contains("\\u"), "基线 JSON 中文不转义（PS 可读）");
        Check.True(model.Locations.Count == 24, "位置清单共 24 个");

        var loaded = GrowthAnalysis.LoadBaseline();
        Check.True(loaded != null && loaded.Sizes["User Temp"] == 1000 && loaded.FreeBytes == freeNow,
            "基线往返：体积与可用空间一致");
        Check.True(loaded!.Sizes["Tencent (Roaming)"] == -1, "PS 端 null（测不到）读侧归一为 -1");
        Check.True(Math.Abs((loaded.CapturedAt - DateTime.Now).TotalMinutes) < 5, "基线时间为本次采集时间");

        // 纯计算：增量、日均、阈值、排序
        long mb = 1024 * 1024;
        var prevRows = GrowthAnalysis.BuildLocationRows(
            new Dictionary<string, long> { ["User Temp"] = mb },
            new Dictionary<string, long> { ["User Temp"] = 101 * mb }, 1.0);
        var exactRow = prevRows.Single(r => r.PrevBytes >= 0);
        Check.True(exactRow.DeltaBytes == 100 * mb && Math.Abs(exactRow.MbPerDay!.Value - 100) < 1e-9
            && !exactRow.ExceedsThreshold, "恰 100 MB/天 不超阈值（口径 >100）");
        var overRows = GrowthAnalysis.BuildLocationRows(
            new Dictionary<string, long> { ["User Temp"] = mb },
            new Dictionary<string, long> { ["User Temp"] = 101 * mb + 512 * 1024 }, 1.0);
        Check.True(overRows.Single(r => r.PrevBytes >= 0).ExceedsThreshold, "超过 100 MB/天 标记泄漏");
        var noDays = GrowthAnalysis.BuildLocationRows(
            new Dictionary<string, long> { ["User Temp"] = mb },
            new Dictionary<string, long> { ["User Temp"] = 101 * mb }, 0);
        Check.True(noDays.Single(r => r.PrevBytes >= 0).MbPerDay == null, "间隔为 0 不给日均");
        var noPrev = GrowthAnalysis.BuildLocationRows(null, new Dictionary<string, long> { ["User Temp"] = mb }, 1.0);
        Check.True(noPrev.All(r => r.DeltaBytes == null && !r.ExceedsThreshold), "无前值不给增量");

        // 第二次对比：Temp 增长、C 盘变多
        freeNow = 12L * 1024 * 1024 * 1024;
        tempSize = 300L * mb;
        measure[userTemp] = tempSize;
        await model.AnalyzeAsync();
        Check.True(model.LastError == null, "第二次对比无错误");
        Check.True(model.HasBaseline && model.BaselineTime != null, "第二次对比有基线与基线时间");
        Check.True(model.IntervalDays >= 0.5, "间隔天数下限 0.5");
        Check.Equal(10L * 1024 * 1024 * 1024, model.FreeBefore, "C 盘可用前值");
        Check.Equal(12L * 1024 * 1024 * 1024, model.FreeAfter, "C 盘可用后值");
        Check.Equal(2L * 1024 * 1024 * 1024, model.FreeDelta!.Value, "可用空间差值");
        var tempRow = model.Locations.First(r => r.Label == "User Temp");
        Check.True(tempRow.DeltaBytes == tempSize - 1000, "位置增量计算");
        Check.True(tempRow.MbPerDay > 100, "日均增速换算");
        Check.True(tempRow.ExceedsThreshold, "超阈值标记");
        Check.Equal("User Temp", model.Locations[0].Label, "按增量降序排列");
        Check.True(model.StatusText.Contains("对比完成") && model.StatusText.Contains("净增"), "状态文字含前后对比");

        // 独立采集基线
        File.Delete(baselinePath);
        freeNow = 5L * 1024 * 1024 * 1024;
        await model.CaptureBaselineAsync();
        Check.True(model.LastError == null && model.StatusText.Contains("基线已建立"), "采集基线状态文字");
        Check.True(GrowthAnalysis.LoadBaseline() != null, "采集后基线落盘");

        // 取消路径（测量注入点立即取消）
        GrowthAnalysis.MeasureOverride = (_, token) => { token.ThrowIfCancellationRequested(); return 1; };
        string cancelPath = Path.Combine(baseDir, "cancel-baseline.json");
        GrowthAnalysis.BaselinePathOverride = () => cancelPath;
        var cancelModel = new GrowthAnalysis();
        var analyzeTask = cancelModel.AnalyzeAsync();
        cancelModel.Cancel();
        await analyzeTask;
        Check.True(cancelModel.IsCancelled && cancelModel.StatusText.Contains("取消"), "增长对比可取消");
        Check.False(File.Exists(cancelPath), "取消后不写出基线");
    }
}
