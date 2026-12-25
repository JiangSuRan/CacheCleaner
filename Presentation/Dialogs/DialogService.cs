using System.IO;
using System.Windows;
using CacheCleaner.Views.Dialogs;
using Microsoft.Win32;

namespace CacheCleaner.Presentation.Dialogs;

// 对话框的唯一实现：全部在界面线程上模态显示；解析与拷贝规则文件这类磁盘工作放后台线程。
// 关进程不在这里做，由清理会话按用户的选择执行。
public sealed class DialogService : IDialogService, IOwnedDialogService
{
    public Window? Owner { get; set; }

    public Task<bool> ConfirmCleanAsync(IReadOnlyList<CleanItemRow> rows, bool isPreview)
    {
        var dialog = new ConfirmCleanDialog(rows, isPreview);
        Show(dialog);
        return Task.FromResult(dialog.Confirmed);
    }

    public Task<UnlockDecision> ResolveBlockersAsync(IReadOnlyList<BlockedProcessInfo> blockers)
    {
        var dialog = new GuardProcessDialog(blockers);
        Show(dialog);
        return Task.FromResult(dialog.Decision);
    }

    public Task<UnlockDecision> ResolveLocksAsync(IReadOnlyList<LockingProcessView> lockers, IReadOnlyList<string> lockedPaths)
    {
        var dialog = new LockedFilesDialog(lockers, lockedPaths);
        Show(dialog);
        return Task.FromResult(dialog.Decision);
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "确定", ToastKind kind = ToastKind.Info)
    {
        var dialog = new ConfirmDialog(title, message, confirmLabel, kind);
        Show(dialog);
        return Task.FromResult(dialog.Confirmed);
    }

    public Task<bool> ConfirmExcludeAsync(string path, string itemName)
    {
        var dialog = new ExcludePathDialog(path, itemName);
        Show(dialog);
        if (dialog.Confirmed) AppSettings.AddExclusion(dialog.ExcludedPath);
        return Task.FromResult(dialog.Confirmed);
    }

    public Task<UnsavedChoice> ConfirmUnsavedSettingsAsync()
    {
        var dialog = new UnsavedSettingsDialog();
        Show(dialog);
        return Task.FromResult(dialog.Choice);
    }

    public Task InformAsync(string title, string message, ToastKind kind = ToastKind.Info)
    {
        Show(new MessageDialog(title, message, kind));
        return Task.CompletedTask;
    }

    public async Task<Winapp2ImportResult> ImportWinapp2Async()
    {
        var picker = new OpenFileDialog
        {
            Title = "选择 Winapp2.ini 规则文件",
            Filter = "规则文件 (ini, txt)|*.ini;*.txt|所有文件|*.*",
            CheckFileExists = true
        };
        if (picker.ShowDialog(Owner ?? Application.Current?.MainWindow) != true)
            return new Winapp2ImportResult(true, 0, null);

        string sourcePath = picker.FileName;
        Winapp2ImportResult result = await Task.Run(() => ImportFile(sourcePath));
        Show(new Winapp2ImportResultDialog(result, sourcePath));
        return result;
    }

    public Task<string?> PickFolderAsync(string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        bool? picked = picker.ShowDialog(Owner ?? Application.Current?.MainWindow);
        return Task.FromResult(picked == true ? picker.FolderName : null);
    }

    public void ShowAbout() => Show(new AboutDialog());

    private void Show(Window dialog)
    {
        var owner = Owner ?? Application.Current?.MainWindow;
        if (owner is { IsLoaded: true }) dialog.Owner = owner;
        dialog.ShowDialog();
    }

    // 选文件之后的导入：先校验再拷贝，失败原因归成几句用户能看懂的话。
    internal static Winapp2ImportResult ImportFile(string sourcePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(sourcePath);
            if (string.Equals(fullPath, Winapp2Importer.UserWinapp2Path, StringComparison.OrdinalIgnoreCase))
                return new Winapp2ImportResult(false, 0, "这个文件已经是当前使用的规则文件，不需要再次导入。");
            if (Winapp2Importer.ParseFile(fullPath).Count == 0)
                return new Winapp2ImportResult(false, 0, "文件里没有解析出任何规则条目，请确认它是完整的 Winapp2.ini。");

            int count = Winapp2Importer.ImportFromFile(fullPath);
            AppSettings.EnableWinapp2 = true;
            AppSettings.Persist();
            return new Winapp2ImportResult(false, count, null);
        }
        catch (Exception ex)
        {
            return new Winapp2ImportResult(false, 0, Describe(ex));
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        FileNotFoundException => ex.Message,
        UnauthorizedAccessException => "没有权限读取这个文件，或没有权限写入配置目录。",
        IOException => "无法读取这个文件，或无法写入配置目录。可以先把文件复制到普通文件夹再试。",
        _ => "导入失败：" + ex.Message
    };
}
