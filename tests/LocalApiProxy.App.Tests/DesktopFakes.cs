using System.Security.Cryptography.X509Certificates;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;

namespace LocalApiProxy.App.Tests;

internal sealed class MemoryProfiles : IProfileStore
{
    public List<ProxyProfile> Profiles { get; } = [];

    public Task<IReadOnlyList<ProxyProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<ProxyProfile>>(Profiles.ToArray());
    }

    public Task<ProxyProfile?> FindAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Profiles.Find(x => x.Id == id));
    }

    public Task SaveAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        Profiles.RemoveAll(x => x.Id == profile.Id);
        Profiles.Add(ProfileValidator.Validate(profile));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Profiles.RemoveAll(x => x.Id == id);
        return Task.CompletedTask;
    }

    public Task UpdateLastPortAsync(Guid id, int port, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }
}

internal sealed class FakeSessions : IProxySessions
{
    public Guid? FailStart;
    public TaskCompletionSource? HoldStart;
    public int RestartCount;
    public List<Guid> Starts { get; } = [];
    public List<Guid> Stops { get; } = [];
    public List<SessionSnapshot> State { get; } = [];
    public IReadOnlyList<SessionSnapshot> Snapshots => State;

    public IReadOnlyList<RequestEvent> History(Guid id)
    {
        return State.Any(x => x.ProfileId == id && x.State == ProxyState.Running)
            ? [new RequestEvent(DateTime.UnixEpoch, id, "GET", 200, TimeSpan.FromMilliseconds(17), null)]
            : [];
    }

    public async Task<SessionSnapshot> StartAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        Starts.Add(profile.Id);
        if (FailStart == profile.Id) throw new UserFacingException("TestFailure", "A fixture could not start.");
        if (HoldStart is not null) await HoldStart.Task;
        var snapshot =
            new SessionSnapshot(profile.Id, ProxyState.Running, new Uri("http://localhost:12490"), null, null);
        State.RemoveAll(x => x.ProfileId == profile.Id);
        State.Add(snapshot);
        return snapshot;
    }

    public Task StopAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Stops.Add(id);
        State.RemoveAll(x => x.ProfileId == id);
        return Task.CompletedTask;
    }

    public async Task<SessionSnapshot> RestartAsync(ProxyProfile profile, CancellationToken cancellationToken = default)
    {
        RestartCount++;
        await StopAsync(profile.Id, cancellationToken);
        return await StartAsync(profile, cancellationToken);
    }

    public Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        State.Clear();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        State.Clear();
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeCertificates : ILocalCertificateService
{
    public int TrustCalls;
    private CertificateInfo info = new(CertificateStatus.Missing, null, null);

    public Task<CertificateInfo> InspectAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(info);
    }

    public Task<CertificateInfo> CreateOrRenewAsync(CancellationToken cancellationToken = default)
    {
        info = new CertificateInfo(CertificateStatus.Untrusted, "TEST-THUMBPRINT", DateTime.UtcNow.AddYears(1));
        return Task.FromResult(info);
    }

    public Task<CertificateInfo> TrustAsync(string expectedThumbprint, CancellationToken cancellationToken = default)
    {
        TrustCalls++;
        info = info with { Status = CertificateStatus.Ready };
        return Task.FromResult(info);
    }

    public Task<string> ExportPublicPemAsync(string expectedThumbprint, CancellationToken cancellationToken = default)
    {
        return Task.FromResult("public fixture");
    }

    public Task RemoveAsync(string thumbprint, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }

    public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("No trust-store access in desktop fixtures.");
    }
}

internal sealed class FakeInteraction : IDesktopInteraction
{
    public bool Accept;
    public string? Copied;
    public ProxyProfile? NextEdit;

    public ProxyProfile? Edit(ProxyProfile? profile, IReadOnlyList<ProxyProfile> all)
    {
        return NextEdit;
    }

    public bool Confirm(string title, string message)
    {
        return Accept;
    }

    public string? ChooseSaveFile(string title, string filename, string filter)
    {
        return null;
    }

    public void Copy(string text)
    {
        Copied = text;
    }

    public void Open(Uri uri)
    {
    }
}
