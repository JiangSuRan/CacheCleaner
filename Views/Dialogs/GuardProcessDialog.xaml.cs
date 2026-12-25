using System.Windows;
using CacheCleaner.Presentation;

namespace CacheCleaner.Views.Dialogs;

// 清理前的守卫进程冲突：一个进程一行，写明它占用了哪些项目；关进程由清理会话执行。
public partial class GuardProcessDialog : DialogBase
{
    public GuardProcessDialog(IReadOnlyList<BlockedProcessInfo> blockers)
    {
        InitializeComponent();
        BodyScroller.MaxHeight = BodyMaxHeight;

        int itemCount = blockers.Sum(blocker => blocker.BlockedRows.Count);
        Summary.Text = $"{blockers.Count} 个程序正在运行，共 {itemCount} 个项目的清理会受影响。" +
            "可以跳过这些项目继续，或先关闭程序再清理。";
        GuardList.ItemsSource = blockers.Select(blocker => new GuardRow(
            blocker.ProcessName,
            SizeFormat.Adaptive(
                blocker.BlockedRows.Sum(row => row.SizeBytes),
                blocker.BlockedRows.Any(row => row.SizeIncomplete)),
            Describe(blocker.BlockedRows)));

        SetInitialFocus(SkipButton);
    }

    public UnlockDecision Decision { get; private set; } = UnlockDecision.Cancel;

    private static string Describe(IReadOnlyList<CleanItemRow> rows)
    {
        const int shown = 3;
        string names = string.Join("、", rows.Take(shown).Select(row => row.DisplayName));
        return "占用：" + names + (rows.Count > shown ? $" 等 {rows.Count} 项" : "");
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        Decision = UnlockDecision.SkipLocked;
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Decision = UnlockDecision.CloseProcesses;
        Close();
    }
}
