using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Controls;
using CacheCleaner.Presentation;

namespace CacheCleaner.Views.Dialogs;

/// <summary>清理前确认：高风险置顶并逐条说明后果，需注意项列出，其余按类别小计。</summary>
public partial class ConfirmCleanDialog : DialogBase
{
    private const int DefaultCategoryRows = 8;

    private readonly IReadOnlyList<CategorySubtotal> _categories;
    private bool _categoriesExpanded;

    public ConfirmCleanDialog(IReadOnlyList<CleanItemRow> rows, bool isPreview)
    {
        InitializeComponent();
        BodyScroller.MaxHeight = BodyMaxHeight;

        var items = rows.Where(row => !row.IsReadOnly).ToList();
        var danger = items.Where(row => row.Risk == RiskLevel.Danger).ToList();
        var warn = items.Where(row => row.Risk == RiskLevel.Warn).ToList();
        _categories =
        [
            .. items
                .GroupBy(row => string.IsNullOrWhiteSpace(row.Category) ? "其他" : row.Category)
                .Select(group => new CategorySubtotal(
                    group.Key, group.Count(), group.Sum(row => row.SizeBytes), group.Any(row => row.SizeIncomplete)))
                .OrderByDescending(subtotal => subtotal.Bytes)
                .ThenBy(subtotal => subtotal.Category, StringComparer.CurrentCulture)
        ];

        string total = SizeFormat.Adaptive(items.Sum(row => row.SizeBytes), items.Any(row => row.SizeIncomplete));
        string heading = isPreview ? "预览清理" : "确认清理";
        Title = heading;
        Heading.Text = heading;
        Summary.Text = items.Count == 0
            ? "没有可清理的项目。"
            : isPreview
                ? $"将预览 {items.Count} 个项目，预计可释放 {total}。只统计可释放的空间，不会删除任何文件。"
                : $"将清理 {items.Count} 个项目，预计释放 {total}。清理后无法恢复。";
        FooterNote.Text = isPreview ? "只统计，不删除任何文件" : $"{items.Count} 项 · 删除后无法恢复";

        RiskBlock.Visibility = danger.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RiskBlock.SetResourceReference(StyleProperty, isPreview ? "Dialog.Panel" : "Dialog.Alert");
        RiskHeading.Text = $"高风险 · {danger.Count} 项" + (isPreview ? "（预览不会删除）" : "，请逐条确认");
        RiskHeading.SetResourceReference(TextBlock.ForegroundProperty, isPreview ? "Brush.TextSecondary" : "Brush.DangerText");
        string consequenceLabel = isPreview ? "正式清理后会怎样：" : "清理后会怎样：";
        RiskList.ItemsSource = danger.Select(row => new RiskItem(
            row.DisplayName, row.SizeText, Breakable(row.Path), consequenceLabel, DescribeConsequence(row)));

        WarnBlock.Visibility = warn.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        WarnHeading.Text = $"需注意 · {warn.Count} 项";
        WarnList.ItemsSource = warn.Select(row => new DialogItemRow(row.DisplayName, row.SizeText, row.Path));
        WarnNote.Text = "「需注意」的项目因人而异：清理前请确认这些位置里的内容你不再需要。";

        CategoryBlock.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        CategoryHeading.Text = $"按类别小计 · 共 {_categories.Count} 类";
        RenderCategories();

        ConfirmButton.Content = isPreview ? "开始预览" : "确认清理";
        ConfirmButton.SetResourceReference(StyleProperty, isPreview ? "Button.Primary" : "Button.DangerOutline");
        ConfirmButton.IsEnabled = items.Count > 0;
        CancelButton.IsDefault = !isPreview;
        ConfirmButton.IsDefault = isPreview;
        SetInitialFocus(isPreview ? ConfirmButton : CancelButton);
    }

    /// <summary>用户是否确认继续（预览口径下为开始预览）；直接关闭窗口为 false。</summary>
    public bool Confirmed { get; private set; }

    /// <summary>高风险项的后果说明：按路径认出已知的高风险位置，否则取规则自带的说明。</summary>
    internal static string DescribeConsequence(CleanItemRow row)
    {
        string path = row.Path;
        if (path.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase)
            || row.Name.Contains("还原点", StringComparison.Ordinal))
            return "已有的系统还原点会被全部清空，之后无法再恢复到之前的系统状态。";
        if (IsContainerRuntimeDirectory(path))
            return "这是 Docker 或 WSL 的数据目录，可能包含镜像、容器或虚拟磁盘，删除后无法恢复。";
        string description = row.Desc.Trim();
        return string.IsNullOrEmpty(description) ? "其中的文件会被删除，且无法恢复。" : description.TrimEnd('。', '；') + "。";
    }

    private static bool IsContainerRuntimeDirectory(string path)
    {
        foreach (string keyword in new[] { @"\docker\", @"\wsl\" })
            if (path.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void RenderCategories()
    {
        int hidden = _categories.Count - DefaultCategoryRows;
        bool canExpand = hidden > 0;
        CategoryList.ItemsSource = canExpand && !_categoriesExpanded ? _categories.Take(DefaultCategoryRows) : _categories;
        CategoryToggle.Visibility = canExpand ? Visibility.Visible : Visibility.Collapsed;
        CategoryToggleText.Text = _categoriesExpanded ? "收起" : $"展开其余 {hidden} 类";
        CategoryToggleGlyph.Text = _categoriesExpanded ? Icons.ChevronUp : Icons.ChevronDown;
    }

    private void OnToggleCategories(object sender, RoutedEventArgs e)
    {
        _categoriesExpanded = !_categoriesExpanded;
        RenderCategories();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }
}
