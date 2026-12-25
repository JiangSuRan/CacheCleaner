using System.Windows;

namespace CacheCleaner.Presentation.Navigation;

/// <summary>左侧导航的五个页面。</summary>
public enum AppPage
{
    Clean,
    SpaceAnalysis,
    Duplicates,
    Growth,
    Settings
}

public sealed record PageMeta(AppPage Key, string Title);

/// <summary>标在页面视图类上，声明它负责哪个页面；外壳启动时据此发现页面，不直接引用页面类型。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AppPageAttribute(AppPage page) : Attribute
{
    public AppPage Page { get; } = page;
}

/// <summary>
/// 页面视图的约定：构造函数只接收 <see cref="AppServices"/>，<see cref="ViewModel"/> 是它的界面数据上下文。
/// 页面需要阻止离开（忙、未保存）时让 ViewModel 实现 <see cref="IPageGuard"/>。
/// </summary>
public interface IAppPage
{
    object ViewModel { get; }
    UIElement View { get; }
}

/// <summary>离开页面前的前置条件：忙时直接拦截；需要用户决定时异步确认。</summary>
public interface IPageGuard
{
    /// <summary>非空表示不允许离开，由外壳原样提示给用户。</summary>
    string? LeaveBlockedReason { get; }

    /// <summary>返回 false 表示留在本页（用户取消了离开）。</summary>
    Task<bool> ConfirmLeaveAsync();
}

public sealed class NavigationBlockedEventArgs(AppPage from, AppPage to, string? reason) : EventArgs
{
    public AppPage From { get; } = from;
    public AppPage To { get; } = to;

    /// <summary>为空表示用户自行取消，外壳不提示。</summary>
    public string? Reason { get; } = reason;
}

public interface INavigationService
{
    AppPage Current { get; }

    /// <summary>当前页的 ViewModel；页面尚未实现时为 null（外壳显示占位）。</summary>
    object? CurrentViewModel { get; }

    event EventHandler<AppPage>? Navigated;
    event EventHandler<NavigationBlockedEventArgs>? Blocked;

    Task<bool> NavigateAsync(AppPage page);
}

public sealed class NavigationService(AppPage start, Func<AppPage, object?> resolve) : INavigationService
{
    private int _navigating;

    public AppPage Current { get; private set; } = start;

    public object? CurrentViewModel { get; private set; }

    public event EventHandler<AppPage>? Navigated;
    public event EventHandler<NavigationBlockedEventArgs>? Blocked;

    public async Task<bool> NavigateAsync(AppPage page)
    {
        if (page == Current) return true;
        if (Interlocked.Exchange(ref _navigating, 1) == 1) return false;
        try
        {
            if (CurrentViewModel is IPageGuard guard)
            {
                if (guard.LeaveBlockedReason is { } blocked)
                {
                    Raise(blocked);
                    return false;
                }
                if (!await guard.ConfirmLeaveAsync())
                {
                    Raise(null);
                    return false;
                }
            }

            object? viewModel;
            try { viewModel = resolve(page); }
            catch (Exception ex)
            {
                Raise("页面无法打开：" + ex.Message);
                return false;
            }

            Current = page;
            CurrentViewModel = viewModel;
            Navigated?.Invoke(this, page);
            return true;
        }
        finally { _navigating = 0; }

        void Raise(string? reason) => Blocked?.Invoke(this, new NavigationBlockedEventArgs(Current, page, reason));
    }

    /// <summary>启动时打开起始页。目标就是当前页时也会创建页面，这样离开时的守卫从第一次就生效。</summary>
    public Task<bool> OpenAsync(AppPage page)
    {
        if (page != Current) return NavigateAsync(page);
        if (CurrentViewModel is not null) return Task.FromResult(true);
        if (Interlocked.Exchange(ref _navigating, 1) == 1) return Task.FromResult(false);
        try
        {
            try { CurrentViewModel = resolve(page); }
            catch (Exception ex)
            {
                Blocked?.Invoke(this, new NavigationBlockedEventArgs(Current, page, "页面无法打开：" + ex.Message));
                return Task.FromResult(false);
            }
            Navigated?.Invoke(this, page);
            return Task.FromResult(true);
        }
        finally { _navigating = 0; }
    }
}
