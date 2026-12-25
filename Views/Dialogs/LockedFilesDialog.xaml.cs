using System.Windows;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;

namespace CacheCleaner.Views.Dialogs;

// 清理中遇到被占用的文件：列出占用进程，由用户决定跳过还是关闭程序后重试；关进程由清理会话执行。
public partial class LockedFilesDialog : DialogBase
{
    private const int ListedPaths = 200;

    public LockedFilesDialog(IReadOnlyList<LockingProcessView> lockers, IReadOnlyList<string> lockedPaths)
    {
        InitializeComponent();
        BodyScroller.MaxHeight = BodyMaxHeight;

        Summary.Text = "有文件在清理时被占用，暂时无法删除。可以跳过这些文件继续，或关闭占用它们的程序后重试。";
        LockerList.ItemsSource = lockers.Select(locker => new LockerRow(
            string.IsNullOrWhiteSpace(locker.AppName) ? locker.ProcessName : locker.AppName,
            $"进程 {locker.ProcessName} · PID {locker.Pid}",
            locker.CanCloseSafely ? "可以关闭后重试" : "系统或关键进程，不会自动关闭",
            locker.CanCloseSafely));

        LockedHeading.Text = $"仍被占用的文件 · {lockedPaths.Count} 个";
        LockedList.ItemsSource = lockedPaths.Take(ListedPaths).ToList();
        LockedNote.Text = lockedPaths.Count > ListedPaths ? $"只列出前 {ListedPaths} 个。" : "";

        RetryButton.IsEnabled = lockers.Any(locker => locker.CanCloseSafely);
        SetInitialFocus(SkipButton);
    }

    public UnlockDecision Decision { get; private set; } = UnlockDecision.Cancel;

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        Decision = UnlockDecision.SkipLocked;
        Close();
    }

    private void OnRetry(object sender, RoutedEventArgs e)
    {
        Decision = UnlockDecision.CloseProcesses;
        Close();
    }
}
