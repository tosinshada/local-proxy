using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;
using Xunit;

namespace LocalApiProxy.App.Tests;

public sealed class WindowTests
{
    private static readonly Lazy<Dispatcher> WpfDispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                application.Resources.MergedDictionaries.Add(new ResourceDictionary
                    { Source = new Uri("pack://application:,,,/LocalApiProxy.App;component/Styles.xaml") });
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    [Fact]
    public async Task RendersWorkspaceAndEditorWithoutBindingErrorsAndClosesSessions()
    {
        await OnWpfThread(async () =>
        {
            var bindingErrors = new BindingErrors();
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            var store = new MemoryProfiles();
            var profile = new ProxyProfile
            {
                Name = "Loans · development", UpstreamBaseUrl = "https://api.example.com/v1",
                Protocol = LocalProtocol.Http, AutoStart = true
            };
            store.Profiles.Add(profile);
            var sessions = new FakeSessions();
            var model = new MainViewModel(store, sessions, new FakeCertificates(), new FakeInteraction(),
                _ => Task.CompletedTask);
            var window = new MainWindow(model, sessions)
            {
                Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false
            };
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(model.IsReady);
                Assert.Equal("Running", model.Selected!.State);
                Render((FrameworkElement)window.Content, "desktop-workspace.png");
                ((TabControl)window.FindName("WorkspaceTabs")).SelectedIndex = 1;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Render((FrameworkElement)window.Content, "desktop-https.png");
                var editor = new ProfileEditorWindow(new ProfileEditorViewModel(
                    profile with { LocalCorsEnabled = true, AllowedOrigins = ["http://localhost:5173"] },
                    [profile]))
                {
                    Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowInTaskbar = false
                };
                editor.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Render((FrameworkElement)editor.Content, "desktop-editor.png");
                foreach (var expander in Children<Expander>(editor)) expander.IsExpanded = true;
                ((ScrollViewer)editor.FindName("EditorScroll")).ScrollToEnd();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Render((FrameworkElement)editor.Content, "desktop-browser-settings.png");
                editor.Close();
                Assert.Empty(bindingErrors.Errors);
            }
            finally
            {
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            }

            Assert.Empty(sessions.State);
        });
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    private static void Render(FrameworkElement content, string filename)
    {
        content.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
            (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(244, 247, 251)), null, bounds);
            context.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.Fill }, null, bounds);
        }

        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.artifacts"));
        Directory.CreateDirectory(root);
        using var file = File.Create(Path.Combine(root, filename));
        encoder.Save(file);
    }

    private static Task OnWpfThread(Func<Task> action)
    {
        return WpfDispatcher.Value.InvokeAsync(action).Task.Unwrap();
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
            if (message is not null) Errors.Add(message);
        }

        public override void WriteLine(string? message)
        {
            if (message is not null) Errors.Add(message);
        }
    }
}
