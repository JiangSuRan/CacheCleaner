using System.Windows.Input;

namespace CacheCleaner.Presentation;

/// <summary>
/// 可取消的异步命令：执行期间 CanExecute 为 false，重复点击不会并发启动同一操作。
/// 未处理的异常通过 <see cref="Failed"/> 上报，不会带崩界面线程。
/// </summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<CancellationToken, Task> _execute;
    private readonly Func<bool>? _canExecute;
    private CancellationTokenSource? _cancellation;

    public AsyncRelayCommand(Func<CancellationToken, Task> execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public event Action<Exception>? Failed;

    public bool IsExecuting { get; private set; }

    public void Cancel() => _cancellation?.Cancel();

    public bool CanExecute(object? parameter) => !IsExecuting && (_canExecute?.Invoke() ?? true);

    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _ = RunAsync();
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    private async Task RunAsync()
    {
        var cancellation = _cancellation = new CancellationTokenSource();
        IsExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await _execute(cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }
        finally
        {
            _cancellation = null;
            cancellation.Dispose();
            IsExecuting = false;
            RaiseCanExecuteChanged();
        }
    }
}
