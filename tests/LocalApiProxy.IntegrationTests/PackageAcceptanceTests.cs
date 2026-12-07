using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using LocalApiProxy.Core;
using LocalApiProxy.Persistence;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class PackageAcceptanceTests
{
    [PackageFact]
    public async Task ExtractedDesktopRunsWithBundledRuntimeAutostartsAProxyActivatesSingleInstanceAndExitsCleanly()
    {
        var package = Path.GetFullPath(Environment.GetEnvironmentVariable("LOCAL_API_PROXY_PACKAGE_DIR")!);
        using var directory = new TestDirectory();
        using var database = new SqliteDatabase(directory.DatabasePath);
        var store = new ProfileStore(database);
        await using var upstream = await TestUpstream.StartAsync();
        var profile = new ProxyProfile
        {
            Name = "Package acceptance", UpstreamBaseUrl = upstream.Address + "/mount", Protocol = LocalProtocol.Http,
            AutoStart = true
        };
        await store.SaveAsync(profile);
        var start = new ProcessStartInfo(Path.Combine(package, "LocalApiProxy.App.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--database");
        start.ArgumentList.Add(directory.DatabasePath);
        start.Environment["DOTNET_ROOT"] = Path.Combine(directory.Root, "no-shared-runtime");
        start.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        using var application = Process.Start(start)!;
        try
        {
            int? port = null;
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(20))
            {
                Assert.False(application.HasExited, "Packaged application exited during startup.");
                port = (await store.FindAsync(profile.Id))!.LastPort;
                if (port is not null) break;
                await Task.Delay(100);
            }

            Assert.NotNull(port);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var response = await client.GetAsync($"http://localhost:{port}/echo");
            response.EnsureSuccessStatusCode();
            application.Refresh();
            Assert.NotEqual(IntPtr.Zero, application.MainWindowHandle);
            var modules = application.Modules.Cast<ProcessModule>().ToArray();
            var coreclr = Assert.Single(modules,
                x => x.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase));
            var sqlite = Assert.Single(modules,
                x => x.ModuleName.Equals("e_sqlite3.dll", StringComparison.OrdinalIgnoreCase));
            Assert.StartsWith(package + Path.DirectorySeparatorChar, coreclr.FileName,
                StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(package + Path.DirectorySeparatorChar, sqlite.FileName,
                StringComparison.OrdinalIgnoreCase);
            using var second = Process.Start(start)!;
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, second.ExitCode);
            Assert.False(application.HasExited);
            Assert.True(application.CloseMainWindow());
            await application.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, application.ExitCode);
            using var reclaimed = new TcpListener(IPAddress.Loopback, port.Value);
            reclaimed.Start();
            var report = new
            {
                timestampUtc = DateTime.UtcNow,
                package,
                bundledRuntimeLoaded = coreclr.FileName,
                bundledSqliteLoaded = sqlite.FileName,
                autostartAndForwardingPassed = true,
                secondInstanceActivated = true,
                normalExitAndPortReleasePassed = true,
                note =
                    "Verified with DOTNET_ROOT pointing to an absent directory; not a clean-VM certification. No Windows trust installed."
            };
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.artifacts"));
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "package-validation.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            if (!application.HasExited)
            {
                application.Kill(true);
                await application.WaitForExitAsync();
            }
        }
    }

    private sealed class PackageFactAttribute : FactAttribute
    {
        public PackageFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("LOCAL_API_PROXY_PACKAGE_DIR") is null)
                Skip = "Run scripts/Test-Package.ps1 after publishing the portable release.";
        }
    }
}
