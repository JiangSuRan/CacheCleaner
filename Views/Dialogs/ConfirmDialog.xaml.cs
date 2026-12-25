using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Controls;
using CacheCleaner.Presentation.Dialogs;

namespace CacheCleaner.Views.Dialogs;

// 通用确认：警告与错误口径按破坏性操作处理（描边按钮放最右，回车落在取消上）。
public partial class ConfirmDialog : DialogBase
{
    public ConfirmDialog(string title, string message, string confirmLabel = "确定", ToastKind kind = ToastKind.Info)
    {
        InitializeComponent();
        BodyScroller.MaxHeight = BodyMaxHeight;

        bool destructive = kind is ToastKind.Warning or ToastKind.Error;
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

        ConfirmButton.Content = confirmLabel;
        ConfirmButton.SetResourceReference(StyleProperty, destructive ? "Button.DangerOutline" : "Button.Primary");
        CancelButton.IsDefault = destructive;
        ConfirmButton.IsDefault = !destructive;
        SetInitialFocus(destructive ? CancelButton : ConfirmButton);
    }

    public bool Confirmed { get; private set; }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }
}
