using System.Windows;
using CacheCleaner.Presentation.Dialogs;

namespace CacheCleaner.Views.Dialogs;

// 离开有未保存更改的设置页之前的选择；「不保存」会丢掉更改，所以回车默认落在「取消」上。
public partial class UnsavedSettingsDialog : DialogBase
{
    public UnsavedSettingsDialog()
    {
        InitializeComponent();
        SetInitialFocus(CancelButton);
    }

    public UnsavedChoice Choice { get; private set; } = UnsavedChoice.Cancel;

    private void OnDiscard(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChoice.Discard;
        Close();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChoice.Save;
        Close();
    }
}
