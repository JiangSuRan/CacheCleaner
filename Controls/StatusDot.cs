using System.Windows;
using System.Windows.Controls;

namespace CacheCleaner.Controls;

/// <summary>
/// 8px 状态圆点，颜色由样式触发器按 Kind 切换（见 Themes/Controls/Badges.xaml）。
/// 只表达状态，不承载文字。
/// </summary>
public class StatusDot : Control
{
    static StatusDot()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusDot),
            new FrameworkPropertyMetadata(typeof(StatusDot)));
    }

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(BadgeKind), typeof(StatusDot),
            new FrameworkPropertyMetadata(BadgeKind.Neutral));

    public BadgeKind Kind
    {
        get => (BadgeKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}
