using System.Windows;
using System.Windows.Controls;

namespace CacheCleaner.Controls;

/// <summary>
/// 空状态：图标井（可选）+ 标题 + 一句说明 + 动作区（Content，通常放主按钮）。
/// 唯一允许插画的位置（简报决定），插画放 Content 之前由页面自行组合；
/// 数据区不得使用本控件之外的花纹。
/// </summary>
public class EmptyState : ContentControl
{
    static EmptyState()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState),
            new FrameworkPropertyMetadata(typeof(EmptyState)));
    }

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(string), typeof(EmptyState),
            new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(EmptyState),
            new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(EmptyState),
            new FrameworkPropertyMetadata(string.Empty));

    /// <summary>字形码（Controls/Icons.cs），留空则不显示图标井。</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }
}
