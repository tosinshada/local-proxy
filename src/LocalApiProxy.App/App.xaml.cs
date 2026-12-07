using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Engine;
using LocalApiProxy.Persistence;

namespace LocalApiProxy.App;

public partial class App : Application
{
    private readonly CancellationTokenSource exiting = new();
    private EventWaitHandle? activation;
    private LocalCertificateManager? certificates;
    private SqliteDatabase? database;
    private FileStream? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var path = SqliteDatabase.DefaultPath;
            if (e.Args.Length != 0)
            {
                if (e.Args is not ["--database", var supplied])
                    throw new ArgumentException("Expected --database <path>.");
                path = Path.GetFullPath(supplied);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var identity = WindowsIdentity.GetCurrent();
            var hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant() + identity.User!.Value)));
            var eventName = "Local\\LocalApiProxy-" + hash;
            try
            {
                instance = new FileStream(path + ".instance.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException)
            {
                try
                {
                    using var existing = EventWaitHandle.OpenExisting(eventName);
                    existing.Set();
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    MessageBox.Show(
                        "These settings are in use by another host. Stop the command-line host before opening the desktop app.",
                        "Local API Proxy");
                }

                Shutdown();
                return;
            }

            activation = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            database = new SqliteDatabase(path);
            var store = new ProfileStore(database);
            certificates = new LocalCertificateManager(new WindowsCertificateRepository(), store);
            var sessions = new ProxySessionManager(store, certificates);
            var model = new MainViewModel(store, sessions, certificates, new DesktopInteraction(),
                file => database.BackupAsync(file));
            MainWindow = new MainWindow(model, sessions);
            MainWindow.Show();
            _ = Task.Run(() =>
            {
                while (WaitHandle.WaitAny([activation, exiting.Token.WaitHandle]) == 0)
                    Dispatcher.Invoke(() =>
                    {
                        if (MainWindow.WindowState == WindowState.Minimized)
                            MainWindow.WindowState = WindowState.Normal;
                        MainWindow.Activate();
                    });
            });
        }
        catch (Exception error)
        {
            MessageBox.Show(MainViewModel.FriendlyError(error), "Local API Proxy", MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting.Cancel();
        // The window drains sessions before closing; no database operation is still in flight.
        certificates?.Dispose();
        database?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
