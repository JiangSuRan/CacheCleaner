using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using CacheCleaner.Controls;
using CacheCleaner.Infrastructure;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Presentation.Settings;

internal sealed record RetentionOption(int Days, string Label)
{
    public override string ToString() => Label;
}

// 设置页的页面级模型：草稿式——打开时拷入、点保存才写回；主题切换立即生效，不进草稿。
internal sealed class SettingsPageModel : ObservableObject, IPageGuard
{
    private static readonly int[] RetentionDays = [0, 1, 3, 7, 14, 30];

    private readonly AppServices _services;
    private Snapshot _saved = Snapshot.Capture();

    private IReadOnlyList<RetentionOption> _retentionOptions = [];
    private RetentionOption _selectedRetention = new(1, "1 天（默认）");
    private bool _enableRebootDelete;
    private bool _enableWinapp2;
    private bool _previewMode;
    private string _exclusionInput = "";
    private bool _hasMessage;
    private MessageKind _messageKind;
    private string _messageTitle = "";
    private string _messageDetail = "";
    private string _winapp2StatusText = "";
    private string _winapp2FileDateText = "";

    private RelayCommand? _saveCommand;
    private RelayCommand? _discardCommand;
    private RelayCommand? _addExclusionCommand;
    private RelayCommand? _removeExclusionCommand;
    private RelayCommand? _openLogsCommand;
    private RelayCommand? _openConfigCommand;
    private ICommand? _browseExclusionCommand;
    private ICommand? _importWinapp2Command;

    public SettingsPageModel(AppServices services)
    {
        _services = services;
        ExcludedPaths.CollectionChanged += (_, _) => RefreshDirty();
        Reload();
    }

    public ObservableCollection<string> ExcludedPaths { get; } = [];

    public IReadOnlyList<RetentionOption> RetentionOptions
    {
        get => _retentionOptions;
        private set => SetProperty(ref _retentionOptions, value);
    }

    public RetentionOption SelectedRetention
    {
        get => _selectedRetention;
        set
        {
            // 选项列表换掉时下拉框会先把空值推回来，这时保留原值
            if (value is null || !SetProperty(ref _selectedRetention, value)) return;
            RefreshDirty();
        }
    }

    public bool EnableRebootDelete
    {
        get => _enableRebootDelete;
        set
        {
            if (!SetProperty(ref _enableRebootDelete, value)) return;
            RefreshDirty();
        }
    }

    public bool EnableWinapp2
    {
        get => _enableWinapp2;
        set
        {
            if (!SetProperty(ref _enableWinapp2, value)) return;
            RefreshDirty();
        }
    }

    /// <summary>外观项即时生效、立即保存，不进「未保存的设置」快照。</summary>
    public bool ShowIllustration
    {
        get => AppSettings.ShowIllustration;
        set
        {
            if (value == AppSettings.ShowIllustration) return;
            AppSettings.SetIllustration(value);
            OnPropertyChanged();
        }
    }

    public bool PreviewMode
    {
        get => _previewMode;
        set
        {
            if (!SetProperty(ref _previewMode, value)) return;
            RefreshDirty();
        }
    }

    public string ExclusionInput
    {
        get => _exclusionInput;
        set
        {
            if (!SetProperty(ref _exclusionInput, value)) return;
            ClearMessage();
            _addExclusionCommand?.RaiseCanExecuteChanged();
        }
    }

    public bool HasMessage { get => _hasMessage; private set => SetProperty(ref _hasMessage, value); }
    public MessageKind MessageKind { get => _messageKind; private set => SetProperty(ref _messageKind, value); }
    public string MessageTitle { get => _messageTitle; private set => SetProperty(ref _messageTitle, value); }
    public string MessageDetail { get => _messageDetail; private set => SetProperty(ref _messageDetail, value); }

    public bool IsDirty => !Current().SameAs(_saved);

    public string ChangeStatusText => IsDirty ? "有未保存的更改" : "所有更改已保存";

    public bool HasExclusions => ExcludedPaths.Count > 0;
    public bool HasNoExclusions => ExcludedPaths.Count == 0;

    public int ThemeIndex { get; } = ThemeManager.Mode switch
    {
        AppTheme.Dark => 2,
        AppTheme.System => 0,
        _ => 1
    };

    public string ThemeDescription => ThemeManager.Mode switch
    {
        AppTheme.System => "跟随系统 · 当前为" + (ThemeManager.IsDark ? "深色" : "浅色"),
        AppTheme.Dark => "始终使用深色",
        _ => "始终使用浅色"
    };

    public string RulesVersionText => "v" + (typeof(SettingsPageModel).Assembly.GetName().Version?.ToString(3) ?? "?");
    public string RuleCountText => $"{CleaningRules.All.Count} 条";
    public string Winapp2StatusText { get => _winapp2StatusText; private set => SetProperty(ref _winapp2StatusText, value); }
    public string Winapp2FileDateText { get => _winapp2FileDateText; private set => SetProperty(ref _winapp2FileDateText, value); }
    public string LogDirText => CleanLog.LogDir;
    public string ConfigDirText => AppSettings.DataDir;

    public RelayCommand SaveCommand => _saveCommand ??= new RelayCommand(() => Save(), () => IsDirty);
    public RelayCommand DiscardCommand => _discardCommand ??= new RelayCommand(Reload, () => IsDirty);
    public RelayCommand RemoveExclusionCommand => _removeExclusionCommand ??= new RelayCommand(RemoveExclusion);

    public RelayCommand AddExclusionCommand => _addExclusionCommand ??= new RelayCommand(
        AddExclusion, () => !string.IsNullOrWhiteSpace(ExclusionInput));

    public ICommand BrowseExclusionCommand => _browseExclusionCommand ??= new AsyncRelayCommand(async _ =>
    {
        string? folder = await _services.Dialogs.PickFolderAsync("选择要排除的文件夹");
        if (folder is null) return;
        ExclusionInput = folder;
        AddExclusion();
    });

    public ICommand ImportWinapp2Command => _importWinapp2Command ??= new AsyncRelayCommand(async _ =>
    {
        Winapp2ImportResult result = await _services.Dialogs.ImportWinapp2Async();
        if (result.Cancelled) return;
        if (result.Error is not null)
        {
            ShowError("规则没有导入", result.Error);
            return;
        }

        // 导入成功时服务已把「启用扩展」写盘，草稿与快照都以落盘值为准。
        EnableWinapp2 = AppSettings.EnableWinapp2;
        _saved = _saved with { Winapp2 = AppSettings.EnableWinapp2 };
        ClearMessage();
        RefreshWinapp2Status();
        RefreshDirty();
        _services.Toast.Show($"已导入 {result.ImportedCount} 条 Winapp2 规则，重新扫描后生效", ToastKind.Success);
    });

    public RelayCommand OpenLogsCommand => _openLogsCommand ??= new RelayCommand(() => OpenFolder(CleanLog.LogDir));
    public RelayCommand OpenConfigCommand => _openConfigCommand ??= new RelayCommand(() => OpenFolder(AppSettings.DataDir));

    // 0 跟随系统 / 1 浅色 / 2 深色：立即生效并记入设置，不经过草稿。
    public void SetTheme(int index)
    {
        var mode = index switch
        {
            0 => AppTheme.System,
            2 => AppTheme.Dark,
            _ => AppTheme.Light
        };
        if (mode == ThemeManager.Mode) return;
        ThemeManager.SetMode(mode);
        OnPropertyChanged(nameof(ThemeDescription));
    }

    // 丢弃草稿，从设置重新读入。
    public void Reload()
    {
        _saved = Snapshot.Capture();
        RetentionOptions = BuildRetentionOptions(_saved.RetentionDays);
        SelectedRetention = _retentionOptions.First(option => option.Days == _saved.RetentionDays);
        EnableRebootDelete = _saved.RebootDelete;
        EnableWinapp2 = _saved.Winapp2;
        PreviewMode = _saved.Preview;

        ExcludedPaths.Clear();
        foreach (string path in _saved.ExcludedPaths) ExcludedPaths.Add(path);
        ExclusionInput = "";

        ClearMessage();
        RefreshWinapp2Status();
        OnPropertyChanged(nameof(LogDirText));
        OnPropertyChanged(nameof(ConfigDirText));
        RefreshDirty();
    }

    // 写回设置并读回校验；失败时还原内存并内联报错，草稿保留。
    public bool Save()
    {
        if (!string.IsNullOrWhiteSpace(ExclusionInput))
        {
            ShowError("还有一条路径没处理", $"「{ExclusionInput.Trim()}」还没有加入排除列表。点「添加」加入，或清空输入框再保存。");
            return false;
        }

        Snapshot before = Snapshot.Capture();
        Current().Apply();
        AppSettings.Persist();
        if (!IsPersisted())
        {
            before.Apply();
            ShowError("设置没有保存成功", "无法写入配置目录里的 settings.json。请检查「配置目录」是否可写，然后重试。");
            return false;
        }

        _saved = Snapshot.Capture();
        _services.Clean.PreviewMode = AppSettings.PreviewMode;
        ClearMessage();
        RefreshDirty();
        _services.Toast.Show("设置已保存", ToastKind.Success);
        return true;
    }

    // 手动输入或选择的排除路径：返回失败原因，通过时 normalized 为归一化后的路径。
    public string? ValidateExclusion(string? input, out string normalized)
    {
        normalized = "";
        string path = input?.Trim() ?? "";
        if (path.Length == 0) return "请输入一个文件夹路径。";
        if (!Path.IsPathFullyQualified(path)) return "请输入从盘符或网络共享开始的完整路径。";

        try
        {
            normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return "这个路径的格式无法识别。";
        }

        string root = (Path.GetPathRoot(normalized) ?? "").TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
            return "不能排除整个盘符或共享根目录。";
        if (File.Exists(normalized)) return "只能排除文件夹，不能排除单个文件。";
        if (!Directory.Exists(normalized)) return "找不到这个文件夹。";
        if (ExcludedPaths.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            return "这个路径已经在排除列表里。";
        return null;
    }

    public string? LeaveBlockedReason => null;

    // 有未保存改动时先问用户：选「保存」则保存成功才离开，保存失败留在本页。
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsDirty) return true;
        switch (await _services.Dialogs.ConfirmUnsavedSettingsAsync())
        {
            case UnsavedChoice.Save:
                return Save();
            case UnsavedChoice.Discard:
                Reload();
                return true;
            default:
                return false;
        }
    }

    private Snapshot Current() => new(SelectedRetention.Days, EnableRebootDelete, EnableWinapp2, PreviewMode, [.. ExcludedPaths]);

    private static IReadOnlyList<RetentionOption> BuildRetentionOptions(int currentDays)
    {
        var options = RetentionDays
            .Select(days => new RetentionOption(days, days switch { 0 => "0 天（全部清理）", 1 => "1 天（默认）", _ => $"{days} 天" }))
            .ToList();
        if (!RetentionDays.Contains(currentDays)) options.Add(new RetentionOption(currentDays, $"{currentDays} 天"));
        return options;
    }

    private void AddExclusion()
    {
        string? error = ValidateExclusion(ExclusionInput, out string normalized);
        if (error is not null)
        {
            ShowError("没有加入排除列表", error);
            return;
        }

        int index = 0;
        while (index < ExcludedPaths.Count
               && string.Compare(ExcludedPaths[index], normalized, StringComparison.OrdinalIgnoreCase) < 0)
            index++;
        ExcludedPaths.Insert(index, normalized);
        ExclusionInput = "";
        ClearMessage();
    }

    private void RemoveExclusion(object? parameter)
    {
        if (parameter is string path && ExcludedPaths.Remove(path)) ClearMessage();
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("无法打开目录", ex.Message);
        }
    }

    // 只看有没有规则文件：解析两兆左右的 ini 要上百毫秒，不在页面打开时做。
    private void RefreshWinapp2Status()
    {
        string? file = Winapp2Importer.FindActiveFile();
        Winapp2StatusText = file is null ? "未导入" : "已导入";
        Winapp2FileDateText = file is null ? "" : File.GetLastWriteTime(file).ToString("yyyy-MM-dd");
    }

    private static bool IsPersisted()
    {
        try
        {
            var dto = JsonSerializer.Deserialize<PersistedSettings>(
                File.ReadAllText(Path.Combine(AppSettings.DataDir, "settings.json")));
            return dto is not null
                && dto.TempRetentionDays == AppSettings.TempRetentionDays
                && dto.EnableRebootDelete == AppSettings.EnableRebootDelete
                && dto.EnableWinapp2 == AppSettings.EnableWinapp2
                && dto.PreviewMode == AppSettings.PreviewMode
                && dto.ExcludedPaths is not null
                && dto.ExcludedPaths.Order(StringComparer.OrdinalIgnoreCase)
                    .SequenceEqual(AppSettings.ExcludedPaths.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private void RefreshDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ChangeStatusText));
        OnPropertyChanged(nameof(HasExclusions));
        OnPropertyChanged(nameof(HasNoExclusions));
        _saveCommand?.RaiseCanExecuteChanged();
        _discardCommand?.RaiseCanExecuteChanged();
    }

    private void ShowError(string title, string detail)
    {
        MessageKind = MessageKind.Error;
        MessageTitle = title;
        MessageDetail = detail;
        HasMessage = true;
    }

    private void ClearMessage() => HasMessage = false;

    private sealed record PersistedSettings(
        bool PreviewMode,
        int? TempRetentionDays,
        bool? EnableRebootDelete,
        bool? EnableWinapp2,
        List<string>? ExcludedPaths);

    // 一份设置值：草稿、已保存快照与内存里的 AppSettings 之间来回拷贝。
    private sealed record Snapshot(
        int RetentionDays,
        bool RebootDelete,
        bool Winapp2,
        bool Preview,
        IReadOnlyList<string> ExcludedPaths)
    {
        public static Snapshot Capture() => new(
            AppSettings.TempRetentionDays,
            AppSettings.EnableRebootDelete,
            AppSettings.EnableWinapp2,
            AppSettings.PreviewMode,
            [.. AppSettings.ExcludedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)]);

        public void Apply()
        {
            AppSettings.TempRetentionDays = RetentionDays;
            AppSettings.EnableRebootDelete = RebootDelete;
            AppSettings.EnableWinapp2 = Winapp2;
            AppSettings.PreviewMode = Preview;
            AppSettings.ExcludedPaths.Clear();
            foreach (string path in ExcludedPaths) AppSettings.ExcludedPaths.Add(path);
        }

        public bool SameAs(Snapshot other) =>
            RetentionDays == other.RetentionDays
            && RebootDelete == other.RebootDelete
            && Winapp2 == other.Winapp2
            && Preview == other.Preview
            && ExcludedPaths.SequenceEqual(other.ExcludedPaths, StringComparer.OrdinalIgnoreCase);
    }
}
