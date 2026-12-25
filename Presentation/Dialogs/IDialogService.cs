using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Presentation.Dialogs;

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record ToastMessage(string Text, ToastKind Kind, DateTime At);

/// <summary>应用内轻提示：只发事件，由主窗口的提示条渲染。</summary>
public interface IToastService
{
    event EventHandler<ToastMessage>? Shown;
    void Show(string message, ToastKind kind = ToastKind.Info);
}

public sealed class ToastService : IToastService
{
    public event EventHandler<ToastMessage>? Shown;

    public void Show(string message, ToastKind kind = ToastKind.Info) =>
        Shown?.Invoke(this, new ToastMessage(message, kind, DateTime.Now));
}

public enum UnsavedChoice
{
    Save,
    Discard,
    Cancel
}

/// <summary>占用文件的可关闭进程（界面用，不暴露引擎内部类型）。</summary>
public sealed record LockingProcessView(int Pid, string ProcessName, string AppName, bool CanCloseSafely);

public sealed record Winapp2ImportResult(bool Cancelled, int ImportedCount, string? Error);

/// <summary>
/// 应用内对话框的唯一入口。页面与视图模型不直接 new 窗口，全部经由此服务，
/// 测试与设计画廊用 <see cref="NullDialogService"/> 替换。实现方只提供无参构造，所有者窗口由外壳设置。
/// </summary>
public interface IDialogService
{
    /// <summary>清理前确认（选中项含注意/高风险时必经）。</summary>
    Task<bool> ConfirmCleanAsync(IReadOnlyList<CleanItemRow> rows, bool isPreview);

    /// <summary>清理前的守卫进程冲突。</summary>
    Task<UnlockDecision> ResolveBlockersAsync(IReadOnlyList<BlockedProcessInfo> blockers);

    /// <summary>清理后出现被占用文件：列出占用进程，由用户决定关闭进程重试还是跳过。</summary>
    Task<UnlockDecision> ResolveLocksAsync(IReadOnlyList<LockingProcessView> lockers, IReadOnlyList<string> lockedPaths);

    /// <summary>通用确认框：危险操作（如切换到永久删除）的二次确认。</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "确定", ToastKind kind = ToastKind.Info);

    /// <summary>把一个路径加入永久排除。</summary>
    Task<bool> ConfirmExcludeAsync(string path, string itemName);

    Task<UnsavedChoice> ConfirmUnsavedSettingsAsync();

    Task InformAsync(string title, string message, ToastKind kind = ToastKind.Info);

    /// <summary>选文件 → 导入 Winapp2.ini → 显示结果；用户取消选择时 <see cref="Winapp2ImportResult.Cancelled"/> 为 true。</summary>
    Task<Winapp2ImportResult> ImportWinapp2Async();

    Task<string?> PickFolderAsync(string title);

    void ShowAbout();
}

/// <summary>对话框服务需要所有者窗口时实现它；外壳创建主窗口后赋值，服务自己不要引用具体窗口类型。</summary>
public interface IOwnedDialogService
{
    System.Windows.Window? Owner { get; set; }
}

/// <summary>没有任何对话框实现时的替身：不弹窗、全部走安全默认。</summary>
public sealed class NullDialogService : IDialogService
{
    public Task<bool> ConfirmCleanAsync(IReadOnlyList<CleanItemRow> rows, bool isPreview) => Task.FromResult(true);
    public Task<UnlockDecision> ResolveBlockersAsync(IReadOnlyList<BlockedProcessInfo> blockers) => Task.FromResult(UnlockDecision.SkipLocked);
    public Task<UnlockDecision> ResolveLocksAsync(IReadOnlyList<LockingProcessView> lockers, IReadOnlyList<string> lockedPaths) => Task.FromResult(UnlockDecision.SkipLocked);
    public Task<bool> ConfirmExcludeAsync(string path, string itemName) => Task.FromResult(false);
    public Task<UnsavedChoice> ConfirmUnsavedSettingsAsync() => Task.FromResult(UnsavedChoice.Cancel);
    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "确定", ToastKind kind = ToastKind.Info) => Task.FromResult(false);
    public Task InformAsync(string title, string message, ToastKind kind = ToastKind.Info) => Task.CompletedTask;
    public Task<Winapp2ImportResult> ImportWinapp2Async() => Task.FromResult(new Winapp2ImportResult(true, 0, null));
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public void ShowAbout() { }
}

public static class SessionDialogs
{
    /// <summary>把清理会话的三个交互回调接到对话框服务上；外壳启动时调用一次。</summary>
    public static void Attach(CleanSession session, IDialogService dialogs)
    {
        session.ConfirmAsync = rows => dialogs.ConfirmCleanAsync(rows, session.PreviewMode);
        session.ResolveBlockersAsync = dialogs.ResolveBlockersAsync;
        session.ResolveLocksAsync = (lockers, lockedPaths) => dialogs.ResolveLocksAsync(
            lockers.Select(l => new LockingProcessView(l.Pid, l.ProcessName, l.AppName, l.CanCloseSafely)).ToList(),
            lockedPaths);
    }
}
