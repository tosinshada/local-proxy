using Velopack;

namespace LocalApiProxy.App;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Must run first: during install, update and uninstall Velopack starts the app with --veloapp-*
        // arguments, and Run() handles those and exits before any window, lock file or database is opened.
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
