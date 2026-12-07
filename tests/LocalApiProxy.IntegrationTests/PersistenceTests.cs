using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using LocalApiProxy.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class PersistenceTests
{
    [Fact]
    public async Task ReadOnlyDatabaseRejectsAnEditAndKeepsPreviouslySavedProfiles()
    {
        using var directory = new TestDirectory();
        using var database = new SqliteDatabase(directory.DatabasePath);
        var store = new ProfileStore(database);
        var profile = new ProxyProfile { Name = "original", UpstreamBaseUrl = "https://api.example.com" };
        await store.SaveAsync(profile);
        File.SetAttributes(directory.DatabasePath,
            File.GetAttributes(directory.DatabasePath) | FileAttributes.ReadOnly);
        try
        {
            var failure =
                await Assert.ThrowsAsync<DbUpdateException>(() => store.SaveAsync(profile with { Name = "unsaved" }));
            Assert.Equal(8, Assert.IsType<SqliteException>(failure.InnerException).SqliteErrorCode);
        }
        finally
        {
            File.SetAttributes(directory.DatabasePath,
                File.GetAttributes(directory.DatabasePath) & ~FileAttributes.ReadOnly);
        }

        Assert.Equal("original", (await store.FindAsync(profile.Id))!.Name);
    }

    [Fact]
    public async Task ProfilesOriginsSettingsAndLastPortSurviveReopenAndDeletesCascade()
    {
        using var directory = new TestDirectory();
        var profile = new ProxyProfile
        {
            Name = "loans",
            UpstreamBaseUrl = "https://api.example.com/v1",
            PortMode = PortMode.Fixed,
            PreferredPort = 12490,
            AllowedOrigins = ["http://localhost:5173", "http://localhost:4200"],
            RewriteRedirects = true,
            ForwardedHeaders = true,
            AutoStart = true,
            ConnectTimeoutSeconds = 20,
            ActivityTimeoutSeconds = 300,
            MaxRequestBodyBytes = 10000,
            LocalCorsEnabled = true,
            AllowCredentials = true
        };
        using (var db = new SqliteDatabase(directory.DatabasePath))
        {
            var store = new ProfileStore(db);
            await store.SaveAsync(profile);
            await store.UpdateLastPortAsync(profile.Id, 12491);
            await store.SetCertificateThumbprintAsync("TEST-REFERENCE");
            await store.SaveAsync(profile with { Name = "edited", AllowedOrigins = ["http://localhost:5173"] });
        }

        using (var reopened = new SqliteDatabase(directory.DatabasePath))
        {
            var store = new ProfileStore(reopened);
            var loaded = Assert.Single(await store.ListAsync());
            Assert.Equal("edited", loaded.Name);
            Assert.Equal("https://api.example.com/v1/", loaded.UpstreamBaseUrl);
            Assert.Equal(12491, loaded.LastPort);
            Assert.Equal(12490, loaded.PreferredPort);
            Assert.True(loaded.AutoStart && loaded.RewriteRedirects && loaded.ForwardedHeaders &&
                        loaded.LocalCorsEnabled && loaded.AllowCredentials);
            Assert.Equal(300, loaded.ActivityTimeoutSeconds);
            Assert.Equal(20, loaded.ConnectTimeoutSeconds);
            Assert.Equal(10000, loaded.MaxRequestBodyBytes);
            Assert.Equal(DateTimeKind.Utc, loaded.CreatedUtc.Kind);
            Assert.Equal(["http://localhost:5173"], loaded.AllowedOrigins);
            Assert.Equal(profile.AllowedMethods, loaded.AllowedMethods);
            Assert.Equal(profile.AllowedRequestHeaders, loaded.AllowedRequestHeaders);
            Assert.Equal("TEST-REFERENCE", await store.GetCertificateThumbprintAsync());
            await store.DeleteAsync(profile.Id);
            using var context = reopened.CreateContext();
            context.Database.OpenConnection();
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT count(*) FROM ProfileAllowedOrigins";
            Assert.Equal(0L, command.ExecuteScalar());
        }
    }

    [Fact]
    public async Task UpgradePreservesProfilesAndCreatesConsistentBackup()
    {
        using var directory = new TestDirectory();
        var profile = new ProxyProfile { Name = "upgrade", UpstreamBaseUrl = "https://api.example.com" };
        using (var database = new SqliteDatabase(directory.DatabasePath))
        {
            await new ProfileStore(database).SaveAsync(profile);
            using var db = database.CreateContext();
            // Reproduce the first schema version with real data, then open it with the current app.
            db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().First());
        }

        string backup;
        using (var upgraded = new SqliteDatabase(directory.DatabasePath))
        {
            await upgraded.InitializeAsync();
            Assert.NotNull(await new ProfileStore(upgraded).FindAsync(profile.Id));
            backup = Assert.IsType<string>(upgraded.LastUpgradeBackup);
            Assert.True(File.Exists(backup));
            using var context = upgraded.CreateContext();
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
            Assert.False(context.Database.HasPendingModelChanges());
        }

        // Restore the SQLite-aware backup to another path and verify its data through migration again.
        var restored = Path.Combine(directory.Root, "restored.db");
        File.Copy(backup, restored);
        using var restore = new SqliteDatabase(restored);
        Assert.Equal(profile.Name, (await new ProfileStore(restore).FindAsync(profile.Id))!.Name);
    }

    [Fact]
    public async Task RejectsUnknownNewerMigrationAndInterruptedMigrationLock()
    {
        using var directory = new TestDirectory();
        using (var database = new SqliteDatabase(directory.DatabasePath))
        {
            await database.InitializeAsync();
            using var context = database.CreateContext();
            context.Database.ExecuteSqlRaw(
                "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('20990101000000_Future', '99.0')");
        }

        using (var newer = new SqliteDatabase(directory.DatabasePath))
        {
            await Assert.ThrowsAsync<UserFacingException>(() => newer.InitializeAsync());
        }

        using (var raw = new SqliteConnection($"Data Source={directory.DatabasePath};Pooling=False"))
        {
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText =
                "DELETE FROM __EFMigrationsHistory WHERE MigrationId='20990101000000_Future'; CREATE TABLE IF NOT EXISTS __EFMigrationsLock (Id INTEGER PRIMARY KEY, Timestamp TEXT); INSERT INTO __EFMigrationsLock VALUES (1, 'test');";
            command.ExecuteNonQuery();
        }

        using var interrupted = new SqliteDatabase(directory.DatabasePath);
        await Assert.ThrowsAsync<UserFacingException>(() => interrupted.InitializeAsync());
    }

    [Fact]
    public async Task ConcurrentSavesAndBackupDoNotLoseProfiles()
    {
        using var directory = new TestDirectory();
        using var database = new SqliteDatabase(directory.DatabasePath);
        var store = new ProfileStore(database);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => store.SaveAsync(new ProxyProfile
        {
            Name = "p" + i, UpstreamBaseUrl = "https://api.example.com", AllowedOrigins = ["http://localhost:5173"]
        })));
        var backup = Path.Combine(directory.Root, "snapshot.db");
        await database.BackupAsync(backup);
        using var snapshot = new SqliteDatabase(backup);
        Assert.Equal(20, (await new ProfileStore(snapshot).ListAsync()).Count);
        await Assert.ThrowsAsync<IOException>(() => database.BackupAsync(backup));
    }

    [Fact]
    public async Task CorruptDatabaseFailsWithoutResettingOrOverwritingIt()
    {
        using var directory = new TestDirectory();
        var bytes = "this is deliberately not a SQLite database"u8.ToArray();
        await File.WriteAllBytesAsync(directory.DatabasePath, bytes);
        using var database = new SqliteDatabase(directory.DatabasePath);
        await Assert.ThrowsAsync<SqliteException>(() => database.InitializeAsync());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(directory.DatabasePath));
    }

    [Fact]
    public async Task SessionRecordsItsBoundPortAndKeepsForwardingWhenPersistenceFails()
    {
        using var directory = new TestDirectory();
        using var database = new SqliteDatabase(directory.DatabasePath);
        var store = new ProfileStore(database);
        await using var upstream = await TestUpstream.StartAsync();
        var profile = new ProxyProfile
            { Name = "persist", UpstreamBaseUrl = upstream.Address + "/mount", Protocol = LocalProtocol.Http };
        await store.SaveAsync(profile);
        await using var proxy = new ProxySessionManager(store);
        var session = await proxy.StartAsync(profile);
        Assert.Equal(session.LocalEndpoint!.Port, (await store.FindAsync(profile.Id))!.LastPort);
        await store.DeleteAsync(profile.Id);
        await proxy.StopAsync(profile.Id);
        var running = await proxy.StartAsync(profile);
        Assert.Equal("LastPortNotSaved", running.PersistenceWarning);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var response = await client.GetAsync(running.LocalEndpoint + "echo");
        response.EnsureSuccessStatusCode();
    }
}

internal sealed class TestDirectory : IDisposable
{
    private static readonly string Parent = Path.Combine(AppContext.BaseDirectory, ".testdata");

    public TestDirectory()
    {
        Directory.CreateDirectory(Root);
    }

    public string Root { get; } = Path.Combine(Parent, Guid.NewGuid().ToString("N"));
    public string DatabasePath => Path.Combine(Root, "test.db");

    public void Dispose()
    {
        var path = Path.GetFullPath(Root);
        if (!path.StartsWith(Path.GetFullPath(Parent) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup escaped its directory.");
        Directory.Delete(path, true);
    }
}
