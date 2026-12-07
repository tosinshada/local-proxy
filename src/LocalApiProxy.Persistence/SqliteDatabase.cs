using LocalApiProxy.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalApiProxy.Persistence;

/// <summary>All synchronous SQLite I/O runs on workers; contexts are never shared.</summary>
public sealed class SqliteDatabase : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool initialized;

    public SqliteDatabase(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
    }

    public string DatabasePath { get; }
    public string? LastUpgradeBackup { get; private set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalApiProxy",
        "local-api-proxy.db");

    public void Dispose()
    {
        gate.Dispose();
    }

    public AppDbContext CreateContext()
    {
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true,
                DefaultTimeout = 5,
                Pooling = false
            }.ToString()).Options);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
                // Also excludes another process upgrading this database. A crash releases the handle.
                using var startupLock = new FileStream(DatabasePath + ".upgrade.lock", FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
                using var db = CreateContext();
                var applied = db.Database.GetAppliedMigrations().ToArray();
                var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
                if (known.Count == 0) throw new InvalidOperationException("No database migrations are packaged.");
                if (applied.Any(x => !known.Contains(x)))
                    throw new UserFacingException("DatabaseVersionMismatch",
                        "Database belongs to a newer or incompatible app version. Writes are blocked.");
                db.Database.OpenConnection();
                using (var check = db.Database.GetDbConnection().CreateCommand())
                {
                    check.CommandText =
                        "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='__EFMigrationsLock'";
                    if (Convert.ToInt32(check.ExecuteScalar()) != 0)
                    {
                        check.CommandText = "SELECT count(*) FROM __EFMigrationsLock";
                        if (Convert.ToInt32(check.ExecuteScalar()) != 0)
                            throw new UserFacingException("InterruptedMigration",
                                "An interrupted database migration needs recovery. Preserve the database and backup; see docs/troubleshooting.md.");
                    }
                }

                if (db.Database.GetPendingMigrations().Any())
                {
                    // An existing empty file needs no backup, but existing application data always does.
                    if (applied.Length > 0 || new FileInfo(DatabasePath).Length > 0)
                    {
                        LastUpgradeBackup = DatabasePath + ".backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") +
                                            "-" + Guid.NewGuid().ToString("N");
                        BackupCore(LastUpgradeBackup);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    db.Database.Migrate();
                }

                db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
            }, cancellationToken).ConfigureAwait(false);
            initialized = true;
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<T> ReadAsync<T>(Func<AppDbContext, T> operation, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var db = CreateContext();
            return operation(db);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task WriteAsync(Action<AppDbContext> operation, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var db = CreateContext();
                using var transaction = db.Database.BeginTransaction();
                operation(db);
                cancellationToken.ThrowIfCancellationRequested();
                db.SaveChanges();
                transaction.Commit();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task BackupAsync(string destination, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => BackupCore(destination), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private void BackupCore(string destination)
    {
        if (File.Exists(destination)) throw new IOException("Backup destination already exists.");
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.GetFullPath(destination), Pooling = false }.ToString());
        source.Open();
        target.Open();
        source.BackupDatabase(target);
    }
}
