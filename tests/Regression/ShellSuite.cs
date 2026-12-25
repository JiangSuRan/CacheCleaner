using CacheCleaner;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

/// <summary>
/// 外壳契约测试：--shell 运行。覆盖导航服务、页面发现、对话框接线与轻提示；
/// 不创建真实窗口，不弹窗，不触碰用户数据。
/// </summary>
internal sealed class ShellSuite : ITestSuite
{
    public string Key => "shell";

    public int Run(string[] args)
    {
        try
        {
            TestNavigation();
            TestBusyGuard();
            TestConfirmGuard();
            TestReentrantNavigation();
            TestPageCatalog();
            TestDialogBinding();
            TestToast();
            Console.WriteLine("SHELL_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private sealed class GuardViewModel(bool allowLeave, string? blockedReason) : IPageGuard
    {
        public int ConfirmCalls { get; private set; }

        public string? LeaveBlockedReason => blockedReason;

        public Task<bool> ConfirmLeaveAsync()
        {
            ConfirmCalls++;
            return Task.FromResult(allowLeave);
        }
    }

    private sealed class PendingGuard : IPageGuard
    {
        public TaskCompletionSource<bool> Source { get; } = new();

        public string? LeaveBlockedReason => null;

        public Task<bool> ConfirmLeaveAsync() => Source.Task;
    }

    private static void TestNavigation()
    {
        var created = new List<AppPage>();
        var nav = new NavigationService(AppPage.Clean, page => { created.Add(page); return new object(); });
        Check.Equal(AppPage.Clean, nav.Current, "起始页为清理");
        Check.True(nav.CurrentViewModel is null, "起始页 ViewModel 在首次解析前为空");

        List<AppPage> navigated = [];
        nav.Navigated += (_, page) => navigated.Add(page);

        Check.True(nav.NavigateAsync(AppPage.Clean).GetAwaiter().GetResult(), "导航到当前页直接成功");
        Check.Equal(0, created.Count, "导航到当前页不创建页面");

        Check.True(nav.NavigateAsync(AppPage.Settings).GetAwaiter().GetResult(), "导航到设置");
        Check.Equal(AppPage.Settings, nav.Current, "当前页更新");
        Check.True(nav.CurrentViewModel is not null, "设置页 ViewModel 已解析");
        Check.True(navigated.SequenceEqual([AppPage.Settings]), "发出一次导航事件");

        Check.True(nav.NavigateAsync(AppPage.Clean).GetAwaiter().GetResult(), "导航回清理");
        Check.Equal(2, created.Count, "每次导航解析一次页面");

        var failing = new NavigationService(AppPage.Clean, _ => throw new InvalidOperationException("页面构造失败"));
        string? reason = null;
        failing.Blocked += (_, e) => reason = e.Reason;
        Check.False(failing.NavigateAsync(AppPage.Growth).GetAwaiter().GetResult(), "页面构造失败时导航失败");
        Check.Equal(AppPage.Clean, failing.Current, "导航失败停留在原页");
        Check.True(reason is not null && reason.Contains("页面构造失败"), "拦截事件带失败原因");

        var missing = new NavigationService(AppPage.Clean, _ => null);
        Check.True(missing.NavigateAsync(AppPage.Duplicates).GetAwaiter().GetResult(), "页面尚未实现时仍可导航");
        Check.True(missing.CurrentViewModel is null, "未实现的页面 ViewModel 为空，由外壳显示占位");
    }

    /// <summary>起始页没有 ViewModel：先切到别的页，让解析器返回的守卫成为当前页的 ViewModel。</summary>
    private static NavigationService WithGuardOnCurrentPage(IPageGuard guard)
    {
        var service = new NavigationService(AppPage.Clean, _ => guard);
        service.NavigateAsync(AppPage.Settings).GetAwaiter().GetResult();
        return service;
    }

    private static void TestBusyGuard()
    {
        var guard = new GuardViewModel(allowLeave: true, blockedReason: "清理进行中");
        var service = WithGuardOnCurrentPage(guard);
        string? reason = null;
        int navigated = 0;
        service.Blocked += (_, e) => reason = e.Reason;
        service.Navigated += (_, _) => navigated++;

        Check.False(service.NavigateAsync(AppPage.Clean).GetAwaiter().GetResult(), "忙碌守卫拦截离开");
        Check.Equal("清理进行中", reason, "拦截原因原样透传");
        Check.Equal(0, guard.ConfirmCalls, "忙碌时不弹确认");
        Check.Equal(0, navigated, "被拦截时不发导航事件");
        Check.Equal(AppPage.Settings, service.Current, "仍停留在原页");
    }

    private static void TestConfirmGuard()
    {
        var rejecting = new GuardViewModel(allowLeave: false, blockedReason: null);
        var service = WithGuardOnCurrentPage(rejecting);
        string? reason = "未触发";
        int blockedCount = 0;
        service.Blocked += (_, e) => { reason = e.Reason; blockedCount++; };

        Check.False(service.NavigateAsync(AppPage.Duplicates).GetAwaiter().GetResult(), "用户取消离开时导航失败");
        Check.Equal(1, rejecting.ConfirmCalls, "非忙碌时先征求确认");
        Check.Equal(1, blockedCount, "发出一次拦截事件");
        Check.True(reason is null, "用户自行取消时原因为空，外壳不提示");
        Check.Equal(AppPage.Settings, service.Current, "停留在原页");

        var accepting = new GuardViewModel(allowLeave: true, blockedReason: null);
        var okService = WithGuardOnCurrentPage(accepting);
        Check.True(okService.NavigateAsync(AppPage.Duplicates).GetAwaiter().GetResult(), "确认通过后完成导航");
        Check.Equal(1, accepting.ConfirmCalls, "只确认一次");
        Check.Equal(AppPage.Duplicates, okService.Current, "确认通过后切到目标页");
    }

    private static void TestReentrantNavigation()
    {
        var pending = new PendingGuard();
        var service = WithGuardOnCurrentPage(pending);

        var navigating = service.NavigateAsync(AppPage.Clean);
        Check.False(service.NavigateAsync(AppPage.Growth).GetAwaiter().GetResult(), "确认进行中时忽略第二次导航");
        Check.Equal(AppPage.Settings, service.Current, "确认未完成前不切页");

        pending.Source.SetResult(true);
        Check.True(navigating.GetAwaiter().GetResult(), "确认通过后完成导航");
        Check.Equal(AppPage.Clean, service.Current, "切到目标页");
    }

    private static void TestPageCatalog()
    {
        Check.Equal(5, PageCatalog.All.Count, "五个导航项");
        Check.Equal("清理", PageCatalog.Meta(AppPage.Clean).Title, "清理页标题");
        Check.Equal("设置", PageCatalog.Meta(AppPage.Settings).Title, "设置页标题");
        Check.True(PageCatalog.All.Select(m => m.Key).Distinct().Count() == 5, "导航项键唯一");

        var pages = PageCatalog.FindPages(typeof(PageCatalog).Assembly);
        Check.True(pages.Count <= 5, "发现的页面数不超过五个");
        Check.True(pages.Values.All(t => typeof(IAppPage).IsAssignableFrom(t)), "发现的类型都实现 IAppPage");

        var dialogs = PageCatalog.CreateDialogService(typeof(PageCatalog).Assembly);
        Check.True(dialogs is not null, "总能拿到对话框服务");
    }

    private static void TestDialogBinding()
    {
        var session = new CleanSession();
        SessionDialogs.Attach(session, new NullDialogService());

        var row = new CleanItemRow(new CacheItem { Name = "甲", Path = @"C:\a", SizeBytes = 10, Exists = true });
        var confirm = session.ConfirmAsync;
        var blockers = session.ResolveBlockersAsync;
        var locks = session.ResolveLocksAsync;
        Check.True(confirm is not null && blockers is not null && locks is not null, "三个交互回调都已接线");
        Check.True(confirm!([row]).GetAwaiter().GetResult(), "确认回调：空实现返回 true");
        Check.Equal(UnlockDecision.SkipLocked, blockers!([]).GetAwaiter().GetResult(), "守卫冲突回调已接线");
        Check.Equal(UnlockDecision.SkipLocked, locks!([], []).GetAwaiter().GetResult(), "占用解锁回调已接线");
    }

    private static void TestToast()
    {
        var toast = new ToastService();
        List<ToastMessage> shown = [];
        toast.Shown += (_, message) => shown.Add(message);
        toast.Show("已加入排除白名单");
        toast.Show("清理完成", ToastKind.Success);
        Check.Equal(2, shown.Count, "提示事件逐条发出");
        Check.Equal("已加入排除白名单", shown[0].Text, "提示文本原样透传");
        Check.Equal(ToastKind.Info, shown[0].Kind, "默认级别为信息");
        Check.Equal(ToastKind.Success, shown[1].Kind, "提示级别原样透传");
    }
}
