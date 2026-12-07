using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LocalApiProxy.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;

namespace LocalApiProxy.Engine;

public sealed class ProxySessionManager(IProfileStore? profiles = null, ILocalCertificateProvider? certificates = null)
    : IProxySessions
{
    private readonly ConcurrentDictionary<Guid, Entry> sessions = new();
    private readonly object topologyLock = new();
    private bool disposed;

    public IReadOnlyList<SessionSnapshot> Snapshots =>
        sessions.Values.Select(x => Volatile.Read(ref x.Snapshot)).ToArray();

    public IReadOnlyList<RequestEvent> History(Guid id)
    {
        return sessions.TryGetValue(id, out var entry) ? entry.History.Snapshot() : [];
    }

    public async Task<SessionSnapshot> StartAsync(ProxyProfile requested, CancellationToken cancellationToken = default)
    {
        var profile = ProfileValidator.Validate(requested);
        Entry entry;
        lock (topologyLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            entry = sessions.GetOrAdd(profile.Id, id => new Entry(id));
        }

        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartEntryAsync(entry, profile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    public async Task StopAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!sessions.TryGetValue(id, out var entry)) return;
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopEntryAsync(entry).ConfigureAwait(false);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    public async Task<SessionSnapshot> RestartAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        profile = ProfileValidator.Validate(profile);
        Entry entry;
        lock (topologyLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            entry = sessions.GetOrAdd(profile.Id, id => new Entry(id));
        }

        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopEntryAsync(entry).ConfigureAwait(false);
            return await StartEntryAsync(entry, profile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    public Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        return Task.WhenAll(sessions.Keys.Select(id => StopAsync(id, cancellationToken)));
    }

    public async ValueTask DisposeAsync()
    {
        lock (topologyLock)
        {
            if (disposed) return;
            disposed = true;
        }

        await StopAllAsync().ConfigureAwait(false);
        // Do not dispose gates: an operation already queued before shutdown may still release one.
    }

    private async Task<SessionSnapshot> StartEntryAsync(Entry entry, ProxyProfile profile,
        CancellationToken cancellationToken)
    {
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (entry.Host is not null) return entry.Snapshot;
            entry.Snapshot = new SessionSnapshot(profile.Id, ProxyState.Starting, null, null, null);
            entry.Profile = profile;
            if (profile.Protocol == LocalProtocol.Https)
                entry.Certificate = await (certificates ??
                                           throw new InvalidOperationException(
                                               "A local HTTPS certificate provider is required."))
                    .GetServerCertificateAsync(cancellationToken).ConfigureAwait(false);

            Exception? lastBindFailure = null;
            var previousPort = entry.LastBoundPort ?? profile.LastPort;
            var attempts = profile.PortMode == PortMode.Fixed ? 1 : 20;
            var tried = new HashSet<int>();
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var port = profile.PortMode == PortMode.Fixed ? profile.PreferredPort!.Value
                    : attempt == 0 && previousPort is { } previous ? previous
                    : RandomNumberGenerator.GetInt32(49152, 65536);
                if (!tried.Add(port))
                {
                    attempt--;
                    continue;
                }

                var candidateCreatesLoop = false;
                lock (topologyLock)
                {
                    entry.ReservedPort = port;
                    try
                    {
                        ValidateTopology();
                    }
                    catch (UserFacingException)
                    {
                        entry.ReservedPort = null;
                        if (profile.PortMode == PortMode.Fixed) throw;
                        candidateCreatesLoop = true;
                    }
                }

                if (candidateCreatesLoop) continue;

                var shutdown = new CancellationTokenSource();
                var client = new HttpMessageInvoker(new SocketsHttpHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.None,
                    UseCookies = false,
                    EnableMultipleHttp2Connections = true,
                    ConnectTimeout = TimeSpan.FromSeconds(profile.ConnectTimeoutSeconds)
                });
                WebApplication? host = null;
                try
                {
                    host = BuildHost(profile, port, entry.Certificate, client, shutdown.Token, entry.History);
                    await host.StartAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    shutdown.Cancel();
                    if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
                    client.Dispose();
                    shutdown.Dispose();
                    lock (topologyLock)
                    {
                        entry.ReservedPort = null;
                    }

                    if (!IsBindFailure(exception) || cancellationToken.IsCancellationRequested) throw;
                    lastBindFailure = exception;
                    continue;
                }

                entry.Host = host;
                entry.LastBoundPort = port;
                entry.Client = client;
                entry.Shutdown = shutdown;
                entry.Snapshot = new SessionSnapshot(profile.Id, ProxyState.Running,
                    new Uri($"{(profile.Protocol == LocalProtocol.Https ? "https" : "http")}://localhost:{port}"), null,
                    null);
                if (profiles is not null)
                    try
                    {
                        await profiles.UpdateLastPortAsync(profile.Id, port, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        // The listener is usable even when a database write fails. Never log the connection string.
                        entry.Snapshot = entry.Snapshot with { PersistenceWarning = "LastPortNotSaved" };
                    }

                return entry.Snapshot;
            }

            throw new IOException(profile.PortMode == PortMode.Fixed
                ? "The requested port cannot be bound. Choose a different port or Automatic mode."
                : "No loopback port could be bound after 20 attempts.", lastBindFailure);
        }
        catch (Exception exception)
        {
            entry.Certificate?.Dispose();
            entry.Certificate = null;
            lock (topologyLock)
            {
                entry.ReservedPort = null;
            }

            entry.Snapshot = new SessionSnapshot(profile.Id, ProxyState.Faulted, null,
                exception is UserFacingException safe ? safe.Code : "StartFailed", null);
            throw;
        }
    }

    private async Task StopEntryAsync(Entry entry)
    {
        if (entry.Host is null)
        {
            entry.Snapshot = entry.Snapshot with { State = ProxyState.Stopped, ErrorCode = null };
            return;
        }

        entry.Snapshot = entry.Snapshot with { State = ProxyState.Stopping };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await entry.Host.StopAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
        }
        finally
        {
            entry.Shutdown!.Cancel();
            await entry.Host.DisposeAsync().ConfigureAwait(false);
            entry.Client!.Dispose();
            entry.Certificate?.Dispose();
            entry.Shutdown.Dispose();
            entry.Host = null;
            entry.Client = null;
            entry.Certificate = null;
            entry.Shutdown = null;
            lock (topologyLock)
            {
                entry.ReservedPort = null;
            }

            entry.Snapshot = new SessionSnapshot(entry.Snapshot.ProfileId, ProxyState.Stopped, null, null,
                entry.Snapshot.PersistenceWarning);
        }
    }

    private static WebApplication BuildHost(ProxyProfile profile, int port, X509Certificate2? certificate,
        HttpMessageInvoker client, CancellationToken shutdown, RequestHistory history)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Production,
            ApplicationName = typeof(ProxySessionManager).Assembly.FullName,
            ContentRootPath = AppContext.BaseDirectory
        });
        // Desktop app configuration is explicit. Inherited ASPNETCORE_URLS must never create wildcard listeners.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = profile.MaxRequestBodyBytes;
            options.ListenLocalhost(port, listener =>
            {
                listener.Protocols = certificate is null ? HttpProtocols.Http1 : HttpProtocols.Http1AndHttp2;
                if (certificate is not null) listener.UseHttps(certificate);
            });
        });
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));
        builder.Services.AddHttpForwarder();
        var app = builder.Build();
        app.UseWebSockets();
        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var transformer = new ProxyTransformer(profile);
        var configuration = new ForwarderRequestConfig
        {
            ActivityTimeout = TimeSpan.FromSeconds(profile.ActivityTimeoutSeconds), Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };

        app.Run(async context =>
        {
            var watch = Stopwatch.StartNew();
            string? error = null;
            var forwarded = false;
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, shutdown);
            context.RequestAborted = cancelled.Token;
            try
            {
                if (!IsLocalHost(context.Request.Host, port))
                {
                    context.Response.StatusCode = 400;
                    error = "InvalidHost";
                    return;
                }

                var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ??
                                context.Request.Path.Value ?? "/";
                if (context.Request.Method == "CONNECT" ||
                    !DestinationBuilder.TryBuild(profile.UpstreamBaseUrl, rawTarget, out var destination))
                {
                    context.Response.StatusCode = 400;
                    error = "InvalidRequestTarget";
                    return;
                }

                context.Items[typeof(DestinationBuilder)] = destination;
                error = LocalBrowserPolicy.Apply(context, profile, out var completed);
                if (completed) return;
                forwarded = true;
                var result = await forwarder.SendAsync(context, profile.UpstreamBaseUrl, client, configuration,
                    transformer);
                if (result != ForwarderError.None)
                    error = ForwardingErrors.Classify(result,
                        context.Features.Get<IForwarderErrorFeature>()?.Exception);
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
            {
                error = shutdown.IsCancellationRequested ? "Shutdown" : "ClientCancelled";
                context.Abort();
            }
            finally
            {
                history.Add(new RequestEvent(DateTime.UtcNow, profile.Id, context.Request.Method,
                    context.Response.StatusCode, watch.Elapsed, error, !forwarded));
            }
        });
        return app;
    }

    private static bool IsLocalHost(HostString host, int port)
    {
        return host.Port == port &&
               (host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.Host == "127.0.0.1" || host.Host is "[::1]" or "::1");
    }

    private static bool IsBindFailure(Exception error)
    {
        return error is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied }
               || error is AddressInUseException
               || error.InnerException is not null && IsBindFailure(error.InnerException);
    }

    // Validate the graph while holding topologyLock, including in-progress port reservations.
    private void ValidateTopology()
    {
        var active = sessions.Values.Where(x => x.ReservedPort is not null && x.Profile is not null).ToArray();
        foreach (var start in active)
        {
            var visited = new HashSet<Guid>();
            var current = start;
            while (current is not null)
            {
                if (!visited.Add(current.Snapshot.ProfileId))
                    throw new UserFacingException("ProxyLoop",
                        "A proxy cannot target itself or create a loop between local sessions.");
                var target = new Uri(current.Profile!.UpstreamBaseUrl);
                current = target.IsLoopback ? active.FirstOrDefault(x => x.ReservedPort == target.Port) : null;
            }
        }
    }

    private sealed class Entry(Guid id)
    {
        public X509Certificate2? Certificate;
        public HttpMessageInvoker? Client;
        public WebApplication? Host;
        public int? LastBoundPort;
        public ProxyProfile? Profile;
        public int? ReservedPort;
        public CancellationTokenSource? Shutdown;
        public SessionSnapshot Snapshot = new(id, ProxyState.Stopped, null, null, null);
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public RequestHistory History { get; } = new();
    }
}
