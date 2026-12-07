using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace LocalApiProxy.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    protected void Notify([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class AsyncCommand(Func<Task> action, Func<bool> canExecute, Action<Exception> onError) : ICommand
{
    private bool executing;
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return !executing && canExecute();
    }

    public async void Execute(object? parameter)
    {
        await ExecuteAsync();
    }

    public async Task ExecuteAsync()
    {
        if (!CanExecute(null)) return;
        executing = true;
        Refresh();
        try
        {
            await action();
        }
        catch (Exception error)
        {
            onError(error);
        }
        finally
        {
            executing = false;
            Refresh();
        }
    }

    public void Refresh()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
