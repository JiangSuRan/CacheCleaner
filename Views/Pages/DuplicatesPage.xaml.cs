using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Duplicates;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Views.Pages;

internal sealed class DuplicateFileView : ObservableObject
{
    public DuplicateFileView(DuplicateFileRow row)
    {
        Row = row;
        Name = System.IO.Path.GetFileName(row.Path);
        Directory = System.IO.Path.GetDirectoryName(row.Path) ?? "";
        SizeText = SizeFormat.Adaptive(row.SizeBytes);
        ModifiedText = row.Modified == DateTime.MinValue ? "修改时间未知" : SizeFormat.ShortDate(row.Modified);
        row.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName);
    }

    public DuplicateFileRow Row { get; }
    public string Path => Row.Path;
    public string Name { get; }
    public string Directory { get; }
    public string SizeText { get; }
    public string ModifiedText { get; }
    public bool IsSelected
    {
        get => Row.IsSelected;
        set => Row.IsSelected = value;
    }
}

internal sealed class DuplicateGroupView
{
    public DuplicateGroupView(DuplicateGroupRow row)
    {
        Row = row;
        int extra = Math.Max(0, row.Files.Count - 1);
        SizeText = $"每份 {SizeFormat.Adaptive(row.FileSize)}";
        WasteText = $"多余 {extra} 份 · 可回收 {SizeFormat.Adaptive(row.FileSize * extra)}";
        Files = new RangeObservableCollection<DuplicateFileView>(row.Files.Select(file => new DuplicateFileView(file)));
    }

    public DuplicateGroupRow Row { get; }
    public string Label => Row.Label;
    public string SizeText { get; }
    public string WasteText { get; }
    public RangeObservableCollection<DuplicateFileView> Files { get; }
}

internal sealed class DuplicatesPageModel : AnalysisPageModel<DuplicateFinderModel>
{
    private const string PickTitle = "选择要查找重复文件的目录";

    private int _minSizeIndex;
    private bool _scanned;
    private int _groupCount;
    private int _fileCount;
    private long _reclaimable;

    public DuplicatesPageModel(AppServices services)
        : base(new DuplicateFinderModel(), services, "重复文件扫描进行中，可取消后再离开本页")
    {
        _minSizeIndex = Math.Max(0, Array.IndexOf(DuplicateFinderModel.MinSizeChoices, Model.MinSizeBytes));
        MinSizeLabels = DuplicateFinderModel.MinSizeChoices.Select(bytes => "≥ " + SizeFormat.Adaptive(bytes)).ToArray();
        StartCommand = Command(_ => StartScanAsync());
        PickCommand = Command(_ => PickFolderAsync());
        DeleteCommand = Command(_ => DeleteWithConfirmAsync(), () => Model.SelectedCount > 0);
        Model.Groups.CollectionChanged += (_, _) => OnUi(SyncGroups);
        Model.ChooseRoot = () => services.Dialogs.PickFolderAsync(PickTitle);
        SyncGroups();
    }

    public RangeObservableCollection<DuplicateGroupView> Groups { get; } = new();
    public string[] MinSizeLabels { get; }

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand PickCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }

    public int MinSizeIndex
    {
        get => _minSizeIndex;
        set
        {
            if (!SetProperty(ref _minSizeIndex, value)) return;
            if ((uint)value < (uint)DuplicateFinderModel.MinSizeChoices.Length) Model.MinSizeBytes = DuplicateFinderModel.MinSizeChoices[value];
        }
    }

    public bool HasResults => Groups.Count > 0;
    public bool ShowsStart => !_scanned && !IsBusy;
    public bool ShowsWorking => IsBusy && !_scanned;
    public bool ShowsEmpty => _scanned && Groups.Count == 0;
    public bool ShowsFreed => Model.FreedLastRun > 0 && !IsBusy;

    public string SummaryText => $"{_groupCount} 组重复 · 共 {_fileCount} 份 · 最多可回收 {SizeFormat.Adaptive(_reclaimable)}";

    public string DeleteText => Model.SelectedCount > 0 ? $"删除已选 {Model.SelectedCount} 个" : "删除已选";

    public string FreedText => $"已释放 {SizeFormat.Adaptive(Model.FreedLastRun)}，可在回收站恢复"
        + (Model.FailedLastRun > 0 ? $"；{Model.FailedLastRun} 个失败或受保护" : "");

    public string StartText => _scanned ? "重新扫描" : "开始扫描";

    protected override bool ReadIsBusy() => Model.IsBusy;
    protected override string ReadStatus() => Model.StatusText;
    protected override string? ReadError() => Model.LastError;
    protected override void CancelModel() => Model.Cancel();

    protected override void OnModelChanged(string? property)
    {
        if (property is nameof(DuplicateFinderModel.ReclaimableBytes) or nameof(DuplicateFinderModel.FreedLastRun))
            SyncCounts();
    }

    protected override void RefreshDerived() => RaiseDerived();

    private static readonly string[] Derived =
    [
        nameof(HasResults), nameof(ShowsStart), nameof(ShowsWorking), nameof(ShowsEmpty), nameof(ShowsFreed),
        nameof(SummaryText), nameof(DeleteText), nameof(FreedText), nameof(StartText)
    ];

    private async Task StartScanAsync()
    {
        string root = Model.ScanRoot.Trim();
        if (root.Length == 0) root = await PickRootAsync() ?? "";
        await Model.ScanAsync(root);
    }

    private async Task PickFolderAsync()
    {
        string? picked = await PickRootAsync();
        if (picked is not null) Model.ScanRoot = picked;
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

    /// <summary>删除前先确认；确认通过才调用模型的删除（每组至少留一份、移入回收站），界面层不改动删除语义。</summary>
    private async Task DeleteWithConfirmAsync()
    {
        int count = Model.SelectedCount;
        if (count == 0) return;
        bool confirmed = await Services.Dialogs.ConfirmAsync(
            "删除已选的重复文件？",
            $"将把 {count} 个副本（{SizeFormat.Adaptive(Model.SelectedBytes)}）移入回收站，每组至少保留一份；删错了可以在回收站恢复。",
            "移入回收站",
            ToastKind.Warning);
        if (!confirmed) return;
        await Model.DeleteSelectedAsync();
    }

    private void SyncGroups()
    {
        _scanned = true;
        var views = Model.Groups.Select(group => new DuplicateGroupView(group)).ToList();
        _groupCount = views.Count;
        _fileCount = views.Sum(view => view.Row.Files.Count);
        _reclaimable = Model.ReclaimableBytes;
        Groups.ReplaceAll(views);
        RaiseDerived();
    }

    private void SyncCounts()
    {
        _reclaimable = Model.ReclaimableBytes;
        RaiseDerived();
    }

    private void RaiseDerived()
    {
        foreach (string name in Derived) OnPropertyChanged(name);
        DeleteCommand.RaiseCanExecuteChanged();
    }
}

[AppPage(AppPage.Duplicates)]
public sealed partial class DuplicatesPage : UserControl, IAppPage
{
    private readonly DuplicatesPageModel _vm;

    public DuplicatesPage(AppServices services)
    {
        _vm = new DuplicatesPageModel(services);
        InitializeComponent();
        DataContext = _vm;
    }

    public object ViewModel => _vm;
    public UIElement View => this;
}
