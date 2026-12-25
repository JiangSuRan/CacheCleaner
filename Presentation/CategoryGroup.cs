using System.ComponentModel;

namespace CacheCleaner.Presentation;

/// <summary>
/// 按分类聚合的可见分组：行集合、合计字节、已勾选数/字节、展开状态与组头三态。
/// 组内行属性变化时自动刷新聚合值；会话重建分组时调用 <see cref="Detach"/> 解除监听。
/// </summary>
public sealed class CategoryGroup : ObservableObject
{
    private bool _isExpanded = true;
    private bool? _isChecked;
    private int _checkedCount;
    private long _checkedBytes;

    public CategoryGroup(string name, IReadOnlyList<CleanItemRow> rows)
    {
        Name = name;
        Rows = rows;
        foreach (var row in rows) row.PropertyChanged += OnRowChanged;
        Recompute();
    }

    public string Name { get; }

    public IReadOnlyList<CleanItemRow> Rows { get; }

    public int Count => Rows.Count;

    public long TotalBytes { get; private set; }

    public int CheckedCount { get => _checkedCount; private set => SetProperty(ref _checkedCount, value); }

    public long CheckedBytes { get => _checkedBytes; private set => SetProperty(ref _checkedBytes, value); }

    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }

    /// <summary>组头三态：true 全选，false 全不选，null 部分选中（只读）。</summary>
    public bool? IsChecked
    {
        get => _isChecked;
        set
        {
            // 组头点击只在 true/false 之间切换，null 是展示态
            if (value is null) return;
            SetChecked(value.Value);
        }
    }

    /// <summary>整组勾选/取消：只读项与 NeverAutoCheck 项保持不勾选（与全选同规则）。</summary>
    public void SetChecked(bool check)
    {
        foreach (var row in Rows)
        {
            if (row.IsReadOnly || row.NeverAutoCheck) continue;
            row.IsChecked = check;
        }
        Recompute();
    }

    internal void Toggle() => SetChecked(_isChecked != true);

    /// <summary>按当前行状态刷新聚合值与三态。</summary>
    public void Recompute()
    {
        long total = 0;
        int checkedCount = 0;
        long checkedBytes = 0;
        int eligible = 0;
        foreach (var row in Rows)
        {
            total += row.SizeBytes;
            if (row.IsChecked)
            {
                checkedCount++;
                checkedBytes += row.SizeBytes;
            }
            if (!row.IsReadOnly && !row.NeverAutoCheck) eligible++;
        }

        TotalBytes = total;
        CheckedCount = checkedCount;
        CheckedBytes = checkedBytes;
        OnPropertyChanged(nameof(TotalBytes));
        OnPropertyChanged(nameof(Count));
        SetProperty(ref _isChecked, eligible == 0 ? false : checkedCount == eligible ? true : checkedCount == 0 ? false : null, nameof(IsChecked));
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CleanItemRow.IsChecked) or nameof(CleanItemRow.SizeBytes) or nameof(CleanItemRow.SizeText))
            Recompute();
    }

    internal void Detach()
    {
        foreach (var row in Rows) row.PropertyChanged -= OnRowChanged;
    }
}
