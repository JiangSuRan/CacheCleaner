using System.Windows;
using System.Windows.Controls;

namespace CacheCleaner.Controls;

public enum BadgeKind
{
    Neutral,
    Success,
    Warning,
    Danger,
    Info
}

/// <summary>
/// 徽章药丸：20px 高、全圆角、12px 中等字重文字。
/// 颜色由样式触发器按 Kind 切换（柔和底 + 同系深字，见 Themes/Controls/Badges.xaml）。
/// </summary>
public class Badge : ContentControl
{
    static Badge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Badge),
            new FrameworkPropertyMetadata(typeof(Badge)));
    }

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(BadgeKind), typeof(Badge),
            new FrameworkPropertyMetadata(BadgeKind.Neutral));

    /// <summary>色系：中性 / 成功 / 注意 / 危险 / 信息。</summary>
    public BadgeKind Kind
    {
        get => (BadgeKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}
