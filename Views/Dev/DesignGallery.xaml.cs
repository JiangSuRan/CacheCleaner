using System;
using System.Windows;
using System.Windows.Controls;

namespace CacheCleaner.Views.Dev;

/// <summary>
/// 设计系统画廊窗口壳。主体内容在 <see cref="DesignGalleryContent"/>，
/// 于构造期以代码填入（不要在窗口 XAML 里嵌它：见 XAML 顶部注释）。
/// App 启动时会直接 new 并 Show 本窗口（App.xaml.cs 骨架行为），样式走运行期解析。
/// </summary>
public partial class DesignGallery : Window
{
    public DesignGallery()
    {
        // Window 根 BAML 解析期对 App 合并字典键的 StaticResource 兜底不可靠，
        // 这里改用运行期套用基础样式（同 DialogWindow 的做法）
        SetResourceReference(StyleProperty, "Window.Base");
        InitializeComponent();

        // 主体内容用 try/catch 兜底：万一加载失败，退化成占位说明而不是让窗口崩掉。
        // 这只是最后一道保险：--theme 套件断言这里加载的是主体，截图夹具拍到的也是真正的画廊
        try
        {
            Content = new DesignGalleryContent();
        }
        catch (Exception ex)
        {
            Content = BuildFallback(ex);
        }
    }

    /// <summary>代码构建的降级内容：不依赖任何 BAML 延迟资源引用。</summary>
    private UIElement BuildFallback(Exception? ex)
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        var title = new TextBlock { Text = "设计系统画廊" };
        title.SetResourceReference(FrameworkElement.StyleProperty, "TextBlock.Title");
        var msg = new TextBlock
        {
            Text = "内容加载失败（延迟资源重解析异常）。令牌与样式本身可用，见 ds-* 截图。"
                   + (ex is null ? "" : "\n" + ex.Message)
        };
        msg.SetResourceReference(FrameworkElement.StyleProperty, "TextBlock.BodySecondary");
        msg.SetResourceReference(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        panel.Children.Add(title);
        panel.Children.Add(msg);
        return panel;
    }
}
