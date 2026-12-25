using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CacheCleaner.Controls;
using CacheCleaner.Views.Dev;
// 类型别名：WPF 的 Controls 与 Controls.Primitives 等命名空间有同名类型，这里只引入用到的
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using FontFamily = System.Windows.Media.FontFamily;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

/// <summary>
/// 设计系统离屏截图：应用壳合成、清理页样例与控件分组特写。
/// 与 Shots.cs 中的全量画廊（gallery）互补，用于逐主题核对细节。
/// </summary>
internal sealed class DesignSystemShots : IShotProvider
{
    public IEnumerable<ShotRunner.ShotSpec> GetShots()
    {
        yield return new("ds-shell", 1280, 800, () => new AppShellSample());
        yield return new("ds-shell-1024", 1024, 680, () => new AppShellSample());
        yield return new("ds-cleanpage", 1024, 680, () => new CleanPageSample());
        yield return new("ds-buttons", 780, 320, BuildButtons);
        yield return new("ds-inputs", 780, 420, BuildInputs);
        yield return new("ds-feedback", 920, 460, BuildFeedback);
        yield return new("ds-list", 880, 360, BuildList);
        yield return new("ds-empty", 560, 460, BuildEmpty);
        yield return new("ds-icons", 920, 340, BuildIcons);
    }

    // 说明：ThemeManager 换过 Tokens 字典后，部分延迟样式条目（如同字典内 BasedOn 链
    // 靠后的 Button.Small/Large.Secondary）经 Application.FindResource 会重解析失败，
    // 这里退化为 TryFindResource，取不到就留默认样式，保证套件能出齐截图（见回执）。
    private static Style? S(string key) => Application.Current.TryFindResource(key) as Style;

    private static FrameworkElement BuildButtons()
    {
        var panel = new WrapPanel { Margin = new Thickness(16) };
        panel.Children.Add(new Button { Content = "开始清理", Style = S("Button.Primary"), Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(new Button { Content = "重新扫描", Style = S("Button.Secondary"), Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(new Button { Content = "取消", Style = S("Button.Ghost"), Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(new Button { Content = "查看日志", Style = S("Button.Link"), Margin = new Thickness(0, 0, 24, 8) });
        panel.Children.Add(new Button { Content = "立即删除", Style = S("Button.Danger"), Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(new Button { Content = "清空回收站", Style = S("Button.DangerOutline"), Margin = new Thickness(0, 0, 24, 8) });
        panel.Children.Add(new Button { Content = Icons.Refresh, Style = S("Button.Icon"), Margin = new Thickness(0, 0, 4, 8) });
        panel.Children.Add(new Button { Content = Icons.Close, Style = S("Button.Icon.Small"), Margin = new Thickness(0, 0, 24, 8) });
        panel.Children.Add(new Button { Content = "小号 28", Style = S("Button.Small.Secondary"), Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(new Button { Content = "大号 36", Style = S("Button.Large.Secondary"), Margin = new Thickness(0, 0, 24, 8) });
        panel.Children.Add(new Button { Content = "禁用主按钮", Style = S("Button.Primary"), IsEnabled = false });
        return panel;
    }

    private static FrameworkElement BuildInputs()
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var row1 = new WrapPanel();
        row1.Children.Add(new TextBox { Width = 220, Margin = new Thickness(0, 0, 16, 8) });
        row1.Children.Add(new TextBox { Style = S("TextBox.Search"), Margin = new Thickness(0, 0, 16, 8) });
        var combo = new ComboBox { Width = 180, Margin = new Thickness(0, 0, 16, 8) };
        combo.Items.Add(new ComboBoxItem { Content = "系统盘 C:", IsSelected = true });
        combo.Items.Add(new ComboBoxItem { Content = "数据盘 D:" });
        row1.Children.Add(combo);
        panel.Children.Add(row1);

        var row2 = new WrapPanel();
        row2.Children.Add(new CheckBox { Content = "包含系统目录", Margin = new Thickness(0, 0, 16, 8) });
        row2.Children.Add(new CheckBox { Content = "已选中", IsChecked = true, Margin = new Thickness(0, 0, 16, 8) });
        row2.Children.Add(new CheckBox { Content = "部分选中", IsChecked = null, Margin = new Thickness(0, 0, 24, 8) });
        row2.Children.Add(new RadioButton { Content = "仅缓存", GroupName = "shot", IsChecked = true, Margin = new Thickness(0, 0, 16, 8) });
        row2.Children.Add(new RadioButton { Content = "缓存+旧版本", GroupName = "shot", Margin = new Thickness(0, 0, 24, 8) });
        row2.Children.Add(new ToggleButton { Style = S("Switch"), IsChecked = true, Margin = new Thickness(0, 0, 8, 8) });
        row2.Children.Add(new ToggleButton { Style = S("Switch"), Margin = new Thickness(0, 0, 24, 8) });
        panel.Children.Add(row2);

        var row3 = new WrapPanel();
        row3.Children.Add(new ToggleButton { Style = S("Chip"), Content = "全部", IsChecked = true, Margin = new Thickness(0, 0, 8, 8) });
        row3.Children.Add(new ToggleButton { Style = S("Chip"), Content = "可再生缓存", Margin = new Thickness(0, 0, 8, 8) });
        var segmented = new ListBox { Style = S("Segmented") };
        segmented.Items.Add(new ListBoxItem { Style = S("SegmentedItem"), Content = "占用" });
        segmented.Items.Add(new ListBoxItem { Style = S("SegmentedItem"), Content = "增长", IsSelected = true });
        segmented.Items.Add(new ListBoxItem { Style = S("SegmentedItem"), Content = "重复" });
        row3.Children.Add(segmented);
        panel.Children.Add(row3);

        var row4 = new WrapPanel();
        row4.Children.Add(new Slider { Width = 220, Value = 62, Margin = new Thickness(0, 0, 16, 8), VerticalAlignment = VerticalAlignment.Center });
        row4.Children.Add(new TextBox { Width = 220, Text = "禁用输入", IsEnabled = false });
        panel.Children.Add(row4);
        return panel;
    }

    private static FrameworkElement BuildFeedback()
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new ProgressBar { Value = 62, Maximum = 100, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 12) });

        var banners1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        banners1.Children.Add(new InlineMessage { Kind = MessageKind.Info, Title = "新规则可用", Message = "已导入 Winapp2 规则 12 条，下次扫描生效。", Margin = new Thickness(0, 0, 8, 8) });
        banners1.Children.Add(new InlineMessage { Kind = MessageKind.Success, Title = "清理完成", Message = "释放 12.4 GB，用时 38 秒。", Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(banners1);

        var banners2 = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        banners2.Children.Add(new InlineMessage { Kind = MessageKind.Warning, Title = "2 个文件被占用", Message = "微信正在写入缓存，可稍后重试或先解锁进程。", Margin = new Thickness(0, 0, 8, 8) });
        banners2.Children.Add(new InlineMessage { Kind = MessageKind.Error, Title = "扫描中断", Message = "拒绝访问 C:\\System Volume Information，已跳过。", Margin = new Thickness(0, 0, 8, 8) });
        panel.Children.Add(banners2);

        var row = new WrapPanel();
        var tip = new Button { Content = "悬停看工具提示", Style = S("Button.Secondary"), Margin = new Thickness(0, 0, 8, 8), ToolTip = "扫描规则来自内置 92 条 + Winapp2 导入" };
        row.Children.Add(tip);
        panel.Children.Add(row);
        return panel;
    }

    private static FrameworkElement BuildList()
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var header = new ToggleButton { Style = S("GroupHeader"), IsChecked = true };
        var headerContent = new StackPanel { Orientation = Orientation.Horizontal };
        headerContent.Children.Add(new CheckBox { IsChecked = true, Margin = new Thickness(0, 1, 8, 0) });
        headerContent.Children.Add(new TextBlock { Text = "浏览器缓存", VerticalAlignment = VerticalAlignment.Center });
        headerContent.Children.Add(new TextBlock { Text = "4 项", Style = S("TextBlock.Caption"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        headerContent.Children.Add(new TextBlock { Text = "3.2 GB", Style = S("TextBlock.BodySecondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) });
        header.Content = headerContent;
        panel.Children.Add(header);

        var list = new ListBox();
        list.Items.Add(Row("Chrome 缓存", @"C:\Users\Admin\AppData\Local\Google\Chrome\User Data\Default\Cache", "1.4 GB", isChecked: true));
        list.Items.Add(Row("Edge 缓存", @"C:\Users\Admin\AppData\Local\Microsoft\Edge\User Data\Default\Cache", "860 MB", isChecked: true, selected: true));
        list.Items.Add(Row("Firefox 跳转列表（只读）", @"C:\Users\Admin\AppData\Roaming\Mozilla\Firefox\Profiles", "12 MB", isChecked: false, readOnly: true));
        panel.Children.Add(list);
        return panel;
    }

    private static ListBoxItem Row(string title, string path, string size, bool isChecked, bool selected = false, bool readOnly = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new CheckBox { IsChecked = isChecked, IsEnabled = !readOnly, VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = title, Style = S("TextBlock.Body") });
        text.Children.Add(new TextBlock { Text = path, Style = S("TextBlock.Caption"), Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(text, 1);

        var sizeText = new TextBlock { Text = size, Style = S("TextBlock.BodyStrong"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(sizeText, 2);

        Grid.SetColumn(box, 0);
        grid.Children.Add(box);
        grid.Children.Add(text);
        grid.Children.Add(sizeText);

        if (readOnly)
        {
            var tail = new StackPanel { Orientation = Orientation.Horizontal };
            tail.Children.Add(new TextBlock
            {
                Text = Icons.Lock,
                Style = S("TextBlock.Icon"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
            tail.Children.Add(new Badge { Content = "只读" });
            Grid.SetColumn(tail, 3);
            grid.Children.Add(tail);
        }
        else
        {
            var check = new CheckBox { IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(check, 3);
            grid.Children.Add(check);
        }

        return new ListBoxItem { Content = grid, IsSelected = selected };
    }

    private static FrameworkElement BuildEmpty()
    {
        var card = new Border { Style = S("Card"), Margin = new Thickness(16) };
        var stack = new StackPanel();
        var image = new Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/CacheCleaner;component/Assets/illustration-empty.png")),
            Width = 160,
            Height = 160,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 4)
        };
        var empty = new EmptyState
        {
            Icon = string.Empty,
            Title = "还没有扫描结果",
            Message = "点「开始扫描」后，可清理项会按类别列在这里。"
        };
        empty.Content = new Button { Content = "开始扫描", Style = S("Button.Primary") };
        stack.Children.Add(image);
        stack.Children.Add(empty);
        card.Child = stack;
        return card;
    }

    private static FrameworkElement BuildIcons()
    {
        var panel = new WrapPanel { Margin = new Thickness(16) };
        (string Name, string Glyph)[] icons =
        [
            ("scan", Icons.Scan), ("clean", Icons.Clean), ("folder", Icons.Folder), ("folder-open", Icons.FolderOpen),
            ("duplicates", Icons.Duplicates), ("growth", Icons.Growth), ("settings", Icons.Settings), ("search", Icons.Search),
            ("check", Icons.Check), ("warning", Icons.Warning), ("info", Icons.Info), ("error", Icons.Error),
            ("close", Icons.Close), ("cancel", Icons.Cancel), ("refresh", Icons.Refresh), ("shield", Icons.Shield),
            ("lock", Icons.Lock), ("chevron-right", Icons.ChevronRight), ("chevron-down", Icons.ChevronDown),
            ("recycle", Icons.Recycle), ("disk", Icons.Disk), ("play", Icons.Play), ("stop", Icons.Stop),
            ("copy", Icons.Copy), ("external", Icons.External)
        ];
        foreach (var (name, glyph) in icons)
        {
            var item = new StackPanel { Width = 106, Margin = new Thickness(0, 0, 8, 12) };
            item.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.FindResource("FontFamily.Icon"),
                FontSize = 18,
                Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            item.Children.Add(new TextBlock
            {
                Text = $"{name} {(ushort)glyph[0]:X4}",
                Style = S("TextBlock.Caption"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });
            panel.Children.Add(item);
        }
        return panel;
    }
}
