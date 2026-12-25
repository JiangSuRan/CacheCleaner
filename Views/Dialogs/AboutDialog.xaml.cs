using System.Windows;
using CacheCleaner.Presentation;

namespace CacheCleaner.Views.Dialogs;

// 关于：产品名、版本、规则规模。不放个人信息与仓库地址。
public partial class AboutDialog : DialogBase
{
    public AboutDialog()
    {
        InitializeComponent();

        VersionText.Text = "版本 " + (typeof(AboutDialog).Assembly.GetName().Version?.ToString(3) ?? "未知");
        RuleCountText.Text = $"{CleaningRules.All.Count} 条";
        Winapp2Text.Text = !AppSettings.EnableWinapp2
            ? "已关闭"
            : Winapp2Importer.FindActiveFile() is null ? "未导入" : "已导入";

        SetInitialFocus(OkButton);
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();
}
