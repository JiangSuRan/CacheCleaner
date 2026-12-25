using System.Windows;
using System.Windows.Input;
using CacheCleaner.Infrastructure;

namespace CacheCleaner.Controls;

/// <summary>
/// 模态对话框基窗：套用 Window.Dialog 样式（原生标题栏 + 卡片圆角内页），
/// 居中于所有者，Esc 取消；标题栏深浅色跟随 ThemeManager（见 Infrastructure/WindowTheme.cs）。
/// 页面约定：内容用 DockPanel，底部放 Dialog.Footer 按钮区，主按钮 IsDefault、
/// 取消按钮 IsCancel，破坏性按钮在最右（简报决定）。
/// </summary>
public class DialogWindow : Window
{
    public DialogWindow()
    {
        SetResourceReference(StyleProperty, "Window.Dialog");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        PreviewKeyDown += OnPreviewKeyDown;
        SourceInitialized += (_, _) => WindowTheme.Attach(this);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Esc 关闭；若页面给了 IsCancel 按钮它自己也会处理，这里兜底
        if (e.Key == Key.Escape && DialogResult != true)
        {
            Close();
            e.Handled = true;
        }
    }
}
