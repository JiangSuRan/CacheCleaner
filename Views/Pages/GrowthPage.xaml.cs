using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Growth;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Views.Pages;

internal sealed class GrowthRowView
{
    public GrowthRowView(GrowthLocationRow row)
    {
        Row = row;
        Path = GrowthPathOf(row.Label);
        PrevText = row.PrevBytes < 0 ? "无记录" : SizeFormat.Adaptive(row.PrevBytes);
        CurrentText = row.CurrentBytes < 0 ? "测不到" : SizeFormat.Adaptive(row.CurrentBytes);
        HasDelta = row.DeltaBytes is not null;
        DeltaText = row.DeltaBytes is { } delta ? AnalysisFormat.Signed(delta) : "无对比";
        IsGrowth = row.DeltaBytes > 0;
        IsShrink = row.DeltaBytes < 0;
        Exceeds = row.ExceedsThreshold;
        FlowText = HasDelta
            ? $"{PrevText} → {CurrentText}" + (row.MbPerDay is { } rate ? $" · 日均 {AnalysisFormat.MbPerDay(rate)}" : "")
            : row.PrevBytes < 0
                ? $"上次无记录 · 现在 {CurrentText}"
                : $"现在 {CurrentText}";
    }

    public GrowthLocationRow Row { get; }
    public string Label => Row.Label;
    public string Path { get; }
    public string PrevText { get; }
    public string CurrentText { get; }
    public string FlowText { get; }
    public bool HasDelta { get; }
    public string DeltaText { get; }
    public bool IsGrowth { get; }
    public bool IsShrink { get; }
    public bool Exceeds { get; }

    /// <summary>把位置标签还原成实际路径，方便对照（标签沿用 growth-baseline.ps1 的约定）。</summary>
    private static string GrowthPathOf(string label)
    {
        foreach ((string name, string pathOrToken) in GrowthAnalysis.BaselineTargets)
        {
            if (name != label) continue;
            if (pathOrToken.Contains('%')) return Environment.ExpandEnvironmentVariables(pathOrToken);
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "*", "LocalCache");
        }
        return label;
    }
}

internal sealed record RecentFileView(long Bytes, DateTime LastWrite, string Path)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText { get; } = SizeFormat.Adaptive(Bytes);
    public string DateText { get; } = LastWrite == DateTime.MinValue ? "时间未知" : SizeFormat.ShortDate(LastWrite);
}

internal sealed class AdviceView
{
    public AdviceView(string hint)
    {
        int split = hint.IndexOf('：');
        Title = split > 0 ? hint[..split] : "迁盘";
        Command = split > 0 ? hint[(split + 1)..] : hint;
    }

    public string Title { get; }
    public string Command { get; }
}

internal sealed class GrowthPageModel : AnalysisPageModel<GrowthAnalysis>
{
    private static readonly int[] DayChoices = [7, 14, 30];

    private int _daysIndex = Array.IndexOf(DayChoices, 7);
    private BaselineData? _stored;
    private bool _hasReport;
    private int _searchedDays;

    public GrowthPageModel(AppServices services)
        : base(new GrowthAnalysis(), services, "增长诊断进行中，可取消后再离开本页")
    {
        DaysLabels = DayChoices.Select(days => $"最近 {days} 天").ToArray();
        CaptureCommand = Command(_ => RunBaselineAsync(Model.CaptureBaselineAsync));
        AnalyzeCommand = Command(_ => RunBaselineAsync(Model.AnalyzeAsync));
        RecentCommand = Command(_ => RunRecentAsync());
        Model.Locations.CollectionChanged += (_, _) => OnUi(SyncLocations);
        Model.RecentFiles.CollectionChanged += (_, _) => OnUi(SyncRecent);
        RefreshStored();
        SyncLocations();
        SyncRecent();
    }

    public RangeObservableCollection<GrowthRowView> Rows { get; } = new();
    public RangeObservableCollection<AdviceView> Advice { get; } = new();
    public RangeObservableCollection<RecentFileView> RecentFiles { get; } = new();
    public string[] DaysLabels { get; }

    public AsyncRelayCommand CaptureCommand { get; }
    public AsyncRelayCommand AnalyzeCommand { get; }
    public AsyncRelayCommand RecentCommand { get; }

    public int DaysIndex
    {
        get => _daysIndex;
        set
        {
            _daysIndex = value;
            if ((uint)value < (uint)DayChoices.Length) Model.RecentDays = DayChoices[value];
        }
    }

    public bool HasAnyBaseline => _stored is not null || Model.HasBaseline;
    public bool HasReport => _hasReport;
    public bool ShowsStart => !HasAnyBaseline && !HasReport && !IsBusy;
    public bool ShowsWaiting => HasAnyBaseline && !HasReport && !IsBusy;
    public bool ShowsWorking => IsBusy && !HasReport;
    public bool ShowsCompare => HasAnyBaseline && !ShowsStart;
    public bool HasAdvice => Advice.Count > 0;
    public bool HasNoAdvice => Advice.Count == 0;
    public bool RecentSearched => _searchedDays > 0;
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public bool ShowsRecentStart => !RecentSearched && !IsBusy;
    public bool ShowsNoRecent => RecentSearched && !HasRecentFiles && !IsBusy;

    public string FreeAfterText => Model.FreeAfter > 0 ? SizeFormat.Adaptive(Model.FreeAfter) : "—";
    public string FreeFlowText => Model.FreeBefore > 0 ? $"{SizeFormat.Adaptive(Model.FreeBefore)} → {FreeAfterText}" : "没有可对比的上次记录";
    public string FreeChangeText => Model.FreeDelta is { } delta ? $"可用空间较基线 {AnalysisFormat.Signed(delta)}" : "首次运行";

    public string ReportNote => Model.BaselineTime is { } at
        ? $"基线 {SizeFormat.ShortDate(at)} · 间隔 {Model.IntervalDays.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} 天"
        : "首次运行：这次的测量已记为基线，下次对比会显示各位置的增量";

    public string WaitingTitle => _stored is { } stored ? $"基线建立于 {SizeFormat.ShortDate(stored.CapturedAt)}" : "基线已建立";

    public string WaitingText => _stored is { } stored ? WaitingNote(DateTime.Now - stored.CapturedAt) : "点「对比分析」查看各位置的增长。";

    public string RecentTitle => _searchedDays > 0 ? $"最近 {_searchedDays} 天写入的大文件" : "最近大文件";

    protected override bool ReadIsBusy() => Model.IsBusy;
    protected override string ReadStatus() => Model.StatusText;
    protected override string? ReadError() => Model.LastError;
    protected override void CancelModel() => Model.Cancel();

    protected override void OnModelChanged(string? property)
    {
        if (property == nameof(GrowthAnalysis.RelocationAdvice)) SyncAdvice(Model.RelocationAdvice);
    }

    protected override void RefreshDerived() => RaiseDerived();

    private static readonly string[] Derived =
    [
        nameof(HasAnyBaseline), nameof(HasReport), nameof(ShowsStart), nameof(ShowsWaiting), nameof(ShowsWorking),
        nameof(ShowsCompare), nameof(HasAdvice), nameof(HasNoAdvice), nameof(RecentSearched), nameof(HasRecentFiles),
        nameof(ShowsRecentStart), nameof(ShowsNoRecent), nameof(FreeAfterText), nameof(FreeFlowText), nameof(FreeChangeText),
        nameof(ReportNote), nameof(WaitingTitle), nameof(WaitingText), nameof(RecentTitle)
    ];

    private static string WaitingNote(TimeSpan age) => age.TotalDays < 1
        ? "距现在不到一天，对比时间隔按 0.5 天计算；过几天再对比会更准。"
        : $"距现在 {Math.Floor(age.TotalDays)} 天，点「对比分析」查看这段时间各位置的增长。";

    private async Task RunBaselineAsync(Func<Task> operation)
    {
        await operation();
        // 模型先把忙状态清掉、再落盘新基线；这里等整段结束后才读，免得读到旧基线
        RefreshStored();
    }

    private async Task RunRecentAsync()
    {
        _searchedDays = Model.RecentDays;
        await Model.FindRecentBigFilesAsync();
    }

    private void RefreshStored()
    {
        // 模型只在采集/对比后才知道有没有基线，页面打开时要自己读一次
        try
        {
            _stored = GrowthAnalysis.LoadBaseline();
        }
        catch (Exception ex)
        {
            FailPage("读取增长基线失败：" + ex.Message);
        }
    }

    private void SyncLocations()
    {
        Rows.ReplaceAll(Model.Locations.Select(row => new GrowthRowView(row)));
        if (Model.Locations.Count > 0) _hasReport = true;
        SyncAdvice(Model.RelocationAdvice);
        RaiseDerived();
    }

    private void SyncRecent()
    {
        RecentFiles.ReplaceAll(Model.RecentFiles.Select(file => new RecentFileView(file.Bytes, file.LastWrite, file.Path)));
        SyncAdvice(Model.RelocationAdvice);
        RaiseDerived();
    }

    private void SyncAdvice(System.Collections.Generic.IReadOnlyList<string> hints) =>
        Advice.ReplaceAll(hints.Select(hint => new AdviceView(hint)));

    private void RaiseDerived()
    {
        foreach (string name in Derived) OnPropertyChanged(name);
    }
}

[AppPage(AppPage.Growth)]
public sealed partial class GrowthPage : UserControl, IAppPage
{
    private readonly GrowthPageModel _vm;

    public GrowthPage(AppServices services)
    {
        _vm = new GrowthPageModel(services);
        InitializeComponent();
        DataContext = _vm;
    }

    public object ViewModel => _vm;
    public UIElement View => this;
}
