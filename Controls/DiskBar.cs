using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace CacheCleaner.Controls;

/// <summary>
/// 盘面去向条：一根 12px 高、两端圆角的条，按比例分三段——
/// 已用·保留（Brush.DiskUsed）→ 可回收（Brush.Accent）→ 空闲（Brush.Track），
/// 段间 2px。数值变化时按 Duration.Normal 平滑过渡。
/// 图例用 <see cref="DiskLegend"/>；段上的悬停提示由控件自动设置。
/// </summary>
[TemplatePart(Name = PartUsed, Type = typeof(Rectangle))]
[TemplatePart(Name = PartReclaim, Type = typeof(Rectangle))]
[TemplatePart(Name = PartFree, Type = typeof(Rectangle))]
public class DiskBar : Control
{
    private const string PartUsed = "PART_Used";
    private const string PartReclaim = "PART_Reclaim";
    private const string PartFree = "PART_Free";
    private const double Gap = 2;

    private Rectangle? _used;
    private Rectangle? _reclaim;
    private Rectangle? _free;
    private bool _loaded;

    static DiskBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DiskBar),
            new FrameworkPropertyMetadata(typeof(DiskBar)));
    }

    public static readonly DependencyProperty TotalProperty =
        DependencyProperty.Register(nameof(Total), typeof(double), typeof(DiskBar),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    public static readonly DependencyProperty UsedProperty =
        DependencyProperty.Register(nameof(Used), typeof(double), typeof(DiskBar),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    public static readonly DependencyProperty ReclaimableProperty =
        DependencyProperty.Register(nameof(Reclaimable), typeof(double), typeof(DiskBar),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    /// <summary>盘总容量（字节）。</summary>
    public double Total
    {
        get => (double)GetValue(TotalProperty);
        set => SetValue(TotalProperty, value);
    }

    /// <summary>已用·保留（字节）= 总容量 − 空闲 − 可回收，页面上自行保证非负。</summary>
    public double Used
    {
        get => (double)GetValue(UsedProperty);
        set => SetValue(UsedProperty, value);
    }

    /// <summary>当前已勾选可回收量（字节）。</summary>
    public double Reclaimable
    {
        get => (double)GetValue(ReclaimableProperty);
        set => SetValue(ReclaimableProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _used = GetTemplateChild(PartUsed) as Rectangle;
        _reclaim = GetTemplateChild(PartReclaim) as Rectangle;
        _free = GetTemplateChild(PartFree) as Rectangle;
        UpdateTooltips();
        // 初次布局直接落位，不播动画
        UpdateWidths(animate: false);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_loaded) UpdateWidths(animate: true);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (DiskBar)d;
        bar.UpdateTooltips();
        if (bar._loaded) bar.UpdateWidths(animate: true);
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += (_, _) => { _loaded = true; UpdateWidths(animate: false); };
    }

    private void UpdateWidths(bool animate)
    {
        double width = ActualWidth;
        if (_used is null || _reclaim is null || _free is null || width <= Gap * 2) return;

        double usable = Math.Max(width - Gap * 2, 0);
        double total = Math.Max(Total, 0);
        double used = Math.Clamp(Used, 0, total);
        double reclaim = Math.Clamp(Reclaimable, 0, total - used);
        double free = total - used - reclaim;

        double usedWidth = total > 0 ? usable * used / total : 0;
        double reclaimWidth = total > 0 ? usable * reclaim / total : 0;
        // 空闲段吃掉剩余宽度，避免百分比舍入留下 1px 缝
        double freeWidth = Math.Max(usable - usedWidth - reclaimWidth, 0);

        ApplyWidth(_used, usedWidth, animate);
        ApplyWidth(_reclaim, reclaimWidth, animate);
        ApplyWidth(_free, freeWidth, animate);
    }

    private static void ApplyWidth(Rectangle rect, double target, bool animate)
    {
        if (!animate || !rect.IsLoaded)
        {
            rect.Width = target;
            return;
        }
        var animation = new DoubleAnimation(target, DurationHelper) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        rect.BeginAnimation(WidthProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static readonly Duration DurationHelper = new(TimeSpan.FromMilliseconds(300));

    private void UpdateTooltips()
    {
        if (_used is null || _reclaim is null || _free is null) return;
        _used.ToolTip = $"已用·保留 {Formatting.FormatBytes(Used)}";
        _reclaim.ToolTip = $"可回收 {Formatting.FormatBytes(Reclaimable)}";
        double free = Math.Max(Total - Used - Reclaimable, 0);
        _free.ToolTip = $"空闲 {Formatting.FormatBytes(free)}";
    }
}

/// <summary>
/// 去向条图例：三组「色块 + 名称 + 数值」，数值随依赖属性自动刷新。
/// </summary>
public class DiskLegend : Control
{
    private TextBlock? _usedValue;
    private TextBlock? _reclaimValue;
    private TextBlock? _freeValue;

    static DiskLegend()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DiskLegend),
            new FrameworkPropertyMetadata(typeof(DiskLegend)));
    }

    public static readonly DependencyProperty TotalProperty =
        DependencyProperty.Register(nameof(Total), typeof(double), typeof(DiskLegend),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    public static readonly DependencyProperty UsedProperty =
        DependencyProperty.Register(nameof(Used), typeof(double), typeof(DiskLegend),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    public static readonly DependencyProperty ReclaimableProperty =
        DependencyProperty.Register(nameof(Reclaimable), typeof(double), typeof(DiskLegend),
            new FrameworkPropertyMetadata(0.0, OnValuesChanged));

    public double Total { get => (double)GetValue(TotalProperty); set => SetValue(TotalProperty, value); }
    public double Used { get => (double)GetValue(UsedProperty); set => SetValue(UsedProperty, value); }
    public double Reclaimable { get => (double)GetValue(ReclaimableProperty); set => SetValue(ReclaimableProperty, value); }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _usedValue = GetTemplateChild("PART_UsedValue") as TextBlock;
        _reclaimValue = GetTemplateChild("PART_ReclaimValue") as TextBlock;
        _freeValue = GetTemplateChild("PART_FreeValue") as TextBlock;
        Refresh();
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((DiskLegend)d).Refresh();

    private void Refresh()
    {
        if (_usedValue is null || _reclaimValue is null || _freeValue is null) return;
        _usedValue.Text = Formatting.FormatBytes(Used);
        _reclaimValue.Text = Formatting.FormatBytes(Reclaimable);
        _freeValue.Text = Formatting.FormatBytes(Math.Max(Total - Used - Reclaimable, 0));
    }
}

/// <summary>
/// 字节数格式化：有效数字 ≤3 位、自适应单位（1.5 GB / 128 MB / 512 B / 0 B）。
/// </summary>
public static class Formatting
{
    public static string FormatBytes(double bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{(long)bytes} B";
        if (bytes < 1024 * 1024)
            return $"{Trim(bytes / 1024, bytes < 10 * 1024 ? 1 : 0)} KB";
        if (bytes < 1024 * 1024 * 1024)
            return $"{Trim(bytes / (1024 * 1024), bytes < 10 * 1024 * 1024 ? 1 : 0)} MB";
        return $"{Trim(bytes / (1024 * 1024 * 1024), 1)} GB";
    }

    private static string Trim(double value, int digits)
    {
        var rounded = Math.Round(value, digits);
        return digits == 0
            ? Math.Round(rounded, 0).ToString("0")
            : rounded.ToString("0.#");
    }
}
