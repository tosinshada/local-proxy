using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;

namespace LocalApiProxy.App;

public partial class MainWindow : Window
{
    private readonly IProxySessions sessions;
    private readonly DispatcherTimer timer;
    private bool allowClose;
    private bool closing;
    private Task initialization = Task.CompletedTask;

    public MainWindow(MainViewModel model, IProxySessions sessions)
    {
        InitializeComponent();
        DataContext = model;
        this.sessions = sessions;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
            (_, _) => model.RefreshLive(), Dispatcher);
        Loaded += async (_, _) =>
        {
            if (closing) return;
            initialization = model.InitializeAsync();
            await initialization;
        };
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        timer.Stop();
        try
        {
            await initialization;
            await ((MainViewModel)DataContext).WaitForIdleAsync();
            await sessions.DisposeAsync();
        }
        catch (Exception error)
        {
            MessageBox.Show(MainViewModel.FriendlyError(error), "Closing Local API Proxy");
        }
        finally
        {
            allowClose = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}
