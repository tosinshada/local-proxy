using LocalApiProxy.Core;
using Microsoft.EntityFrameworkCore;

namespace LocalApiProxy.Persistence;

public sealed class ProfileStore(SqliteDatabase database) : IProfileStore, IAppSettingsStore
{
    public Task<string?> GetCertificateThumbprintAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(
            db => db.Settings.AsNoTracking().SingleOrDefault(x => x.Id == 1)?.CertificateThumbprint, cancellationToken);
    }

    public Task SetCertificateThumbprintAsync(string? thumbprint, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(db =>
        {
            var row = db.Settings.Find(1);
            if (row is null)
            {
                row = new SettingsEntity();
                db.Settings.Add(row);
            }

            row.CertificateThumbprint = thumbprint;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<ProxyProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyList<ProxyProfile>>(db => db.Profiles.AsNoTracking().Include(x => x.Origins)
            .OrderBy(x => x.CreatedUtc).ToList().Select(ToProfile).ToArray(), cancellationToken);
    }

    public Task<ProxyProfile?> FindAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(db => db.Profiles.AsNoTracking().Include(x => x.Origins)
            .SingleOrDefault(x => x.Id == id) is { } row
            ? ToProfile(row)
            : null, cancellationToken);
    }

    public Task SaveAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        profile = ProfileValidator.Validate(profile);
        return database.WriteAsync(db =>
        {
            var row = db.Profiles.Include(x => x.Origins).SingleOrDefault(x => x.Id == profile.Id);
            if (row is null)
            {
                row = new ProfileEntity { Id = profile.Id, CreatedUtc = DateTime.UtcNow };
                db.Profiles.Add(row);
            }

            row.Name = profile.Name;
            row.UpstreamBaseUrl = profile.UpstreamBaseUrl;
            row.Protocol = profile.Protocol;
            row.PortMode = profile.PortMode;
            row.PreferredPort = profile.PreferredPort;
            // LastPort is changed only by UpdateLastPortAsync, never a stale editor snapshot.
            row.AutoStart = profile.AutoStart;
            row.ConnectTimeoutSeconds = profile.ConnectTimeoutSeconds;
            row.ActivityTimeoutSeconds = profile.ActivityTimeoutSeconds;
            row.MaxRequestBodyBytes = profile.MaxRequestBodyBytes;
            row.RewriteRedirects = profile.RewriteRedirects;
            row.ForwardedHeaders = profile.ForwardedHeaders;
            row.LocalCorsEnabled = profile.LocalCorsEnabled;
            row.AllowCredentials = profile.AllowCredentials;
            row.AllowedMethods = string.Join(',', profile.AllowedMethods);
            row.AllowedRequestHeaders = string.Join(',', profile.AllowedRequestHeaders);
            row.ExposedResponseHeaders = string.Join(',', profile.ExposedResponseHeaders);
            row.UpdatedUtc = DateTime.UtcNow;
            var desired = profile.AllowedOrigins.ToHashSet(StringComparer.Ordinal);
            foreach (var old in row.Origins.Where(x => !desired.Contains(x.Origin)).ToArray()) db.Origins.Remove(old);
            foreach (var origin in desired.Except(row.Origins.Select(x => x.Origin)))
                row.Origins.Add(new OriginEntity { ProfileId = row.Id, Origin = origin });
        }, cancellationToken);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(db =>
        {
            var row = db.Profiles.Find(id);
            if (row is not null) db.Profiles.Remove(row);
        }, cancellationToken);
    }

    public Task UpdateLastPortAsync(Guid id, int port, CancellationToken cancellationToken = default)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return database.WriteAsync(db =>
        {
            var row = db.Profiles.Find(id) ?? throw new InvalidOperationException("Profile no longer exists.");
            row.LastPort = port;
        }, cancellationToken);
    }

    private static ProxyProfile ToProfile(ProfileEntity x)
    {
        return ProfileValidator.Validate(new ProxyProfile
        {
            Id = x.Id,
            Name = x.Name,
            UpstreamBaseUrl = x.UpstreamBaseUrl,
            Protocol = x.Protocol,
            PortMode = x.PortMode,
            PreferredPort = x.PreferredPort,
            LastPort = x.LastPort,
            AutoStart = x.AutoStart,
            ConnectTimeoutSeconds = x.ConnectTimeoutSeconds,
            ActivityTimeoutSeconds = x.ActivityTimeoutSeconds,
            MaxRequestBodyBytes = x.MaxRequestBodyBytes,
            RewriteRedirects = x.RewriteRedirects,
            ForwardedHeaders = x.ForwardedHeaders,
            LocalCorsEnabled = x.LocalCorsEnabled,
            AllowCredentials = x.AllowCredentials,
            AllowedMethods = SplitTokens(x.AllowedMethods),
            AllowedRequestHeaders = SplitTokens(x.AllowedRequestHeaders),
            ExposedResponseHeaders = SplitTokens(x.ExposedResponseHeaders),
            AllowedOrigins = x.Origins.Select(o => o.Origin).Order().ToArray(),
            CreatedUtc = DateTime.SpecifyKind(x.CreatedUtc, DateTimeKind.Utc),
            UpdatedUtc = DateTime.SpecifyKind(x.UpdatedUtc, DateTimeKind.Utc)
        });
    }

    private static string[] SplitTokens(string value)
    {
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
