using System.Globalization;
using System.Security.Cryptography;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using LocalApiProxy.Persistence;
using Microsoft.Data.Sqlite;

namespace LocalApiProxy.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var arguments = args.ToList();
        if (arguments.Count == 0 || arguments.Contains("--help"))
        {
            PrintHelp();
            return 0;
        }

        try
        {
            var databasePath = TakeOption(arguments, "--database") ?? SqliteDatabase.DefaultPath;
            if (arguments.Count == 0) throw new ArgumentException("A command is required.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
            // All commands share the same per-database instance lock, including certificate changes.
            using var instance = new FileStream(Path.GetFullPath(databasePath) + ".instance.lock",
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync();
            var store = new ProfileStore(database);
            using var certificates = new LocalCertificateManager(new WindowsCertificateRepository(), store);
            switch (arguments[0])
            {
                case "profiles": return await ProfilesAsync(arguments.Skip(1).ToList(), store);
                case "certificate": return await CertificateAsync(arguments.Skip(1).ToArray(), certificates);
                case "database" when arguments.Count == 3 && arguments[1] == "backup":
                    await database.BackupAsync(arguments[2]);
                    Console.WriteLine("Database backup created.");
                    return 0;
                case "run":
                    await RunAsync(arguments.Skip(1).ToArray(), store, certificates);
                    return 0;
                default: throw new ArgumentException("Unknown command. Use --help.");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Upstream URLs and low-level exceptions can carry secrets. Diagnostic categories are safe by default.
            Console.Error.WriteLine(exception switch
            {
                UserFacingException safe => $"{safe.Code}: {safe.Message}",
                ArgumentException or FormatException =>
                    "Invalid arguments or profile settings. Check --help and docs/usage.md.",
                IOException =>
                    "File, instance, or port operation failed. Ensure the app is stopped and the path/port is available.",
                SqliteException => "SQLite operation failed. Preserve the database; see docs/troubleshooting.md.",
                CryptographicException =>
                    "Windows certificate operation failed. Trust may have been declined or blocked by policy.",
                InvalidOperationException =>
                    "Operation is unavailable for the current database, certificate, or session state. See docs/troubleshooting.md.",
                _ => $"Operation failed ({exception.GetType().Name}). See docs/troubleshooting.md."
            });
            return 1;
        }
    }

    private static async Task<int> ProfilesAsync(List<string> args, ProfileStore store)
    {
        if (args.Count == 0) throw new ArgumentException("A profile command is required.");
        switch (args[0])
        {
            case "list" when args.Count == 1:
                foreach (var savedProfile in await store.ListAsync())
                    Console.WriteLine(
                        $"{savedProfile.Id}  {savedProfile.Name}  {savedProfile.Protocol}  {savedProfile.PortMode}  last-port={savedProfile.LastPort}");
                return 0;
            case "add" when args.Count >= 3:
                var name = args[1];
                var upstream = args[2];
                args.RemoveRange(0, 3);
                var port = TakeOption(args, "--port");
                var http = args.Remove("--http");
                var autostart = args.Remove("--autostart");
                var origins = new List<string>();
                string? origin;
                while ((origin = TakeOption(args, "--origin")) is not null) origins.Add(origin);
                if (args.Count > 0) throw new ArgumentException("Unknown profile option.");
                var profile = new ProxyProfile
                {
                    Name = name,
                    UpstreamBaseUrl = upstream,
                    Protocol = http ? LocalProtocol.Http : LocalProtocol.Https,
                    PortMode = port is null ? PortMode.Automatic : PortMode.Fixed,
                    PreferredPort = port is null ? null : int.Parse(port, CultureInfo.InvariantCulture),
                    AutoStart = autostart,
                    AllowedOrigins = origins
                };
                await store.SaveAsync(profile);
                Console.WriteLine($"Saved profile {profile.Id}");
                return 0;
            case "delete" when args.Count == 2:
                await store.DeleteAsync(Guid.Parse(args[1]));
                Console.WriteLine("Profile deleted.");
                return 0;
            default: throw new ArgumentException("Invalid profile command.");
        }
    }

    private static async Task<int> CertificateAsync(string[] args, LocalCertificateManager certificates)
    {
        if (args is ["export", var selectedThumbprint, var path])
        {
            var pem = await certificates.ExportPublicPemAsync(selectedThumbprint);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using var writer = new StreamWriter(output);
            await writer.WriteAsync(pem);
            Console.WriteLine("Public certificate exported. No private key was included.");
            return 0;
        }

        var info = args switch
        {
            ["status"] => await certificates.InspectAsync(),
            ["create"] => await certificates.CreateOrRenewAsync(),
            ["trust", var thumbprint] => await certificates.TrustAsync(thumbprint),
            ["remove", var thumbprint] => await RemoveAsync(thumbprint),
            _ => throw new ArgumentException("Invalid certificate command.")
        };
        Console.WriteLine($"Certificate: {info.Status}; thumbprint={info.Thumbprint}; expires-UTC={info.ExpiresUtc:O}");
        return 0;

        async Task<CertificateInfo> RemoveAsync(string thumbprint)
        {
            await certificates.RemoveAsync(thumbprint);
            return await certificates.InspectAsync();
        }
    }

    private static async Task RunAsync(string[] requested, ProfileStore store, ILocalCertificateProvider certificates)
    {
        var profiles = await store.ListAsync();
        var selected = requested switch
        {
            ["--all"] => profiles,
            [] => profiles.Where(x => x.AutoStart).ToArray(),
            _ => requested.Select(value => Guid.Parse(value)).Select(id => profiles.Single(x => x.Id == id)).ToArray()
        };
        if (selected.Count == 0) throw new InvalidOperationException("No profiles selected.");
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            await using var manager = new ProxySessionManager(store, certificates);
            foreach (var profile in selected)
            {
                var session = await manager.StartAsync(profile, stop.Token);
                Console.WriteLine(
                    $"{profile.Id}  {session.State}  {session.LocalEndpoint}  {session.PersistenceWarning}");
            }

            Console.WriteLine("Proxy listeners are running. Press Ctrl+C to stop.");
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static string? TakeOption(List<string> args, string key)
    {
        var index = args.IndexOf(key);
        if (index < 0) return null;
        if (index + 1 == args.Count) throw new ArgumentException("Option needs a value.");
        var value = args[index + 1];
        args.RemoveRange(index, 2);
        return value;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
                          LocalApiProxy — milestones 1–3 headless host

                          profiles add <name> <upstream-url> [--http] [--port N] [--autostart] [--origin URL]
                          profiles list
                          profiles delete <profile-id>
                          run <profile-id> [<profile-id> ...] | run --all | run (autostart profiles)
                          certificate status
                          certificate create                     Creates/renews; does not establish trust
                          certificate trust <thumbprint>          Explicitly changes current-user Windows trust
                          certificate export <thumbprint> <path>  Exports only the public certificate as PEM
                          certificate remove <thumbprint>         Removes only an app-owned certificate
                          database backup <new-file-path>

                          Global option: --database <path> (default: current-user LocalAppData/LocalApiProxy)
                          HTTPS is default. HTTP requires --http. Full WPF interface is milestone 4.
                          """);
    }
}
