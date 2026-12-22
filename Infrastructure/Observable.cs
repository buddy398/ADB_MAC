using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Threading;

namespace AdbDeck.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>
/// 버튼의 활성/비활성을 다시 계산하게 하는 신호.
/// WPF 는 입력이 있을 때마다 알아서 다시 묻지만 Avalonia 는 그렇지 않아서,
/// 실행 가능 여부가 바뀌는 곳에서 직접 <see cref="Invalidate"/> 를 부른다.
/// </summary>
public static class CommandRefresh
{
    public static event EventHandler? Requested;

    public static void Invalidate()
    {
        if (Dispatcher.UIThread.CheckAccess()) Requested?.Invoke(null, EventArgs.Empty);
        else Dispatcher.UIThread.Post(() => Requested?.Invoke(null, EventArgs.Empty));
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandRefresh.Requested += value;
        remove => CommandRefresh.Requested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

/// <summary>비동기 작업용 커맨드. 실행 중에는 다시 실행되지 않는다.</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private readonly bool _allowConcurrent;
    private int _running;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null, bool allowConcurrent = false)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute(), allowConcurrent) { }

    public AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null, bool allowConcurrent = false)
    {
        _execute = execute;
        _canExecute = canExecute;
        _allowConcurrent = allowConcurrent;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandRefresh.Requested += value;
        remove => CommandRefresh.Requested -= value;
    }

    public bool CanExecute(object? parameter)
        => (_allowConcurrent || _running == 0) && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        _running++;
        // 동시에 여러 번 눌러도 되는 커맨드는 버튼 상태가 바뀌지 않으므로 다시 계산할 필요가 없다.
        if (!_allowConcurrent) CommandRefresh.Invalidate();
        try
        {
            await _execute(parameter);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.ReportError(ex);
        }
        finally
        {
            _running--;
            if (!_allowConcurrent) CommandRefresh.Invalidate();
        }
    }
}
