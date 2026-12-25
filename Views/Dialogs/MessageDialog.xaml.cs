using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Controls;
using CacheCleaner.Presentation.Dialogs;

namespace CacheCleaner.Views.Dialogs;

// 通用消息：只有「知道了」一个按钮。
public partial class MessageDialog : DialogBase
{
    public MessageDialog(string title, string message, ToastKind kind = ToastKind.Info)
    {
        InitializeComponent();
        BodyScroller.MaxHeight = BodyMaxHeight;

        Title = title;
        Heading.Text = title;
        MessageText.Text = message;
        Glyph.Text = kind switch
        {
            ToastKind.Success => Icons.Check,
            ToastKind.Warning => Icons.Warning,
            ToastKind.Error => Icons.Error,
            _ => Icons.Info
        };
        Glyph.SetResourceReference(TextBlock.ForegroundProperty, kind switch
        {
            ToastKind.Success => "Brush.Success",
            ToastKind.Warning => "Brush.Warning",
            ToastKind.Error => "Brush.Danger",
            _ => "Brush.Info"
        });

        SetInitialFocus(OkButton);
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();
}
