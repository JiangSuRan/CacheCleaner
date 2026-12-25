using System.Windows;

namespace CacheCleaner.Views.Dialogs;

// 把一个位置加入永久排除前的确认；确认后由对话框服务写入设置。
public partial class ExcludePathDialog : DialogBase
{
    public ExcludePathDialog(string path, string itemName)
    {
        InitializeComponent();

        ExcludedPath = path;
        Summary.Text = string.IsNullOrWhiteSpace(itemName)
            ? "这个位置会被排除，不再出现在扫描结果里："
            : $"「{itemName}」会被排除，不再出现在扫描结果里：";
        PathText.Text = Breakable(path);

        SetInitialFocus(ConfirmButton);
    }

    public string ExcludedPath { get; }

    public bool Confirmed { get; private set; }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }
}
