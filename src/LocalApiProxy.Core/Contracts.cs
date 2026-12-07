namespace LocalApiProxy.Core;

public interface IProfileStore
{
    Task<IReadOnlyList<ProxyProfile>> ListAsync(CancellationToken cancellationToken = default);
    Task<ProxyProfile?> FindAsync(Guid id, CancellationToken cancellationToken = default);
    Task SaveAsync(ProxyProfile profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task UpdateLastPortAsync(Guid id, int port, CancellationToken cancellationToken = default);
}

public interface IAppSettingsStore
{
    Task<string?> GetCertificateThumbprintAsync(CancellationToken cancellationToken = default);
    Task SetCertificateThumbprintAsync(string? thumbprint, CancellationToken cancellationToken = default);
}

// Metadata only: never include query values, bodies, authorization, or exception messages.
public sealed record RequestEvent(
    DateTime TimestampUtc,
    Guid ProfileId,
    string Method,
    int StatusCode,
    TimeSpan Duration,
    string? ErrorCategory,
    bool LocalResponse = false);

public sealed record SessionSnapshot(
    Guid ProfileId,
    ProxyState State,
    Uri? LocalEndpoint,
    string? ErrorCode,
    string? PersistenceWarning);

public interface IProxySessions : IAsyncDisposable
{
    IReadOnlyList<SessionSnapshot> Snapshots { get; }
    IReadOnlyList<RequestEvent> History(Guid id);
    Task<SessionSnapshot> StartAsync(ProxyProfile profile, CancellationToken cancellationToken = default);
    Task StopAsync(Guid id, CancellationToken cancellationToken = default);
    Task<SessionSnapshot> RestartAsync(ProxyProfile profile, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
