using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Controls;
using CacheCleaner.Presentation;

namespace CacheCleaner.Views.Dialogs;

internal sealed record DialogItemRow(string Name, string SizeText, string PathText);

// 高风险项：名称、体积、路径，外加一句「清理后会怎样」。
internal sealed record RiskItem(string Name, string SizeText, string PathText, string ConsequenceLabel, string Consequence);

internal sealed record CategorySubtotal(string Category, int Count, long Bytes, bool Incomplete)
{
    public string CountText => $"{Count} 项";
    public string SizeText => SizeFormat.Adaptive(Bytes, Incomplete);
}

internal sealed record GuardRow(string ProcessName, string SizeText, string Detail);

internal sealed record LockerRow(string AppName, string ProcessText, string StatusText, bool CanClose);

// 对话框公共底座：宽度固定、高度随内容；结果经各自的只读属性带回，Esc 与标题栏关闭等同于取消。
public abstract class DialogBase : DialogWindow
{
    private FrameworkElement? _initialFocus;

    protected DialogBase()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(
                $"/{typeof(DialogBase).Assembly.GetName().Name};component/Views/Dialogs/DialogResources.xaml",
                UriKind.Relative)
        });
        ContentRendered += (_, _) => _initialFocus?.Focus();
    }

    // 按钮区（各对话框的 XAML 里都叫 FooterPanel）。
    internal Panel Footer => (Panel)FindName("FooterPanel");

    // 打开后的键盘焦点决定回车触发哪个按钮，所以只能给非破坏性按钮。
    protected void SetInitialFocus(FrameworkElement element) => _initialFocus = element;

    // 正文滚动区的高度上限：窗口高度随内容增长，WPF 不会自己限制在屏幕内。
    protected static double BodyMaxHeight => Math.Max(240, SystemParameters.WorkArea.Height - 160);

    // WPF 不在反斜杠处折行：其后插入零宽空格，长路径才不会撑出边界。
    internal static string Breakable(string path) => path.Replace("\\", "\\\u200B", StringComparison.Ordinal);

    protected void OnCancel(object sender, RoutedEventArgs e) => Close();
}
