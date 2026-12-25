using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Threading;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Views.Pages;

/// <summary>三个分析页共用的数字格式；体积一律走 SizeFormat，不在界面层另写体积口径。</summary>
internal static class AnalysisFormat
{
    public static string Percent(double share) => share < 0.001
        ? "<0.1%"
        : share < 0.1
            ? share.ToString("P1", CultureInfo.InvariantCulture)
            : share.ToString("P0", CultureInfo.InvariantCulture);

    public static string Signed(long bytes) => bytes switch
    {
        > 0 => "+" + SizeFormat.Adaptive(bytes),
        < 0 => "-" + SizeFormat.Adaptive(-bytes),
        _ => SizeFormat.Adaptive(0)
    };

    public static string MbPerDay(double mbPerDay) =>
        mbPerDay.ToString("0.#", CultureInfo.InvariantCulture) + " MB/天";
}

/// <summary>
/// 分析页的界面数据上下文：包住一个分析模型，把模型在后台线程发出的通知转回界面线程，
/// 并实现 IPageGuard（忙时拦截离开）。模型本身是 internal 且不实现 IPageGuard。
/// </summary>
internal abstract class AnalysisPageModel<TModel> : ObservableObject, IPageGuard
    where TModel : INotifyPropertyChanged
{
    private readonly System.Collections.Generic.List<AsyncRelayCommand> _commands = [];
    private string? _pageError;

    protected AnalysisPageModel(TModel model, AppServices services, string busyReason)
    {
        Model = model;
        Services = services;
        BusyReason = busyReason;
        UiDispatcher = Dispatcher.CurrentDispatcher;
        CancelCommand = new RelayCommand(CancelModel, () => IsBusy);
        model.PropertyChanged += OnModelPropertyChanged;
    }

    public TModel Model { get; }
    public AppServices Services { get; }
    protected string BusyReason { get; }
    protected Dispatcher UiDispatcher { get; }
    public RelayCommand CancelCommand { get; }

    public bool IsBusy => ReadIsBusy();
    public string StatusText => _pageError ?? ReadStatus();
    public string? ErrorText => _pageError;
    public bool HasError => _pageError is not null;
    public string? LeaveBlockedReason => IsBusy ? BusyReason : null;

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    protected abstract bool ReadIsBusy();
    protected abstract string ReadStatus();
    protected abstract string? ReadError();
    protected abstract void CancelModel();

    protected virtual void OnModelChanged(string? property)
    {
    }

    protected virtual void RefreshDerived()
    {
    }

    /// <summary>建一个页面级异步命令：忙时自动禁用，失败转成页面内联错误而不是带崩界面。</summary>
    protected AsyncRelayCommand Command(Func<System.Threading.CancellationToken, Task> run, Func<bool>? canExecute = null)
    {
        var command = new AsyncRelayCommand(run, () => !IsBusy && (canExecute?.Invoke() ?? true));
        command.Failed += ex => OnUi(() => FailPage(ex.Message));
        _commands.Add(command);
        return command;
    }

    protected void FailPage(string message)
    {
        _pageError = message;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    protected void Raise(string propertyName) => OnPropertyChanged(propertyName);

    protected void OnUi(Action action)
    {
        if (UiDispatcher.CheckAccess()) action();
        else UiDispatcher.BeginInvoke(action);
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!UiDispatcher.CheckAccess())
        {
            UiDispatcher.BeginInvoke(() => OnModelPropertyChanged(sender, e));
            return;
        }

        string? name = e.PropertyName;
        try
        {
            if (name == "LastError")
            {
                // 模型的错误原样搬到页面上，和页面级错误共用一个位置；模型开始新操作时一并清掉
                _pageError = ReadError();
                OnPropertyChanged(nameof(ErrorText));
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(StatusText));
            }
            else if (name is "IsBusy" or "StatusText")
            {
                OnPropertyChanged(name);
                if (name == "IsBusy") OnPropertyChanged(nameof(LeaveBlockedReason));
            }

            OnModelChanged(name);
            RefreshDerived();
            CancelCommand.RaiseCanExecuteChanged();
            foreach (AsyncRelayCommand command in _commands) command.RaiseCanExecuteChanged();
        }
        catch (Exception ex)
        {
            FailPage("界面更新失败：" + ex.Message);
        }
    }
}
