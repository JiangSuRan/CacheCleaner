using System.Windows;
using System.Windows.Controls;

namespace CacheCleaner.Controls;

public enum MessageKind
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// 内联消息条（横幅）：出现在它所说明的块内顶部，柔和底 + 同系 1px 边。
/// Title 一行结论，Message 一句说明；Content 可放「重试」「查看日志」等动作按钮。
/// 颜色与图标字形由样式触发器按 Kind 切换（见 Themes/Controls/Feedback.xaml）。
/// </summary>
public class InlineMessage : ContentControl
{
    static InlineMessage()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(InlineMessage),
            new FrameworkPropertyMetadata(typeof(InlineMessage)));
    }

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(MessageKind), typeof(InlineMessage),
            new FrameworkPropertyMetadata(MessageKind.Info));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(InlineMessage),
            new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(InlineMessage),
            new FrameworkPropertyMetadata(string.Empty));

    public MessageKind Kind
    {
        get => (MessageKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>短结论，如「扫描中断」。</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>补充说明，如「拒绝访问 C:\…」。</summary>
    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }
}
