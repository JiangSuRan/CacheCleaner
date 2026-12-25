using System.Windows;
using CacheCleaner.Controls;
using CacheCleaner.Presentation.Dialogs;

namespace CacheCleaner.Views.Dialogs;

// Winapp2 规则导入的结果：成功写明条数与生效时机，失败保留原因与来源文件。
public partial class Winapp2ImportResultDialog : DialogBase
{
    public Winapp2ImportResultDialog(Winapp2ImportResult result, string sourcePath)
    {
        InitializeComponent();

        bool failed = result.Error is not null;
        Heading.Text = failed ? "规则没有导入" : "已导入 Winapp2 规则";
        Result.Kind = failed ? MessageKind.Error : MessageKind.Success;
        Result.Title = failed ? "导入失败" : $"已导入 {result.ImportedCount} 条规则";
        Result.Message = failed
            ? result.Error!
            : "规则文件已复制到配置目录，下次扫描起生效。";
        SourceText.Text = Breakable(sourcePath);
        Note.Text = failed
            ? "换一份完整的 Winapp2.ini 后再试。"
            : "导入的规则与内置规则走同一套保护路径过滤。";

        SetInitialFocus(OkButton);
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();
}
