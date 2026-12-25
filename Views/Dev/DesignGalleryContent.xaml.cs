using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CacheCleaner.Controls;
using CacheCleaner.Infrastructure;

namespace CacheCleaner.Views.Dev;

/// <summary>
/// 设计系统画廊主体（UserControl）：色板 / 排版 / 控件全状态 / 合成样例 / 图标码表 / 对话框演示。
/// 离屏截图与人工核对用，不接引擎。放在 UserControl 而非 Window：见 XAML 顶部注释。
/// </summary>
public partial class DesignGalleryContent : UserControl
{
    /// <summary>基础色板键（与 Tokens.*.xaml 同步增删）。</summary>
    private static readonly string[] SwatchKeys =
    [
        "Brush.Accent", "Brush.AccentSoft", "Brush.Success", "Brush.SuccessSoft",
        "Brush.Warning", "Brush.WarningSoft", "Brush.Danger", "Brush.DangerSoft",
        "Brush.Info", "Brush.InfoSoft", "Brush.NeutralSoft", "Brush.Inverted",
        "Brush.Surface", "Brush.SurfaceAlt", "Brush.Track", "Brush.Skeleton",
        "Brush.TextPrimary", "Brush.TextSecondary", "Brush.TextTertiary", "Brush.TextDisabled"
    ];

    /// <summary>数据系列色（图表分类用）。</summary>
    private static readonly string[] DataKeys =
    [
        "Brush.DataBlue", "Brush.DataOrange", "Brush.DataPurple", "Brush.DataGreen", "Brush.DataPink",
        "Brush.DataCyan", "Brush.DataRed", "Brush.DataTeal", "Brush.DataBrown", "Brush.DataIndigo",
        "Brush.DataNeutral"
    ];

    private static readonly (string Name, string Glyph)[] IconTable =
    [
        ("scan", Icons.Scan), ("clean", Icons.Clean), ("folder", Icons.Folder), ("folder-open", Icons.FolderOpen),
        ("duplicates", Icons.Duplicates), ("growth", Icons.Growth), ("settings", Icons.Settings),
        ("search", Icons.Search), ("check", Icons.Check), ("warning", Icons.Warning), ("info", Icons.Info),
        ("error", Icons.Error), ("close", Icons.Close), ("cancel", Icons.Cancel), ("refresh", Icons.Refresh),
        ("shield", Icons.Shield), ("lock", Icons.Lock), ("chevron-right", Icons.ChevronRight),
        ("chevron-down", Icons.ChevronDown), ("recycle", Icons.Recycle), ("disk", Icons.Disk),
        ("play", Icons.Play), ("stop", Icons.Stop), ("copy", Icons.Copy), ("external", Icons.External)
    ];

    public DesignGalleryContent()
    {
        InitializeComponent();
        BuildSwatches();
        BuildTypeRows();
        BuildIconGrid();
        // 应用壳合成样例在构造完成后填入：避免在 BAML 解析期间嵌套 InitializeComponent
        ShellHost.Child = new AppShellSample();
    }

    private void BuildSwatches()
    {
        var caption = (Style)FindResource("TextBlock.Caption");
        foreach (var key in SwatchKeys)
            Swatches.Children.Add(SwatchChip(key, caption));
        foreach (var key in DataKeys)
            DataSwatches.Children.Add(SwatchChip(key, caption));
    }

    private static StackPanel SwatchChip(string key, Style caption)
    {
        var chip = new Border
        {
            Width = 108,
            Height = 40,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        chip.SetResourceReference(Border.BackgroundProperty, key);
        chip.SetResourceReference(Border.BorderBrushProperty, "Brush.BorderStrong");

        var name = new TextBlock { Text = key.Replace("Brush.", string.Empty), Style = caption, Margin = new Thickness(0, 4, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 10), Width = 108 };
        panel.Children.Add(chip);
        panel.Children.Add(name);
        return panel;
    }

    private void BuildTypeRows()
    {
        (string Label, Style Style, string Sample)[] rows =
        [
            ("Caption 12", (Style)FindResource("TextBlock.Caption"), "次级说明文字 12px"),
            ("CaptionStrong 12", (Style)FindResource("TextBlock.CaptionStrong"), "强调说明文字 12px"),
            ("Body 14", (Style)FindResource("TextBlock.Body"), "正文 14px，界面默认字号"),
            ("BodyMedium 14", (Style)FindResource("TextBlock.BodyMedium"), "按钮与导航文字 14px medium"),
            ("BodyStrong 14", (Style)FindResource("TextBlock.BodyStrong"), "行内强调 14px semibold"),
            ("BodySecondary 14", (Style)FindResource("TextBlock.BodySecondary"), "次级正文 14px"),
            ("BodyTertiary 14", (Style)FindResource("TextBlock.BodyTertiary"), "三级正文 14px"),
            ("BodyLarge 17", (Style)FindResource("TextBlock.BodyLarge"), "大号正文 17px"),
            ("Subtitle 17 Bold", (Style)FindResource("TextBlock.Subtitle"), "分组与卡片标题 17px"),
            ("Title 20 SB", (Style)FindResource("TextBlock.Title"), "页面标题 20px"),
            ("TitleLarge 24", (Style)FindResource("TextBlock.TitleLarge"), "大页面标题 24px"),
            ("Display 29", (Style)FindResource("TextBlock.Display"), "展示数字 29px"),
            ("KPI 35 SB", (Style)FindResource("TextBlock.Kpi"), "12.4"),
            ("Mono 12", (Style)FindResource("TextBlock.Mono"), "C:\\Users\\Admin\\AppData"),
        ];

        foreach (var (label, style, sample) in rows)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var caption = new TextBlock { Text = label, Style = (Style)FindResource("TextBlock.Caption"), VerticalAlignment = VerticalAlignment.Center };
            var demo = new TextBlock { Text = sample, Style = style, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(caption, 0);
            Grid.SetColumn(demo, 1);
            row.Children.Add(caption);
            row.Children.Add(demo);
            TypeRows.Children.Add(row);
        }
    }

    private void BuildIconGrid()
    {
        foreach (var (name, glyph) in IconTable)
        {
            var glyphText = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("FontFamily.Icon"),
                FontSize = 18,
                Foreground = (Brush)FindResource("Brush.TextPrimary"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var label = new TextBlock
            {
                Text = $"{name} {Convert.ToUInt16(glyph[0]):X4}",
                Style = (Style)FindResource("TextBlock.Caption"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var item = new StackPanel { Width = 96, Margin = new Thickness(0, 0, 8, 12) };
            item.Children.Add(glyphText);
            item.Children.Add(label);
            IconGrid.Children.Add(item);
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e) =>
        ThemeManager.SetMode(ThemeManager.IsDark ? AppTheme.Light : AppTheme.Dark);

    private void ShowToast_Click(object sender, RoutedEventArgs e) =>
        Toast.Show((FrameworkElement)sender, "已复制路径");

    private void ShowMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is { } menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void ShowDialog_Click(object sender, RoutedEventArgs e)
    {
        // 真实对话框演示：原生标题栏 + 卡片内页 + 脚注按钮区（Esc 取消）
        var dialog = new DialogWindow { Title = "确认清空回收站？", Owner = Window.GetWindow(this), Width = 480 };
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock { Text = "确认清空回收站？", Style = (Style)FindResource("TextBlock.Subtitle") };
        var message = new TextBlock
        {
            Text = "回收站共 4.1 GB，清空后无法恢复。此项不影响其它清理目标。",
            Style = (Style)FindResource("TextBlock.BodySecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var body = new Border { Style = (Style)FindResource("Dialog.Body"), Child = new StackPanel { Children = { title, message } } };
        Grid.SetRow(body, 0);

        var footer = new Border { Style = (Style)FindResource("Dialog.Footer") };
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var danger = new Button { Content = "清空回收站", Style = (Style)FindResource("Button.DangerOutline") };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(new Button { Content = "取消", Style = (Style)FindResource("Button.Secondary"), Margin = new Thickness(0, 0, 8, 0), IsCancel = true });
        actions.Children.Add(new Button { Content = "继续", Style = (Style)FindResource("Button.Primary"), IsDefault = true });
        Grid.SetColumn(danger, 0);
        Grid.SetColumn(actions, 1);
        footerGrid.Children.Add(danger);
        footerGrid.Children.Add(actions);
        footer.Child = footerGrid;
        Grid.SetRow(footer, 1);

        content.Children.Add(body);
        content.Children.Add(footer);
        dialog.Content = content;
        dialog.ShowDialog();
    }
}
