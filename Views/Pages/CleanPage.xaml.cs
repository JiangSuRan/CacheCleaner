using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CacheCleaner.Controls;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Views;

/// <summary>清理页：命令与数字直接绑 <see cref="CleanSession"/>，需要拼装的文字放在 <see cref="CleanPageState"/>。</summary>
[AppPage(AppPage.Clean)]
public partial class CleanPage : UserControl, IAppPage
{
    private readonly CleanSession _session;
    private readonly INavigationService _navigation;
    private readonly ObservableCollection<CleanItemRow> _flat = [];
    private readonly CleanPageState _state = new();
    private bool _syncing;

    public CleanPage(AppServices services)
    {
        _session = services.Clean;
        _navigation = services.Navigation;
        InitializeComponent();
        // Astryx 的空状态只有标题和说明，不放图标井（图标在中文标题上方反而显得突兀）
        Empty.Icon = "";
        DataContext = _session;

        // 会话只把可见行放进 Groups，这里摊平成一层再按类别分组，列表才能保持虚拟化
        var view = new ListCollectionView(_flat);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanItemRow.Category)));
        ResultList.ItemsSource = view;
        RiskList.SelectedIndex = (int)_session.Filter.Risk;
        RiskList.SelectionChanged += OnRiskFilterChanged;
        SearchBox.Text = _session.Filter.Search ?? "";
        SearchBox.TextChanged += OnSearchTextChanged;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public object ViewModel => _session;
    public UIElement View => this;
    public CleanPageState State => _state;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _session.PropertyChanged += OnSessionChanged;
        _session.Groups.CollectionChanged += OnGroupsChanged;
        RebuildFlat();
        _state.Refresh(_session);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _session.PropertyChanged -= OnSessionChanged;
        _session.Groups.CollectionChanged -= OnGroupsChanged;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess()) _state.Refresh(_session);
        else Dispatcher.BeginInvoke(RefreshState);
        // 扫描完成时把列表滚回顶部：新结果按体积重排后，最大的条目（如 Windows.old）要在第一屏就能看到
        if (e.PropertyName == nameof(CleanSession.Phase) && _session.Phase is SessionPhase.Results or SessionPhase.Idle)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
            {
                if (_flat.Count > 0) ResultList.ScrollIntoView(_flat[0]);
            });
    }

    private void OnGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess()) RebuildFlat();
        else Dispatcher.BeginInvoke(RebuildFlat);
    }

    private void RefreshState() => _state.Refresh(_session);

    private void RebuildFlat()
    {
        _flat.Clear();
        foreach (var group in _session.Groups)
            foreach (var row in group.Rows)
                _flat.Add(row);
        _state.FilterEmptyVisible = _flat.Count == 0 && _session.TotalCount > 0;
        SyncFilterUi();
    }

    // 扫描开始时会话会把筛选条件重置，控件跟着会话走
    private void SyncFilterUi()
    {
        _syncing = true;
        try
        {
            RiskList.SelectedIndex = (int)_session.Filter.Risk;
            string search = _session.Filter.Search ?? "";
            if (!string.Equals(SearchBox.Text, search, StringComparison.Ordinal)) SearchBox.Text = search;
        }
        finally { _syncing = false; }
    }

    private void OnRiskFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || RiskList.SelectedIndex < 0) return;
        _session.Filter.Risk = (RiskFilter)RiskList.SelectedIndex;
        _session.ApplyFilter();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        string text = SearchBox.Text?.Trim() ?? "";
        if (string.Equals(text, _session.Filter.Search, StringComparison.OrdinalIgnoreCase)) return;
        _session.Filter.Search = text;
        _session.ApplyFilter();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => _session.SelectAll(true);

    private void OnSelectNone(object sender, RoutedEventArgs e) => _session.SelectAll(false);

    private void OnSelectReview(object sender, RoutedEventArgs e) => _session.SelectTier(SmartTier.Review);

    private void OnSelectExpert(object sender, RoutedEventArgs e) => _session.SelectTier(SmartTier.Expert);

    private async void OnOpenGrowth(object sender, RoutedEventArgs e) =>
        await _navigation.NavigateAsync(AppPage.Growth);

    private void OnSelectGroup(object sender, RoutedEventArgs e) => SetGroup(sender, true);

    private void OnClearGroup(object sender, RoutedEventArgs e) => SetGroup(sender, false);

    private void SetGroup(object sender, bool check)
    {
        if (sender is not FrameworkElement { DataContext: CollectionViewGroup group }) return;
        foreach (var row in group.Items.OfType<CleanItemRow>())
        {
            if (check && (row.IsReadOnly || row.NeverAutoCheck)) continue;
            _session.SetChecked(row, check);
        }
    }
}

/// <summary>清理页上需要拼装才说得清的文字；数字本身的绑定走 <see cref="CleanSession"/>。</summary>
public sealed class CleanPageState : ObservableObject
{
    private string _driveLine = "";
    private string _selectedCaption = "";
    private string _freedValue = "—";
    private string _freedCaption = "";
    private string _unresolvedValue = "—";
    private string _unresolvedCaption = "";
    private bool _summaryVisible;
    private string _summaryTitle = "";
    private string _summaryMessage = "";
    private MessageKind _summaryKind = MessageKind.Info;
    private bool _growthVisible;
    private bool _filterEmptyVisible;

    public string DriveLine { get => _driveLine; private set => SetProperty(ref _driveLine, value); }
    private double _diskTotal, _diskUsed, _diskReclaimable;
    private bool _diskReady;
    /// <summary>盘条数据（字节）：已用部分不含可回收量，可回收量单独着色。</summary>
    public double DiskTotal { get => _diskTotal; private set => SetProperty(ref _diskTotal, value); }
    public double DiskUsed { get => _diskUsed; private set => SetProperty(ref _diskUsed, value); }
    public double DiskReclaimable { get => _diskReclaimable; private set => SetProperty(ref _diskReclaimable, value); }
    public bool DiskReady { get => _diskReady; private set => SetProperty(ref _diskReady, value); }
    public string SelectedCaption { get => _selectedCaption; private set => SetProperty(ref _selectedCaption, value); }
    public string FreedValue { get => _freedValue; private set => SetProperty(ref _freedValue, value); }
    public string FreedCaption { get => _freedCaption; private set => SetProperty(ref _freedCaption, value); }
    public string UnresolvedValue { get => _unresolvedValue; private set => SetProperty(ref _unresolvedValue, value); }
    public string UnresolvedCaption { get => _unresolvedCaption; private set => SetProperty(ref _unresolvedCaption, value); }
    public bool SummaryVisible { get => _summaryVisible; private set => SetProperty(ref _summaryVisible, value); }
    public string SummaryTitle { get => _summaryTitle; private set => SetProperty(ref _summaryTitle, value); }
    public string SummaryMessage { get => _summaryMessage; private set => SetProperty(ref _summaryMessage, value); }
    public MessageKind SummaryKind { get => _summaryKind; private set => SetProperty(ref _summaryKind, value); }
    public bool GrowthVisible { get => _growthVisible; private set => SetProperty(ref _growthVisible, value); }
    public bool FilterEmptyVisible { get => _filterEmptyVisible; set => SetProperty(ref _filterEmptyVisible, value); }

    public void Refresh(CleanSession session)
    {
        var drive = session.Drive;
        DriveLine = drive is null
            ? ""
            : $"{DriveLabel()} · 已用 {drive.UsedRatio:P0} · {SizeFormat.Adaptive(drive.FreeBytes)} 可用";
        double reclaim = Math.Min(Math.Max(0, session.CleanableBytes), Math.Max(0, drive?.UsedBytes ?? 0));
        DiskReady = drive is not null && drive.TotalBytes > 0;
        DiskTotal = drive?.TotalBytes ?? 0;
        DiskReclaimable = reclaim;
        DiskUsed = Math.Max(0, (drive?.UsedBytes ?? 0) - reclaim);

        int warn = session.SelectedWarnCount;
        int danger = session.SelectedDangerCount;
        SelectedCaption = session.SelectedCount == 0
            ? "还没有勾选项目"
            : $"{session.SelectedCount} 项" + (warn + danger > 0 ? $"（需注意 {warn} · 高风险 {danger}）" : "");

        var summary = session.LastSummary;
        bool completed = session.Phase == SessionPhase.Completed && summary is not null;
        if (session.Phase == SessionPhase.Cleaning)
        {
            FreedValue = "处理中";
            FreedCaption = session.StatusText;
        }
        else if (completed)
        {
            FreedValue = SizeFormat.Adaptive(summary!.FreedBytes);
            FreedCaption = (session.PreviewMode ? "预览只统计，未删除文件 · " : "") + DescribeRun(summary);
        }
        else
        {
            FreedValue = "—";
            FreedCaption = "清理后按实际释放量统计";
        }

        int unresolved = completed ? summary!.PartialCount + summary.LockedCount + summary.FailedCount : 0;
        UnresolvedValue = completed ? $"{unresolved} 项" : "—";
        UnresolvedCaption = !completed ? "上一轮清理后才会出现"
            : unresolved == 0 ? "上一轮全部处理完"
            : JoinCounts(("部分清理", summary!.PartialCount), ("被占用", summary.LockedCount), ("失败", summary.FailedCount));

        SummaryVisible = completed;
        GrowthVisible = completed && summary!.SuggestGrowthDiagnosis;
        if (!completed) return;
        (SummaryTitle, SummaryMessage, SummaryKind) = DescribeSummary(summary!);
    }

    private static (string Title, string Message, MessageKind Kind) DescribeSummary(CleanSummary summary)
    {
        string freed = SizeFormat.Adaptive(summary.FreedBytes);
        long delta = summary.FreeBytesAfter - summary.FreeBytesBefore;
        string disk = "磁盘可用空间 " + (delta < 0 ? "减少 " + SizeFormat.Adaptive(-delta) : "增加 " + SizeFormat.Adaptive(delta));
        string tail = summary.RebootPendingCount > 0 ? " 有文件已登记为重启后删除，重启后才会真正释放空间。" : "";

        if (summary.IsPreview)
            return (summary.Cancelled ? "预览已取消" : "预览完成",
                $"只做统计，没有删除任何文件。按当时的勾选预计可释放 {freed}。", MessageKind.Info);
        if (summary.Cancelled)
            return ("清理已取消", $"已释放 {freed}，{disk}。剩下的项目可以再次点击「清理选中项」继续。{tail}", MessageKind.Warning);

        int unresolved = summary.PartialCount + summary.LockedCount + summary.FailedCount;
        if (unresolved == 0 && summary.RebootScheduleFailedCount == 0)
            return ("清理完成", $"释放 {freed}，{disk}。{tail}", MessageKind.Success);

        string detail = JoinCounts(("部分清理", summary.PartialCount), ("被占用", summary.LockedCount),
            ("清理失败", summary.FailedCount), ("登记重启删除失败", summary.RebootScheduleFailedCount));
        return ($"清理完成，{unresolved} 项没有清掉",
            $"释放 {freed}，{disk}。{detail}。被占用的文件关闭相关程序后可以再清理一次。{tail}", MessageKind.Warning);
    }

    private static string DescribeRun(CleanSummary summary) =>
        JoinCounts(("已清理", summary.CleanedCount), ("已执行命令", summary.ExecutedCount), ("重启后删除", summary.RebootPendingCount),
            ("跳过", summary.SkippedCount)) + $" · 用时 {summary.Elapsed:hh\\:mm\\:ss}";

    private static string JoinCounts(params (string Label, int Count)[] parts) =>
        string.Join(" · ", parts.Where(p => p.Count > 0).Select(p => $"{p.Label} {p.Count} 项"));

    private static string DriveLabel()
    {
        string? root = Path.GetPathRoot(Environment.SystemDirectory);
        return string.IsNullOrEmpty(root) ? "系统盘" : root.TrimEnd('\\') + " 盘";
    }
}

public sealed class BytesTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long bytes ? SizeFormat.Adaptive(bytes) : "—";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null 折叠、其余显示：用于只在有内容时才出现的提示条与分档卡。</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IsNullConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class GroupBytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is IEnumerable<object> items ? SizeFormat.Adaptive(items.OfType<CleanItemRow>().Sum(r => r.SizeBytes)) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>行的复选框：只读报告项、以及扫描或清理进行中，都不许勾选。</summary>
public sealed class CheckEnabledConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        !values.Any(v => v is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
