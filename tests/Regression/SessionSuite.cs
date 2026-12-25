using CacheCleaner;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Navigation;
using System.Diagnostics;

/// <summary>
/// 「清理会话」表现层模型测试：--session 运行。
/// 只用临时目录与注入的 CleanerHook，不触碰真实缓存；设置目录经 DataDirOverride 指到临时位置。
/// </summary>
internal sealed class SessionSuite : ITestSuite
{
    private static string _suiteTemp = "";

    public string Key => "session";

    public int Run(string[] args)
    {
        string? originalOverride = AppSettings.DataDirOverride;
        bool originalPreview = AppSettings.PreviewMode;
        string temp = Check.TempDir();
        _suiteTemp = temp;
        AppSettings.DataDirOverride = temp;
        var originalLogDir = CleanLog.LogDirOverride;
        CleanLog.LogDirOverride = () => temp;
        try
        {
            var watch = Stopwatch.StartNew();
            RunAll();
            watch.Stop();
            Console.WriteLine($"SESSION_OK elapsed={watch.Elapsed.TotalSeconds:F2}s");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            CleanLog.LogDirOverride = originalLogDir;
            AppSettings.DataDirOverride = originalOverride;
            AppSettings.PreviewMode = originalPreview;
            CacheScanner.DryRun = false;
            try { foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); } catch { }
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static void RunAll()
    {
        TestSizeFormat();
        TestOutcomeMapping();
        TestReadOnlyNotCheckable();
        TestSelectAllTotals();
        TestPlanAndSelectTier();
        TestNeverAutoCheck();
        TestFilterSearchGroups();
        TestConfirmGate();
        TestBlockerCancelAndSkip();
        TestHookPerRowOnce();
        TestPreviewMode();
        TestPhaseTransitions();
        TestCleanCancelKeepsCompleted();
        TestLockedRetry();
        TestSnapshotRoundTrip();
        TestProjectScan();
        TestIncompleteSizeText();
        TestEngineResultFields();
        TestSummaryCarriesEngineDetails();
        TestAddExternal();
        TestSpaceCleanMode();
        TestLeaveGuard();
    }

    // ---------- 引擎新增字段 ----------

    private static void TestEngineResultFields()
    {
        var command = new CleanItemRow(Item("映射命令", 0));
        command.ApplyResult(new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1, Detail = "DISM 组件存储清理完成" }, isPreview: false);
        Check.Equal(ItemOutcome.Executed, command.Outcome, "命令式条目映射为 Executed");
        Check.Equal("已执行", command.OutcomeText, "命令式条目文案为「已执行」");
        Check.True(command.IsSettled, "已执行的行视为已收尾");

        var empty = new CleanItemRow(Item("映射空项", 0));
        empty.ApplyResult(new CleanResult { SkippedCount = 1, Detail = "扫描时为空，无需处理" }, isPreview: false);
        Check.Equal(ItemOutcome.Skipped, empty.Outcome, "0 B 条目为 Skipped");
        Check.Equal("扫描时为空，无需处理", empty.OutcomeDetail, "0 B 条目沿用引擎说明");

        var kept = new CleanItemRow(Item("映射保留项", 40));
        kept.ApplyResult(new CleanResult(60, 3, 0, 0, 0, 0) { ProtectedKeptCount = 2, LinkedKeptCount = 1 }, isPreview: false);
        Check.Equal(ItemOutcome.Cleaned, kept.Outcome, "无失败的保留项仍算 Cleaned");
        Check.Equal("仍有保留项", kept.OutcomeText, "有残留时文案为「仍有保留项」");
        Check.Equal("保留受保护内容 2 处；保留目录链接 1 个", kept.OutcomeDetail, "无 Detail 时用结构化计数说明保留内容");

        var scheduleDenied = new CleanItemRow(Item("映射登记失败", 100));
        scheduleDenied.ApplyResult(new CleanResult(0, 0, 1, 0, 0, 0) { RebootScheduleFailedCount = 1 }, isPreview: false);
        Check.Equal(ItemOutcome.Locked, scheduleDenied.Outcome, "占用行为 Locked");
        Check.True(scheduleDenied.OutcomeDetail.Contains("登记重启后删除被拒"), "重启删除登记被拒单独说明");

        var rebootOnly = new CleanItemRow(Item("映射待重启", 100));
        rebootOnly.ApplyResult(new CleanResult(0, 0, 0, 0, 0, 2), isPreview: false);
        Check.Equal("已登记 2 个文件在重启后删除", rebootOnly.OutcomeDetail, "待重启无 Detail 时给出可读说明");
    }

    private static void TestSummaryCarriesEngineDetails()
    {
        var session = SessionWith(Item("命令缓存", 300), Item("占用缓存", 500));
        session.SelectAll(true);
        session.CleanerHook = (item, _, _) => item.Name == "命令缓存"
            ? new CleanResult(0, 0, 0, 0, 0, 0) { ExecutedCount = 1 }
            : new CleanResult(100, 1, 2, 3, 0, 0)
            {
                LockedSamplePaths = [@"C:\x\a.dll", @"C:\x\b.dll"],
                LockedPaths = [@"C:\x\a.dll", @"C:\x\b.dll"],
                FailureGroups = [new FailureGroup(FailureKind.Denied, @"C:\x", 3, [@"C:\x\c.dat"])],
                RebootScheduleFailedCount = 1
            };
        var summary = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();

        Check.True(summary != null, "清理返回汇总");
        Check.Equal(1, summary!.ExecutedCount, "汇总带「已执行」计数");
        Check.Equal(2, summary.StillLockedPaths.Count, "汇总带完整被占用清单");
        Check.Equal(1, summary.Groups.Count, "汇总带失败分组");
        Check.Equal("权限或系统保护", summary.Groups[0].KindLabel, "失败分组带中文原因标签");
        Check.Equal(3, summary.Groups[0].Count, "失败分组带路径数");
        Check.Equal(1, summary.RebootScheduleFailedCount, "汇总带重启删除登记失败计数");
        Check.Equal(1, summary.CleanedCount, "已执行计入已清理行数");
        Check.Equal(1, summary.PartialCount, "有释放也有失败的行计为部分清理");
        Check.Equal(0, summary.FailedCount, "有释放的行不计入失败");
        Check.Equal(ItemOutcome.Executed, session.Rows.Single(r => r.Name == "命令缓存").Outcome, "逐行结果为 Executed");
    }

    private static void TestAddExternal()
    {
        static CacheItem External(string name, string path, long bytes, bool exists = true) => new()
        {
            Name = name,
            Category = "空间分析",
            Path = path,
            Desc = "空间分析发现的位置",
            SizeBytes = bytes,
            Exists = exists,
            Risk = RiskLevel.Warn,
            NeverAutoCheck = true,
            AllowCrossDrive = true
        };

        var session = SessionWith(Item("已有缓存", 100));
        string existingPath = session.Rows[0].Item.Path;
        int added = session.AddExternal(
        [
            External("[空间分析] 甲", @"D:\big\a", 1000),
            External("[空间分析] 重复路径", existingPath, 9999),
            External("[空间分析] 已消失", @"D:\big\gone", 10, exists: false)
        ]);

        Check.Equal(1, added, "外部条目去重后并入 1 项");
        Check.Equal(2, session.Rows.Count, "并入后行数");
        var row = session.Rows.Single(r => r.Name == "[空间分析] 甲");
        Check.False(row.IsChecked, "并入的空间分析条目默认不勾选");
        Check.Equal("空间分析", row.Category, "并入条目归入空间分析分组");
        Check.Equal(SessionPhase.Results, session.Phase, "并入后进入结果态");
        Check.True(session.StatusDetail.Contains("新增 1 项"), "状态说明提示新增项数");
        Check.Equal(1, session.Groups.Count(g => g.Name == "空间分析"), "分组里出现空间分析");
        Check.Equal(0, session.AddExternal([External("[空间分析] 甲", @"D:\big\a", 1000)]), "重复并入同一位置不再新增");

        var fresh = new CleanSession();
        int first = fresh.AddExternal([External("[空间分析] 乙", @"E:\big\b", 2000)]);
        Check.Equal(1, first, "空会话可直接并入");
        Check.Equal(SessionPhase.Results, fresh.Phase, "空会话并入后进入结果态");
        Check.True(fresh.StatusDetail.Contains("空间分析送来 1 项"), "只有空间分析条目时提示来源");
    }

    private static void TestSpaceCleanMode()
    {
        var original = AdHocCleaner.SessionMode;
        try
        {
            AdHocCleaner.SessionMode = AdHocMode.RecycleBin;
            var session = new CleanSession();
            Check.Equal(SpaceCleanMode.RecycleBin, session.SpaceCleanMode, "空间分析条目默认移入回收站");
            Check.Equal(3, CleanSession.SpaceCleanModes.Count, "提供三种清理方式");
            Check.True(CleanSession.SpaceCleanModes.All(o => !string.IsNullOrWhiteSpace(o.Hint)), "每种方式带后果说明");

            session.SpaceCleanMode = SpaceCleanMode.PermanentDelete;
            Check.Equal(AdHocMode.PermanentDelete, AdHocCleaner.SessionMode, "界面枚举映射到引擎模式");
            Check.Equal(SpaceCleanMode.PermanentDelete, session.SpaceCleanMode, "设置后读回一致");

            session.SpaceCleanMode = SpaceCleanMode.EmptyDirectory;
            Check.Equal(AdHocMode.EmptyDirectory, AdHocCleaner.SessionMode, "只清空内容映射到引擎模式");
        }
        finally { AdHocCleaner.SessionMode = original; }
    }

    private static void TestLeaveGuard()
    {
        var idle = new CleanSession();
        Check.True(((IPageGuard)idle).LeaveBlockedReason is null, "空闲时允许离开清理页");
        Check.True(((IPageGuard)idle).ConfirmLeaveAsync().GetAwaiter().GetResult(), "空闲时离开无需确认");

        var session = SessionWith(Item("慢缓存", 100));
        session.SelectAll(true);
        using var gate = new ManualResetEventSlim(false);
        session.CleanerHook = (_, _, _) =>
        {
            gate.Wait();
            return new CleanResult(100, 1, 0, 0, 0, 0);
        };
        var cleaning = session.CleanAsync(CancellationToken.None);
        try
        {
            Check.True(SpinWait.SpinUntil(() => session.Phase == SessionPhase.Cleaning, 5000), "进入清理中");
            Check.True(((IPageGuard)session).LeaveBlockedReason is not null, "清理中阻止离开");
        }
        finally { gate.Set(); }
        cleaning.GetAwaiter().GetResult();
        Check.True(((IPageGuard)session).LeaveBlockedReason is null, "清理结束后恢复离开");
    }

    // ---------- 夹具 ----------

    private static CacheItem Item(string name, long bytes, RiskLevel risk = RiskLevel.Safe,
        string category = "常用软件", bool neverAuto = false, bool readOnly = false, string? guard = null)
    {
        var item = new CacheItem
        {
            Name = name,
            Category = category,
            Path = Path.Combine(Path.GetTempPath(), "cc-session-fixture", name),
            Desc = name + " 的说明",
            SizeBytes = bytes,
            Exists = true,
            Risk = risk
        };
        if (neverAuto) item.NeverAutoCheck = true;
        if (readOnly) item.RuleCleanMode = "reportOnly";
        if (guard != null) item.GuardProcesses = [guard];
        return item;
    }

    private static CleanSession SessionWith(params CacheItem[] items)
    {
        var session = new CleanSession();
        ResetSnapshot();
        session.LoadRows(items);
        return session;
    }

    /// <summary>勾选快照恢复为「有快照但为空」，隔离用例间状态。</summary>
    private static void ResetSnapshot() => AppSettings.Save(false, Array.Empty<string>());

    // ---------- 用例 ----------

    private static void TestSizeFormat()
    {
        Check.Equal("0 B", SizeFormat.Adaptive(0), "0 字节显示 0 B");
        Check.Equal("0 B", SizeFormat.Adaptive(-5), "负数按 0 B 处理");
        Check.Equal("512 B", SizeFormat.Adaptive(512), "512 B");
        Check.Equal("999 B", SizeFormat.Adaptive(999), "字节区间保留精确整数");
        Check.Equal("1 KB", SizeFormat.Adaptive(1024), "1024 B = 1 KB");
        Check.Equal("1.5 KB", SizeFormat.Adaptive(1536), "1536 B = 1.5 KB");
        Check.Equal("1.25 MB", SizeFormat.Adaptive(1310720), "1310720 B = 1.25 MB");
        Check.Equal("128 MB", SizeFormat.Adaptive(128L * 1024 * 1024), "128 MB");
        Check.Equal("512 KB", SizeFormat.Adaptive(512L * 1024), "512 KB");
        Check.Equal("10 MB", SizeFormat.Adaptive(10L * 1024 * 1024), "10 MB");
        Check.Equal("1.5 GB", SizeFormat.Adaptive(1610612736), "1.5 GB");
        Check.Equal("2 TB", SizeFormat.Adaptive(2199023255552), "2 TB");
        Check.Equal("≥1.5 KB", SizeFormat.Adaptive(1536, incomplete: true), "统计不完整带 ≥ 前缀");
        Check.Equal("12-22 14:05", SizeFormat.ShortDate(new DateTime(2024, 12, 22, 14, 5, 0)), "短日期格式");
    }

    private static void TestOutcomeMapping()
    {
        void Map(string label, CleanResult result, ItemOutcome outcome, string text, long sizeLeft = 0, bool preview = false)
        {
            var item = Item("映射" + label, sizeLeft + 100);
            item.SizeBytes = sizeLeft;
            var row = new CleanItemRow(item);
            row.ApplyResult(result, preview);
            Check.Equal(outcome, row.Outcome, $"映射 {label}: Outcome");
            Check.Equal(text, row.OutcomeText, $"映射 {label}: 文案");
        }

        Map("跳过", new CleanResult(0, 0, 0, 0, 0, 0) { SkippedCount = 1, Detail = "正在运行：x" },
            ItemOutcome.Skipped, "已跳过");
        Map("部分", new CleanResult(50, 2, 1, 0, 0, 0), ItemOutcome.Partial, "部分清理");
        Map("占用", new CleanResult(0, 0, 3, 0, 0, 0), ItemOutcome.Locked, "被占用");
        Map("权限", new CleanResult(0, 0, 0, 2, 0, 0), ItemOutcome.Denied, "权限不足");
        Map("失败", new CleanResult(0, 0, 0, 0, 1, 0), ItemOutcome.Failed, "清理失败");
        Map("重启", new CleanResult(0, 0, 0, 0, 0, 2), ItemOutcome.RebootPending, "等待重启");
        Map("完成", new CleanResult(100, 5, 0, 0, 0, 0), ItemOutcome.Cleaned, "已清理", sizeLeft: 0);
        Map("保留", new CleanResult(0, 0, 0, 0, 0, 0), ItemOutcome.Cleaned, "仍有保留项", sizeLeft: 10);
        Map("预览", new CleanResult(500, 3, 0, 0, 0, 0), ItemOutcome.Cleaned, "预览完成", preview: true);

        var item = Item("映射明细", 100);
        var row = new CleanItemRow(item);
        row.ApplyResult(new CleanResult(0, 0, 3, 1, 1, 2), isPreview: false);
        Check.Equal("占用 3，权限 1，失败 1，待重启 2", row.OutcomeDetail, "无 Detail 时给计数说明");
    }

    private static void TestReadOnlyNotCheckable()
    {
        var session = SessionWith(
            Item("普通缓存甲", 100),
            Item("报告目录（用户数据）", 200, readOnly: true));
        var normal = session.Rows.Single(r => r.Name == "普通缓存甲");
        var readOnly = session.Rows.Single(r => r.Name == "报告目录（用户数据）");
        Check.True(readOnly.IsReadOnly, "reportOnly 行判定为只读");
        Check.False(readOnly.IsChecked, "只读行初始不勾选");

        session.SetChecked(readOnly, true);
        Check.False(readOnly.IsChecked, "SetChecked 无法勾选只读行");
        session.SelectAll(true);
        Check.True(normal.IsChecked, "全选勾选可清理行");
        Check.False(readOnly.IsChecked, "全选不勾选只读行");
        Check.Equal(1, session.SelectedCount, "只读行不计入已选数");
        Check.Equal(100L, session.SelectedBytes, "已选字节只含可清理行");
    }

    private static void TestSelectAllTotals()
    {
        var session = SessionWith(
            Item("缓存一", 100),
            Item("缓存二", 200, RiskLevel.Warn),
            Item("缓存三", 300, RiskLevel.Danger),
            Item("缓存四", 400, neverAuto: true),
            Item("缓存五", 500, readOnly: true));

        Check.Equal(5, session.TotalCount, "行总数");
        Check.Equal(4, session.CleanableCount, "可清理数不含只读");
        Check.Equal(1500L, session.FoundBytes, "发现字节含只读行");
        Check.Equal(1000L, session.CleanableBytes, "可处理占用不含只读行");

        session.SelectAll(true);
        Check.Equal(3, session.SelectedCount, "全选只含可清理且非 NeverAutoCheck 的行");
        Check.Equal(600L, session.SelectedBytes, "全选合计字节 600");
        Check.Equal(1, session.SelectedWarnCount, "已选注意数");
        Check.Equal(1, session.SelectedDangerCount, "已选危险数");

        session.SelectAll(false);
        Check.Equal(0, session.SelectedCount, "全不选");
        Check.True(session.ReclaimText.Contains(SizeFormat.Adaptive(1000)), "可处理占用文案");
    }

    private static void TestPlanAndSelectTier()
    {
        var session = SessionWith(
            Item("安全缓存", 100),
            Item("注意缓存", 200, RiskLevel.Warn),
            Item("危险缓存", 300, RiskLevel.Danger),
            Item("永不自动缓存", 400, neverAuto: true),
            Item("只读缓存", 500, readOnly: true));

        var plan = session.Plan!;
        Check.Equal(1, plan.SafeCount, "Plan 安全档计数（NeverAutoCheck/只读不计入）");
        Check.Equal(100L, plan.SafeBytes, "Plan 安全档字节");
        Check.Equal(1, plan.ReviewCount, "Plan 注意档计数");
        Check.Equal(1, plan.ExpertCount, "Plan 危险档计数");

        session.SelectTier(SmartTier.Safe);
        Check.True(session.Rows.Single(r => r.Name == "安全缓存").IsChecked, "仅选安全项勾选安全行");
        Check.False(session.Rows.Single(r => r.Name == "注意缓存").IsChecked, "仅选安全项取消注意行");
        Check.False(session.Rows.Single(r => r.Name == "危险缓存").IsChecked, "仅选安全项取消危险行");
        Check.False(session.Rows.Single(r => r.Name == "永不自动缓存").IsChecked, "仅选安全项不勾 NeverAutoCheck");

        session.SelectTier(SmartTier.Review);
        Check.True(session.Rows.Single(r => r.Name == "注意缓存").IsChecked, "选注意档");
        Check.Equal(1, session.SelectedCount, "选注意档后仅 1 行勾选");

        // SelectTier 只作用于可见行：隐藏行不被改动
        session.SelectTier(SmartTier.Review);
        session.Filter.Risk = RiskFilter.Safe;
        session.ApplyFilter();
        session.SelectTier(SmartTier.Expert);
        Check.False(session.Rows.Single(r => r.Name == "安全缓存").IsChecked, "Expert 档取消可见安全行");
        Check.True(session.Rows.Single(r => r.Name == "注意缓存").IsChecked, "筛选隐藏的注意行不被 SelectTier 触碰");
        Check.False(session.Rows.Single(r => r.Name == "永不自动缓存").IsChecked, "可见的 NeverAutoCheck 行仍不被档位勾选");
    }

    private static void TestNeverAutoCheck()
    {
        var session = SessionWith(
            Item("普通缓存乙", 100),
            Item("Windows 组件存储 (WinSxS)", 400, neverAuto: true),
            Item("自标 NeverAuto", 300, neverAuto: true));

        session.SelectAll(true);
        Check.True(session.Rows.Single(r => r.Name == "普通缓存乙").IsChecked, "NeverAutoCheck 用例：普通行被勾选");
        Check.False(session.Rows.Single(r => r.Name == "Windows 组件存储 (WinSxS)").IsChecked,
            "AppSettings.NeverAutoCheckNames 命中的行不被全选勾选");
        Check.False(session.Rows.Single(r => r.Name == "自标 NeverAuto").IsChecked, "Item.NeverAutoCheck 行不被全选勾选");

        ResetSnapshot();
        session.SelectTier(SmartTier.Safe);
        Check.False(session.Rows.Single(r => r.Name == "Windows 组件存储 (WinSxS)").IsChecked, "安全档选择也不勾 NeverAutoCheck");

        // 智能清理只处理可勾选的安全行
        var calls = new Dictionary<string, int>();
        session.CleanerHook = (item, _, _) => { calls[item.Name] = calls.GetValueOrDefault(item.Name) + 1; return new CleanResult(1, 1, 0, 0, 0, 0); };
        var summary = session.CleanSmartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(summary != null && summary.CleanedCount == 1, "智能清理只清安全行");
        Check.False(calls.ContainsKey("Windows 组件存储 (WinSxS)"), "智能清理不触碰 NeverAutoCheck 行");
        Check.True(session.Rows.Single(r => r.Name == "自标 NeverAuto").Outcome == ItemOutcome.None, "自标 NeverAuto 未被处理");
    }

    private static void TestFilterSearchGroups()
    {
        var session = SessionWith(
            Item("浏览器缓存甲", 100, category: "浏览器"),
            Item("浏览器缓存乙", 200, RiskLevel.Warn, category: "浏览器"),
            Item("开发缓存丙", 300, RiskLevel.Danger, category: "开发与AI"),
            Item("只读报告项", 400, readOnly: true, category: "只读报告"),
            Item("零字节项", 0, category: "浏览器"));

        Check.Equal(2, session.HiddenCount, "默认隐藏只读与 0 字节项");
        Check.Equal(3, session.VisibleRows().Count, "默认可见 3 行");
        Check.Equal(2, session.Groups.Count, "默认分组数（浏览器/开发与AI）");
        Check.Equal("浏览器", session.Groups[0].Name, "分组按固定顺序排列");
        Check.Equal(2, session.Groups[0].Count, "浏览器组行数");
        Check.Equal(300L, session.Groups[0].TotalBytes, "浏览器组合计字节（0 字节项隐藏）");

        session.ShowReadOnlyAndEmpty = true;
        Check.Equal(0, session.HiddenCount, "显示只读后无隐藏");
        Check.Equal(5, session.VisibleRows().Count, "全部可见");
        Check.Equal(3, session.Groups.Count, "只读报告组出现");
        Check.True(session.FoundText.Contains("5"), "计数文案包含总数");

        // 组头三态
        var browser = session.Groups.First(g => g.Name == "浏览器");
        browser.Rows.First(r => r.Name == "浏览器缓存甲").IsChecked = true;
        Check.True(browser.IsChecked == null, "组头部分选中为 null");
        session.SetGroupChecked(browser, true);
        Check.True(browser.IsChecked == true, "组内全选后组头为 true");
        Check.True(browser.Rows.First(r => r.Name == "零字节项").IsChecked, "组勾选覆盖 0 字节行");
        Check.False(session.Rows.Single(r => r.Name == "只读报告项").IsChecked, "组勾选不触碰其他组的只读行");
        session.ToggleGroup(browser);
        Check.True(browser.IsChecked == false, "组头切换后为 false");
        Check.Equal(0, session.SelectedCount, "组取消后已选数为 0");

        // 风险筛选 + 搜索
        session.ShowReadOnlyAndEmpty = false;
        session.Filter.Risk = RiskFilter.Warn;
        session.ApplyFilter();
        Check.Equal(1, session.VisibleRows().Count, "风险筛选只留注意行");
        Check.Equal(4, session.HiddenCount, "风险筛选隐藏计数");
        Check.Equal(1, session.Groups.Count, "风险筛选后仅一组");

        session.Filter.Risk = RiskFilter.All;
        session.Filter.Search = "开发";
        session.ApplyFilter();
        Check.Equal(1, session.VisibleRows().Count, "搜索命中 1 行");
        session.Filter.Search = "的说明";
        session.ApplyFilter();
        Check.Equal(3, session.VisibleRows().Count, "搜索说明列命中全部有说明的可见行");
        session.Filter.Search = "不存在关键字";
        session.ApplyFilter();
        Check.Equal(0, session.VisibleRows().Count, "搜索无命中");
        Check.True(session.FoundText.Contains("0 / 5"), "筛选计数文案");
    }

    private static void TestConfirmGate()
    {
        // 选中项含注意/高风险时必须确认；拒绝则不清理
        var session = SessionWith(
            Item("安全缓存丁", 100),
            Item("注意缓存戊", 200, RiskLevel.Warn));
        int hookCalls = 0;
        session.SelectAll(true);
        session.CleanerHook = (item, _, _) => { Interlocked.Increment(ref hookCalls); return new CleanResult(1, 1, 0, 0, 0, 0); };
        IReadOnlyList<CleanItemRow>? confirmedRows = null;
        session.ConfirmAsync = rows => { confirmedRows = rows; return Task.FromResult(false); };

        var rejected = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(rejected == null, "确认被拒时不清理（返回 null）");
        Check.Equal(0, hookCalls, "确认被拒时引擎替身未被调用");

        session.ConfirmAsync = rows => { confirmedRows = rows; return Task.FromResult(true); };
        var accepted = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(accepted != null && accepted.TotalCount == 2, "确认通过后清理执行");
        Check.True(confirmedRows!.Any(r => r.Name == "注意缓存戊"), "确认回调收到选中行");

        // 只含安全项时不触发确认回调
        var safeSession = SessionWith(Item("纯安全缓存", 100));
        safeSession.SelectAll(true);
        safeSession.ConfirmAsync = _ => throw new InvalidOperationException("安全项不应触发确认");
        safeSession.CleanerHook = (_, _, _) => new CleanResult(10, 1, 0, 0, 0, 0);
        var safeSummary = safeSession.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(safeSummary != null && safeSummary.CleanedCount == 1, "只含安全项直接清理且不触发确认");
    }

    private static void TestBlockerCancelAndSkip()
    {
        string self = Process.GetCurrentProcess().ProcessName;
        var session = SessionWith(Item("有守卫缓存", 100, guard: self));
        session.SelectAll(true);
        int hookCalls = 0;
        session.CleanerHook = (_, _, _) => { hookCalls++; return new CleanResult(1, 1, 0, 0, 0, 0); };
        IReadOnlyList<BlockedProcessInfo>? seenBlockers = null;
        session.ResolveBlockersAsync = blockers => { seenBlockers = blockers; return Task.FromResult(UnlockDecision.Cancel); };

        var cancelled = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(cancelled == null, "守卫进程「取消」时不清理");
        Check.Equal(0, hookCalls, "守卫进程「取消」时替身未被调用");
        var blockersSeen = seenBlockers!;
        Check.True(blockersSeen.Single().ProcessName == self, "守卫回调收到进程名");
        Check.True(blockersSeen.Single().BlockedRows.Single().Name == "有守卫缓存", "守卫回调收到受阻行");

        session.ResolveBlockersAsync = _ => Task.FromResult(UnlockDecision.SkipLocked);
        var skipped = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(skipped != null, "守卫进程「跳过继续」时执行清理");
        Check.Equal(1, hookCalls, "跳过继续后替身被调用");
    }

    private static void TestHookPerRowOnce()
    {
        var session = SessionWith(
            Item("并行缓存一", 300),
            Item("并行缓存二", 200),
            Item("并行缓存三", 100));
        session.SelectAll(true);
        var calls = new Dictionary<string, int>();
        session.CleanerHook = (item, _, _) =>
        {
            lock (calls) calls[item.Name] = calls.GetValueOrDefault(item.Name) + 1;
            item.SizeBytes = 0;
            return new CleanResult(item.SizeBytes + 10, 1, 0, 0, 0, 0);
        };

        var summary = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(summary != null, "注入替身的清理返回汇总");
        Check.Equal(3, summary!.TotalCount, "汇总总行数");
        Check.Equal(3, summary.CleanedCount, "汇总已清行数");
        Check.Equal(30L, summary.FreedBytes, "汇总释放字节（每行 10）");
        foreach (var row in session.Rows)
        {
            Check.Equal(1, calls.GetValueOrDefault(row.Name), $"每行恰好调用一次：{row.Name}");
            Check.Equal(ItemOutcome.Cleaned, row.Outcome, $"逐行写结果：{row.Name}");
        }
        Check.Equal(0L, session.SelectedBytes, "清理后选中字节归零（残留尺寸回写）");
    }

    private static void TestPreviewMode()
    {
        var session = SessionWith(Item("预览缓存", 100));
        session.SelectAll(true);
        session.PreviewMode = true;
        bool dryRunSeen = false;
        session.CleanerHook = (_, _, _) => { dryRunSeen = CacheScanner.DryRun; return new CleanResult(100, 1, 0, 0, 0, 0); };

        var summary = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(summary != null && summary.IsPreview, "预览模式汇总带 IsPreview");
        Check.True(dryRunSeen, "清理期间引擎 DryRun 已置位");
        Check.False(CacheScanner.DryRun, "清理结束后 DryRun 恢复 false");
        Check.True(session.Rows[0].OutcomeText == "预览完成", "预览行文案");
        Check.True(session.StatusText == "预览完成", "预览完成状态文案");
        session.PreviewMode = false;
        Check.False(AppSettings.PreviewMode, "PreviewMode 同步到设置");
    }

    private static void TestPhaseTransitions()
    {
        var session = new CleanSession();
        Check.Equal(SessionPhase.Idle, session.Phase, "初始为 Idle");

        ResetSnapshot();
        session.LoadRows([Item("迁移缓存", 100)]);
        Check.Equal(SessionPhase.Results, session.Phase, "装行后为 Results");

        session.SelectAll(true);
        SessionPhase seenDuringClean = SessionPhase.Idle;
        SessionPhase phaseAfterRejectedScan = SessionPhase.Idle;
        session.CleanerHook = (item, _, _) =>
        {
            seenDuringClean = session.Phase;
            // 忙态下发起扫描应立即返回且不改变状态（不会执行真实扫描）
            session.ScanAsync(CancellationToken.None).GetAwaiter().GetResult();
            phaseAfterRejectedScan = session.Phase;
            return new CleanResult(1, 1, 0, 0, 0, 0);
        };
        session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.Equal(SessionPhase.Cleaning, seenDuringClean, "清理期间处于 Cleaning");
        Check.Equal(SessionPhase.Cleaning, phaseAfterRejectedScan, "忙态下的扫描请求被拒绝且状态不变");
        Check.Equal(SessionPhase.Completed, session.Phase, "清理完成进入 Completed");

        session.ClearResults();
        Check.Equal(SessionPhase.Idle, session.Phase, "清空结果回到 Idle");
        Check.Equal(0, session.TotalCount, "清空后无行");

        // 项目扫描走真实引擎（临时夹具），验证 Scanning → Results
        string root = Directory.CreateDirectory(Path.Combine(_suiteTemp, "proj-scan-root")).FullName;
        string proj = Directory.CreateDirectory(Path.Combine(root, "proj")).FullName;
        File.WriteAllText(Path.Combine(proj, "package.json"), "{}");
        string nm = Directory.CreateDirectory(Path.Combine(proj, "node_modules")).FullName;
        using (var fs = File.Create(Path.Combine(nm, "data.bin"))) fs.SetLength(2 * 1024 * 1024);
        session.ScanProjectAsync(root, CancellationToken.None).GetAwaiter().GetResult();
        Check.Equal(SessionPhase.Results, session.Phase, "项目扫描后为 Results");
        Check.Equal(1, session.TotalCount, "项目扫描发现 1 项");
        Check.True(session.Rows[0].DisplayName.StartsWith("[自动发现] [项目] "), "项目行显示自动发现前缀");
        Check.False(session.Rows[0].IsChecked, "项目行默认不勾选");
        Check.True(session.StatusText == "项目扫描完成", "项目扫描状态文案");
        try { Directory.Delete(root, true); } catch { }
    }

    private static void TestCleanCancelKeepsCompleted()
    {
        var session = SessionWith(
            Item("取消缓存甲", 300),
            Item("取消缓存乙", 200),
            Item("取消缓存丙", 100));
        session.SelectAll(true);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.CleanerHook = (item, _, token) =>
        {
            if (item.Name == "取消缓存甲") return new CleanResult(10, 1, 0, 0, 0, 0);
            entered.TrySetResult();
            release.Task.Wait();
            token.ThrowIfCancellationRequested();
            return new CleanResult(10, 1, 0, 0, 0, 0);
        };

        var cleanTask = session.CleanAsync(CancellationToken.None);
        entered.Task.Wait(5000);
        session.Cancel();
        release.TrySetResult();
        var summary = cleanTask.GetAwaiter().GetResult();

        Check.True(summary != null && summary.Cancelled, "取消汇总带 Cancelled 标记");
        Check.True(session.IsCancelled, "会话标记已取消");
        Check.Equal(SessionPhase.Completed, session.Phase, "取消后进入 Completed");
        Check.Equal(ItemOutcome.Cleaned, session.Rows.Single(r => r.Name == "取消缓存甲").Outcome, "已完成行结果保留");
        var yi = session.Rows.Single(r => r.Name == "取消缓存乙");
        var bing = session.Rows.Single(r => r.Name == "取消缓存丙");
        Check.True(yi.IsPending && bing.IsPending, "未完成行回到待处理");
        Check.Equal("已中断", yi.OutcomeText, "中断行文案");

        // 再次清理只处理尚未成功的行
        release.TrySetResult(); // 保险，避免 hang
        int yiCalls = 0, bingCalls = 0, jiaCalls = 0;
        session.CleanerHook = (item, _, _) =>
        {
            switch (item.Name)
            {
                case "取消缓存甲": jiaCalls++; break;
                case "取消缓存乙": yiCalls++; break;
                default: bingCalls++; break;
            }
            return new CleanResult(5, 1, 0, 0, 0, 0);
        };
        var retry = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(retry != null && !retry.Cancelled, "重试清理正常完成");
        Check.Equal(0, jiaCalls, "已成功行不重复处理");
        Check.Equal(1, yiCalls, "中断行被重新处理");
        Check.Equal(1, bingCalls, "未处理行被处理");
        Check.True(session.IsCancelled == false, "新一轮操作复位取消标记");
    }

    private static void TestLockedRetry()
    {
        string lockFile = Path.Combine(_suiteTemp, "session-locked.dat");
        File.WriteAllBytes(lockFile, new byte[16]);
        var session = SessionWith(Item("占用缓存", 100));
        session.SelectAll(true);

        using var gate = File.Open(lockFile, FileMode.Open, FileAccess.Read, FileShare.None);
        IReadOnlyList<LockingProcessInfo>? seenLockers = null;
        IReadOnlyList<string>? seenPaths = null;
        session.ResolveLocksAsync = (lockers, paths) =>
        {
            seenLockers = lockers;
            seenPaths = paths;
            return Task.FromResult(UnlockDecision.SkipLocked);
        };
        session.CleanerHook = (_, _, _) => new CleanResult(0, 0, 1, 0, 0, 0) { LockedSamplePaths = [lockFile] };

        var summary = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(summary != null && summary.LockedCount == 1, "占用行计入汇总");
        Check.True(seenPaths != null && seenPaths.Single() == lockFile, "解锁回调收到占用路径");
        Check.True(seenLockers != null && seenLockers.Count > 0, "解锁回调收到占用进程");
        Check.Equal(ItemOutcome.Locked, session.Rows[0].Outcome, "跳过决定下占用行保持 Locked");

        // 关闭进程失败的场景不做（会试图结束自身进程）；占用行未成功，可再次清理
        session.CleanerHook = (_, _, _) => new CleanResult(20, 1, 0, 0, 0, 0);
        session.ResolveLocksAsync = null;
        var retry = session.CleanAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check.True(retry != null && retry.CleanedCount == 1, "占用行再次清理成功");
    }

    private static void TestSnapshotRoundTrip()
    {
        var session1 = SessionWith(
            Item("快照缓存甲", 100),
            Item("快照缓存乙", 200, RiskLevel.Warn),
            Item("快照 NeverAuto", 300, neverAuto: true),
            Item("快照只读", 400, readOnly: true));

        session1.SelectAll(true); // 勾选甲+乙（NeverAuto/只读除外）
        session1.SetChecked(session1.Rows.Single(r => r.Name == "快照缓存乙"), true);
        session1.PreviewMode = true;
        session1.SaveSelection();
        Check.True(AppSettings.HasCheckedSnapshot, "保存后有勾选快照");
        Check.True(AppSettings.CheckedNames.Contains("快照缓存乙"), "快照含注意行");
        Check.False(AppSettings.CheckedNames.Contains("快照 NeverAuto"), "快照不含 NeverAutoCheck 行");
        Check.True(AppSettings.PreviewMode, "快照保存预览模式");

        // 重建会话恢复
        var session2 = new CleanSession();
        session2.LoadRows([
            Item("快照缓存甲", 100),
            Item("快照缓存乙", 200, RiskLevel.Warn),
            Item("快照 NeverAuto", 300, neverAuto: true),
            Item("快照只读", 400, readOnly: true)
        ]);
        Check.True(session2.Rows.Single(r => r.Name == "快照缓存甲").IsChecked, "重建会话恢复勾选甲");
        Check.True(session2.Rows.Single(r => r.Name == "快照缓存乙").IsChecked, "重建会话恢复勾选乙");
        Check.False(session2.Rows.Single(r => r.Name == "快照 NeverAuto").IsChecked, "NeverAutoCheck 永不被快照恢复");
        Check.False(session2.Rows.Single(r => r.Name == "快照只读").IsChecked, "只读行不被快照恢复");
        Check.True(session2.PreviewMode, "重建会话恢复预览模式");

        session2.PreviewMode = false;
        AppSettings.Save(false, Array.Empty<string>());
    }

    private static void TestProjectScan()
    {
        // 主体在 TestPhaseTransitions 中覆盖；这里补一个取消路径
        var session = new CleanSession();
        string root = Directory.CreateDirectory(Path.Combine(_suiteTemp, "proj-cancel-root")).FullName;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        session.ScanProjectAsync(root, cts.Token).GetAwaiter().GetResult();
        Check.True(session.IsCancelled, "项目扫描取消被标记");
        Check.Equal(0, session.TotalCount, "取消后无行");
        try { Directory.Delete(root, true); } catch { }
    }

    private static void TestIncompleteSizeText()
    {
        var item = Item("不完整统计缓存", 1536);
        string pathKey = item.Path;
        CacheScanner.IncompleteSizes.TryAdd(pathKey, 0);
        try
        {
            var session = SessionWith(item);
            var row = session.Rows[0];
            Check.True(row.SizeIncomplete, "统计不完整标记");
            Check.Equal("≥1.5 KB", row.SizeText, "不完整尺寸带 ≥ 前缀");
            Check.True(row.OutcomeDetail.Contains("部分子目录无法读取"), "不完整统计的行说明");
        }
        finally
        {
            CacheScanner.IncompleteSizes.TryRemove(pathKey, out _);
        }
    }
}
