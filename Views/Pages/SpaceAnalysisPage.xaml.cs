using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;
using CacheCleaner.Presentation.SpaceAnalysis;
using CacheCleaner.Controls;

namespace CacheCleaner.Views.Pages;

/// <summary>列表里被选中的一个位置；转清理时带上它的字节数和来源行。</summary>
internal sealed record SelectionItem(string Path, long Bytes, bool IsDirectory, SpaceEntryRow? Row = null, CacheItem? Item = null)
{
    public static SelectionItem? From(object? value) => value switch
    {
        SpaceRowView row => new SelectionItem(row.Path, row.Row.Bytes, !row.Row.IsFile, row.Row),
        ChainView chain => new SelectionItem(chain.Path, 0, true),
        ProjectView project => new SelectionItem(project.Path, project.Item.SizeBytes, false, Item: project.Item),
        _ => null
    };
}

internal sealed class SpaceRowView
{
    public SpaceRowView(SpaceEntryRow row, bool showDirectory)
    {
        Row = row;
        DirectoryText = showDirectory ? System.IO.Path.GetDirectoryName(row.Path) ?? "" : "";
        SizeText = SizeFormat.Adaptive(row.Bytes);
        ShareText = AnalysisFormat.Percent(row.ShareInParent);
        ShareLength = new GridLength(Math.Clamp(row.ShareInParent, 0, 1), GridUnitType.Star);
        RestLength = new GridLength(Math.Clamp(1 - row.ShareInParent, 0, 1), GridUnitType.Star);
        string stats = row.StatsText == "已统计" ? "" : " · " + row.StatsText;
        MetaText = (showDirectory ? "" : $"占上级目录 {ShareText} · ") + row.StaleText + stats;
        HasStatsNote = stats.Length > 0;
    }

    public SpaceEntryRow Row { get; }
    public string Name => Row.Name;
    public string Path => Row.Path;
    public bool IsFile => Row.IsFile;
    public bool CanDrill => !Row.IsFile;
    public string DirectoryText { get; }
    public string SizeText { get; }
    public string ShareText { get; }
    public string MetaText { get; }
    public bool HasStatsNote { get; }
    public GridLength ShareLength { get; }
    public GridLength RestLength { get; }
}

internal sealed class ChainView
{
    public ChainView(EmptyDirectoryChain chain)
    {
        Chain = chain;
        Name = System.IO.Path.GetFileName(chain.Path.TrimEnd('\\'));
        SizeText = $"{chain.DirectoryCount} 个空目录";
    }

    public EmptyDirectoryChain Chain { get; }
    public string Path => Chain.Path;
    public string Name { get; }
    public string SizeText { get; }
}

internal sealed class ProjectView
{
    public ProjectView(CacheItem item)
    {
        Item = item;
        SizeText = SizeFormat.Adaptive(item.SizeBytes, item.SizeIncomplete);
        RiskText = item.Risk switch
        {
            RiskLevel.Safe => "可再生",
            RiskLevel.Warn => "需留意",
            _ => "谨慎"
        };
        RiskKind = item.Risk switch
        {
            RiskLevel.Safe => BadgeKind.Success,
            RiskLevel.Warn => BadgeKind.Warning,
            _ => BadgeKind.Danger
        };
    }

    public CacheItem Item { get; }
    public string Name => Item.Name;
    public string Path => Item.Path;
    public string SizeText { get; }
    public string RiskText { get; }
    public BadgeKind RiskKind { get; }
}

internal sealed record CrumbView(string Name, string Path, int Index, bool IsLink)
{
    public bool ShowSeparator => Index > 0;
    public bool IsCurrent => !IsLink;
}

internal sealed record RejectedView(string Path, string Reason)
{
    public string DisplayName => Path.Trim().Length == 0 ? "(空路径)" : Path;
}

internal sealed class SpacePageModel : AnalysisPageModel<SpaceExplorer>
{
    private const string PickTitle = "选择要分析空间的目录";

    private string _rootInput = "";
    private string _currentPath = "";
    private string? _returnPath;
    private bool _projectsScanned;
    private bool _hasScan;
    private int _paneIndex;
    private IReadOnlyList<SelectionItem> _selection = [];

    public SpacePageModel(AppServices services)
        : base(new SpaceExplorer(), services, "空间分析进行中，可取消后再离开本页")
    {
        StartCommand = Command(_ => StartScanAsync());
        PickCommand = Command(_ => PickFolderAsync());
        ProjectsCommand = Command(_ => ScanProjectsAsync());
        FindEmptyCommand = Command(_ => Model.FindEmptyDirectoriesAsync());
        AddCommand = Command(_ => AddSelectionAsync());
        DrillCommand = new RelayCommand(() => Drill(), () => !IsBusy && CanDrillSelection);
        OpenSelectionCommand = new RelayCommand(() => OpenSelection(), () => !IsBusy && _selection.Count == 1);
        OpenCurrentCommand = new RelayCommand(() => Model.OpenInExplorer(Model.Current), () => !IsBusy && _hasScan);
        CrumbCommand = new RelayCommand(
            (Action<object?>)(parameter =>
            {
                if (parameter is CrumbView crumb) Model.NavigateTo(crumb.Index);
            }),
            (Predicate<object?>)(parameter => !IsBusy && parameter is CrumbView { IsLink: true }));

        Model.Children.CollectionChanged += (_, _) => OnUi(SyncChildren);
        Model.LargestFiles.CollectionChanged += (_, _) => OnUi(SyncLargest);
        Model.ProjectItems.CollectionChanged += (_, _) => OnUi(() => { _projectsScanned = true; SyncProjects(); });
        Model.ChooseRoot = () => services.Dialogs.PickFolderAsync(PickTitle);
        Model.ItemsReadyForCleaning += items => _ = DeliverAsync(items, Model.LastRejections.Count);

        SyncChildren();
        SyncLargest();
        SyncProjects();
        SyncChains();
        SyncRejections();
    }

    public RangeObservableCollection<SpaceRowView> Rows { get; } = new();
    public RangeObservableCollection<SpaceRowView> LargestFiles { get; } = new();
    public RangeObservableCollection<ChainView> Chains { get; } = new();
    public RangeObservableCollection<ProjectView> Projects { get; } = new();
    public RangeObservableCollection<CrumbView> Crumbs { get; } = new();
    public RangeObservableCollection<RejectedView> Rejections { get; } = new();

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand PickCommand { get; }
    public AsyncRelayCommand ProjectsCommand { get; }
    public AsyncRelayCommand FindEmptyCommand { get; }
    public AsyncRelayCommand AddCommand { get; }
    public RelayCommand DrillCommand { get; }
    public RelayCommand OpenSelectionCommand { get; }
    public RelayCommand OpenCurrentCommand { get; }
    public RelayCommand CrumbCommand { get; }

    /// <summary>范围输入框：模型没有可编辑的扫描根，由页面持有。</summary>
    public string RootInput
    {
        get => _rootInput;
        set => SetProperty(ref _rootInput, value);
    }

    public int PaneIndex
    {
        get => _paneIndex;
        set => SetProperty(ref _paneIndex, value);
    }

    public string CurrentPath => _currentPath;

    /// <summary>回到上一级后，原来所在的那个子目录；列表里把它选回来。</summary>
    public string? ReturnPath
    {
        get => _returnPath;
        private set => SetProperty(ref _returnPath, value);
    }

    public bool HasAnyResult => _hasScan || _projectsScanned;
    public bool HasScan => _hasScan;
    public bool ShowsStart => !HasAnyResult && !IsBusy;
    public bool ShowsWorking => IsBusy && !HasAnyResult;
    public bool ShowsTreemap => _hasScan && Rows.Count > 0;
    public bool ShowsTreemapHint => HasAnyResult && !ShowsTreemap;
    public bool IsCurrentEmpty => _hasScan && Rows.Count == 0;
    public bool ShowsNoLargest => _hasScan && LargestFiles.Count == 0;
    public bool ChainsSearched => Model.EmptyChains is not null;
    public bool ShowsChainStart => _hasScan && !ChainsSearched;
    public bool ShowsNoChains => ChainsSearched && Chains.Count == 0;
    public bool ShowsProjectStart => !_projectsScanned;
    public bool ShowsNoProjects => _projectsScanned && Projects.Count == 0;
    public bool HasSelection => _selection.Count > 0;
    public bool CanDrillSelection => _selection.Count == 1 && _selection[0].IsDirectory;
    public bool HasRejections => Rejections.Count > 0;

    public string TreemapHintText => _hasScan
        ? "这个目录为空，或没有权限读取"
        : "还没有占用数据。开始扫描后，这里用色块显示当前目录的空间分布";

    public string StartText => HasAnyResult ? "重新扫描" : "开始扫描";

    public string PaneSummary => PaneIndex switch
    {
        0 => $"{Rows.Count} 个子项",
        1 => LargestFiles.Count == 0 ? "" : $"{LargestFiles.Count} 个大文件",
        2 => ChainsSearched ? $"{Chains.Count} 条空目录链" : "尚未查找",
        _ => _projectsScanned ? $"{Projects.Count} 个产物" : "尚未扫描"
    };

    public string SelectionSummary => _selection.Count == 0
        ? PaneIndex switch
        {
            0 => "选中子项后可以进入目录、打开位置，或加入待清理",
            1 => "选中大文件可以打开位置，或加入待清理",
            2 => "空目录链只包含空子目录，可以整条移除",
            _ => "项目产物可以重新生成；加入待清理后仍需逐项确认"
        }
        : $"已选 {_selection.Count} 项 · 合计 {SizeFormat.Adaptive(_selection.Sum(item => item.Bytes))}";

    protected override bool ReadIsBusy() => Model.IsBusy;
    protected override string ReadStatus() => Model.StatusText;
    protected override string? ReadError() => Model.LastError;
    protected override void CancelModel() => Model.Cancel();

    internal void SetSelection(IReadOnlyList<SelectionItem> items)
    {
        _selection = items;
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanDrillSelection));
        DrillCommand.RaiseCanExecuteChanged();
        OpenSelectionCommand.RaiseCanExecuteChanged();
    }

    protected override void OnModelChanged(string? property)
    {
        switch (property)
        {
            case nameof(SpaceExplorer.Breadcrumb):
                string before = _currentPath;
                string now = Model.Current;
                _currentPath = now;
                bool cameFromChild = before.Length > now.Length
                    && before.StartsWith(now, StringComparison.OrdinalIgnoreCase)
                    && !before.Equals(now, StringComparison.OrdinalIgnoreCase);
                ReturnPath = cameFromChild ? before : null;
                OnPropertyChanged(nameof(CurrentPath));
                break;
            case nameof(SpaceExplorer.ScanRoot):
                _hasScan = Model.ScanRoot.Length > 0;
                if (_hasScan) RootInput = Model.ScanRoot;
                break;
            case nameof(SpaceExplorer.EmptyChains):
                SyncChains();
                break;
            case nameof(SpaceExplorer.LastRejections):
                SyncRejections();
                break;
        }
    }

    protected override void RefreshDerived()
    {
        foreach (string name in Derived)
        {
            OnPropertyChanged(name);
        }

        OpenCurrentCommand.RaiseCanExecuteChanged();
        CrumbCommand.RaiseCanExecuteChanged();
    }

    private static readonly string[] Derived =
    [
        nameof(HasAnyResult), nameof(HasScan), nameof(ShowsStart), nameof(ShowsWorking), nameof(ShowsTreemap), nameof(ShowsTreemapHint),
        nameof(IsCurrentEmpty), nameof(ShowsNoLargest), nameof(ShowsChainStart), nameof(ShowsNoChains),
        nameof(ShowsProjectStart), nameof(ShowsNoProjects), nameof(TreemapHintText), nameof(PaneSummary),
        nameof(SelectionSummary), nameof(StartText)
    ];

    private async Task StartScanAsync()
    {
        string root = RootInput.Trim();
        if (root.Length == 0) root = await PickRootAsync() ?? "";
        await Model.ScanAsync(root);
    }

    private async Task PickFolderAsync()
    {
        string? picked = await PickRootAsync();
        if (picked is not null) RootInput = picked;
    }

    private async Task<string?> PickRootAsync()
    {
        try
        {
            return await Services.Dialogs.PickFolderAsync(PickTitle);
        }
        catch (Exception ex)
        {
            FailPage($"选择目录失败：{ex.Message}");
            return null;
        }
    }

    private async Task ScanProjectsAsync()
    {
        string? root;
        if (_hasScan) root = Model.Current;
        else
        {
            root = RootInput.Trim();
            if (root.Length == 0) root = await PickRootAsync();
        }
        if (root is not null) await Model.ScanProjectsAsync(root);
    }

    private async Task AddSelectionAsync()
    {
        SelectionItem[] selection = _selection.ToArray();
        if (selection.Length == 0) return;
        if (selection[0].Item is not null)
        {
            await DeliverAsync(selection.Select(item => item.Item).OfType<CacheItem>().ToList(), 0);
            return;
        }

        // 校验会实测体积，放到后台线程
        var prepared = await Task.Run(() =>
        {
            Model.TryPrepareForCleaning(selection.Select(item => item.Path), out var items, out var rejected);
            return (items, rejected);
        });
        await DeliverAsync(prepared.items, prepared.rejected.Count);
    }

    /// <summary>已校验的条目送进清理会话，再跳到清理页提示；条目在那里一律未勾选。</summary>
    private async Task DeliverAsync(IReadOnlyList<CacheItem> items, int rejectedCount)
    {
        try
        {
            if (!UiDispatcher.CheckAccess()) await UiDispatcher.InvokeAsync(() => { });
            int added = items.Count == 0 ? 0 : Services.Clean.AddExternal(items);
            if (added > 0)
            {
                await Services.Navigation.NavigateAsync(AppPage.Clean);
                Services.Toast.Show(rejectedCount > 0
                    ? $"已把 {added} 项加入待清理，另有 {rejectedCount} 个位置不能加入（原因见空间分析页）"
                    : $"已把 {added} 项加入待清理，均未勾选，请逐项确认", ToastKind.Success);
            }
            else
            {
                FailPage(items.Count == 0
                    ? "这些位置不能加入清理，原因见下方列表"
                    : "没有新增待清理项：清理页正忙，或这些位置已经在列表里");
            }
        }
        catch (Exception ex)
        {
            FailPage($"加入待清理失败：{ex.Message}");
        }
    }

    private void Drill()
    {
        if (_selection.Count == 1 && _selection[0].Row is { } row) Model.NavigateInto(row);
    }

    private void OpenSelection()
    {
        if (_selection.Count == 1) Model.OpenInExplorer(_selection[0].Path);
    }

    private void SyncChildren()
    {
        Rows.ReplaceAll(Model.Children.Select(row => new SpaceRowView(row, false)));
        OnPropertyChanged(nameof(IsCurrentEmpty));
        OnPropertyChanged(nameof(ShowsTreemap));
        OnPropertyChanged(nameof(ShowsTreemapHint));
        OnPropertyChanged(nameof(PaneSummary));
    }

    private void SyncLargest()
    {
        LargestFiles.ReplaceAll(Model.LargestFiles.Select(row => new SpaceRowView(row, true)));
        PaneIndex = 0;
        OnPropertyChanged(nameof(ShowsNoLargest));
        OnPropertyChanged(nameof(PaneSummary));
    }

    private void SyncProjects()
    {
        Projects.ReplaceAll(Model.ProjectItems.Select(item => new ProjectView(item)));
        OnPropertyChanged(nameof(ShowsNoProjects));
        OnPropertyChanged(nameof(ShowsProjectStart));
        OnPropertyChanged(nameof(HasAnyResult));
        OnPropertyChanged(nameof(PaneSummary));
    }

    private void SyncChains()
    {
        Chains.ReplaceAll((Model.EmptyChains ?? []).Select(chain => new ChainView(chain)));
        OnPropertyChanged(nameof(ShowsChainStart));
        OnPropertyChanged(nameof(ShowsNoChains));
        OnPropertyChanged(nameof(PaneSummary));
    }

    private void SyncRejections()
    {
        Rejections.ReplaceAll(Model.LastRejections.Select(item => new RejectedView(item.Path, item.Reason)));
        OnPropertyChanged(nameof(HasRejections));
    }
}

[AppPage(AppPage.SpaceAnalysis)]
public sealed partial class SpaceAnalysisPage : UserControl, IAppPage
{
    private readonly SpacePageModel _vm;
    private ListBox _activeList;

    public SpaceAnalysisPage(AppServices services)
    {
        _vm = new SpacePageModel(services);
        InitializeComponent();
        DataContext = _vm;
        _activeList = ChildrenList;
        Treemap.Model = _vm.Model;
        Treemap.TileActivated += row =>
        {
            if (row.IsFile) Select(ChildrenList, item => item is SpaceRowView view && view.Row == row);
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SpacePageModel.PaneIndex)) ShowPane();
            else if (e.PropertyName == nameof(SpacePageModel.ReturnPath)) ReturnToChild();
        };
        ShowPane();
    }

    public object ViewModel => _vm;
    public UIElement View => this;

    private void ShowPane()
    {
        PaneChildren.Visibility = _vm.PaneIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaneFiles.Visibility = _vm.PaneIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        PaneChains.Visibility = _vm.PaneIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        PaneProjects.Visibility = _vm.PaneIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        _activeList = _vm.PaneIndex switch
        {
            1 => FilesList,
            2 => ChainsList,
            3 => ProjectsList,
            _ => ChildrenList
        };
        _vm.SetSelection(_activeList.SelectedItems.Cast<object?>().Select(SelectionItem.From).OfType<SelectionItem>().ToArray());
    }

    private void ReturnToChild()
    {
        if (_vm.ReturnPath is not { } target) return;
        SpaceRowView? row = _vm.Rows.FirstOrDefault(item => item.Path.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        ChildrenList.SelectedItem = row;
        ChildrenList.ScrollIntoView(row);
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _activeList)) return;
        _vm.SetSelection(_activeList.SelectedItems.Cast<object?>().Select(SelectionItem.From).OfType<SelectionItem>().ToArray());
    }

    private static void Select(ListBox list, Func<object?, bool> match)
    {
        object? row = list.Items.Cast<object?>().FirstOrDefault(match);
        if (row is null) return;
        list.SelectedItem = row;
        list.ScrollIntoView(row);
    }

    private void OnChildrenDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ChildrenList.SelectedItem is SpaceRowView { CanDrill: true } row) _vm.Model.NavigateInto(row.Row);
    }

    private void OnChildrenKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ChildrenList.SelectedItem is not SpaceRowView { CanDrill: true } row) return;
        _vm.Model.NavigateInto(row.Row);
        e.Handled = true;
    }
}
