using System.Collections.ObjectModel;
using System.Security.Cryptography;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalApiProxy.App.ViewModels;

public interface IDesktopInteraction
{
    ProxyProfile? Edit(ProxyProfile? profile, IReadOnlyList<ProxyProfile> all);
    bool Confirm(string title, string message);
    string? ChooseSaveFile(string title, string filename, string filter);
    void Copy(string text);
    void Open(Uri uri);
}

public sealed class ProfileItem(ProxyProfile profile) : ObservableObject
{
    private string endpoint = "Start this proxy to get a localhost endpoint";
    private string state = "Stopped";
    private string summary = "No recent requests";
    public ProxyProfile Profile { get; } = profile;
    public string Name => Profile.Name;
    public string Upstream => Profile.UpstreamBaseUrl;

    public string State
    {
        get => state;
        private set => Set(ref state, value);
    }

    public string Endpoint
    {
        get => endpoint;
        private set => Set(ref endpoint, value);
    }

    public string Summary
    {
        get => summary;
        private set => Set(ref summary, value);
    }

    public Uri? LocalEndpoint { get; private set; }

    public void Update(SessionSnapshot? snapshot, IReadOnlyList<RequestEvent> history)
    {
        State = snapshot?.State.ToString() ?? "Stopped";
        LocalEndpoint = snapshot?.LocalEndpoint;
        Endpoint = LocalEndpoint?.ToString() ?? snapshot?.ErrorCode ?? "Start this proxy to get a localhost endpoint";
        var errors = history.Count(x => x.StatusCode >= 400 || x.ErrorCategory is not null);
        Summary = $"{history.Count:N0} recent · {errors:N0} errors" +
                  (snapshot?.PersistenceWarning is { } warning ? $" · {warning}" : "");
    }
}

public sealed record RequestRow(string Time, string Method, int Status, string Duration, string Result);

public sealed class MainViewModel
    : ObservableObject
{
    private readonly Func<string, Task> backup;
    private readonly ILocalCertificateService certificates;
    private readonly List<AsyncCommand> commands = [];
    private readonly IDesktopInteraction interaction;
    private readonly IProxySessions sessions;
    private readonly IProfileStore store;
    private bool busy;
    private CertificateInfo? certificate;
    private int lastCount = -1;
    private RequestEvent? lastRequest;
    private string message = "Loading saved proxies…";
    private TaskCompletionSource? pendingOperation;
    private ProfileItem? selected;

    public MainViewModel(IProfileStore store, IProxySessions sessions, ILocalCertificateService certificates,
        IDesktopInteraction interaction, Func<string, Task> backup)
    {
        this.store = store;
        this.sessions = sessions;
        this.certificates = certificates;
        this.interaction = interaction;
        this.backup = backup;
        Add = Command(() => EditAsync(null));
        Edit = Command(() => EditAsync(Selected?.Profile), () => Selected is not null);
        Delete = Command(DeleteAsync, () => Selected is not null);
        Start = Command(() => StartAsync(Selected!), () => Selected is { State: "Stopped" or "Faulted" });
        Stop = Command(async () =>
        {
            await sessions.StopAsync(Selected!.Profile.Id);
            RefreshLive();
        }, () => Selected?.State == "Running");
        Restart = Command(async () =>
        {
            await sessions.RestartAsync(Selected!.Profile);
            RefreshLive();
        }, () => Selected?.State == "Running");
        StartAll = Command(StartAllAsync, () => Profiles.Any(x => x.State is "Stopped" or "Faulted"));
        StopAll = Command(async () =>
        {
            await sessions.StopAllAsync();
            RefreshLive();
        }, () => Profiles.Any(x => x.State == "Running"));
        CopyUrl = Command(() =>
        {
            interaction.Copy(Selected!.LocalEndpoint!.ToString());
            Message = "Local URL copied.";
            return Task.CompletedTask;
        }, () => Selected?.LocalEndpoint is not null);
        OpenUrl = Command(() =>
        {
            interaction.Open(Selected!.LocalEndpoint!);
            return Task.CompletedTask;
        }, () => Selected?.LocalEndpoint is not null);
        CreateCertificate = Command(async () =>
        {
            certificate = await certificates.CreateOrRenewAsync();
            UpdateCertificate();
            Message = "Certificate ready for explicit trust setup.";
        });
        TrustCertificate = Command(TrustAsync,
            () => certificate is { Thumbprint: not null, Status: CertificateStatus.Untrusted });
        ExportCertificate = Command(ExportAsync, () => certificate?.Thumbprint is not null);
        RemoveCertificate = Command(RemoveCertificateAsync, () => certificate?.Thumbprint is not null);
        Backup = Command(BackupAsync);
    }

    public ObservableCollection<ProfileItem> Profiles { get; } = [];
    public ObservableCollection<RequestRow> Requests { get; } = [];

    public ProfileItem? Selected
    {
        get => selected;
        set
        {
            if (Set(ref selected, value))
            {
                lastRequest = null;
                lastCount = -1;
                RefreshLive();
                Notify(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => Selected is not null;

    public bool IsBusy
    {
        get => busy;
        private set
        {
            Set(ref busy, value);
            RefreshCommands();
        }
    }

    public bool IsReady { get; private set; }

    public string Message
    {
        get => message;
        private set => Set(ref message, value);
    }

    public string CertificateSummary =>
        certificate is null ? "Checking local HTTPS…" : $"Local HTTPS · {certificate.Status}";

    public string CertificateDetails => certificate?.Thumbprint is null
        ? "Create a localhost certificate to use HTTPS. Trust is always an explicit action."
        : $"Thumbprint: {certificate.Thumbprint}\nExpires: {certificate.ExpiresUtc:yyyy-MM-dd HH:mm} UTC\nThis certificate is shared by your local HTTPS listeners.";

    public string WorkspaceSummary => $"{Profiles.Count} saved · {Profiles.Count(x => x.State == "Running")} running";
    public AsyncCommand Add { get; }
    public AsyncCommand Edit { get; }
    public AsyncCommand Delete { get; }
    public AsyncCommand Start { get; }
    public AsyncCommand Stop { get; }
    public AsyncCommand Restart { get; }
    public AsyncCommand StartAll { get; }
    public AsyncCommand StopAll { get; }
    public AsyncCommand CopyUrl { get; }
    public AsyncCommand OpenUrl { get; }
    public AsyncCommand CreateCertificate { get; }
    public AsyncCommand TrustCertificate { get; }
    public AsyncCommand ExportCertificate { get; }
    public AsyncCommand RemoveCertificate { get; }
    public AsyncCommand Backup { get; }

    public Task WaitForIdleAsync()
    {
        return pendingOperation?.Task ?? Task.CompletedTask;
    }

    public async Task InitializeAsync()
    {
        IsBusy = true;
        try
        {
            await ReloadAsync();
            certificate = await certificates.InspectAsync();
            UpdateCertificate();
            IsReady = true;
            Notify(nameof(IsReady));
            var failures = 0;
            foreach (var item in Profiles.Where(x => x.Profile.AutoStart))
                try
                {
                    await sessions.StartAsync(item.Profile);
                }
                catch (Exception error)
                {
                    failures++;
                    Message = FriendlyError(error);
                }

            RefreshLive();
            if (failures == 0)
                Message = Profiles.Count == 0
                    ? "Add your first upstream URL to get started."
                    : Profiles.Any(x => x.State == "Running")
                        ? "Your saved proxies are running. Select one to copy its local URL."
                        : "Ready. Select a proxy to start forwarding.";
        }
        catch (Exception error)
        {
            ShowError(error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RefreshLive()
    {
        var snapshots = sessions.Snapshots.ToDictionary(x => x.ProfileId);
        foreach (var item in Profiles)
        {
            snapshots.TryGetValue(item.Profile.Id, out var snapshot);
            item.Update(snapshot, sessions.History(item.Profile.Id));
        }

        var history = Selected is { } current ? sessions.History(current.Profile.Id) : [];
        if (lastCount != history.Count || !ReferenceEquals(lastRequest, history.LastOrDefault()))
        {
            lastCount = history.Count;
            lastRequest = history.LastOrDefault();
            Requests.Clear();
            foreach (var request in history.TakeLast(200).Reverse())
                Requests.Add(new RequestRow(request.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff"), request.Method,
                    request.StatusCode, $"{request.Duration.TotalMilliseconds:N1} ms",
                    request.ErrorCategory ?? (request.LocalResponse ? "Local response" : "Upstream response")));
        }

        Notify(nameof(WorkspaceSummary));
        RefreshCommands();
    }

    private async Task ReloadAsync(Guid? selectId = null)
    {
        var id = selectId ?? Selected?.Profile.Id;
        var all = await store.ListAsync();
        Profiles.Clear();
        foreach (var profile in all) Profiles.Add(new ProfileItem(profile));
        Selected = Profiles.FirstOrDefault(x => x.Profile.Id == id) ?? Profiles.FirstOrDefault();
        RefreshLive();
    }

    private async Task EditAsync(ProxyProfile? original)
    {
        var result = interaction.Edit(original, Profiles.Select(x => x.Profile).ToArray());
        if (result is null) return;
        var running = sessions.Snapshots.Any(x => x.ProfileId == result.Id && x.State == ProxyState.Running);
        if (running && !interaction.Confirm("Restart this proxy?",
                "Saving these settings restarts the proxy. Active requests may be interrupted.")) return;
        await store.SaveAsync(result);
        await ReloadAsync(result.Id);
        Message = "Profile saved.";
        if (running)
        {
            await sessions.RestartAsync(result);
            RefreshLive();
            Message = "Profile saved and restarted.";
        }
    }

    private async Task DeleteAsync()
    {
        var id = Selected!.Profile.Id;
        if (!interaction.Confirm("Delete proxy?",
                "This stops the selected proxy and removes its saved settings.")) return;
        await sessions.StopAsync(id);
        await store.DeleteAsync(id);
        await ReloadAsync();
        Message = "Proxy deleted.";
    }

    private async Task StartAsync(ProfileItem item)
    {
        await sessions.StartAsync(item.Profile);
        RefreshLive();
        Message = "Proxy running. Copy its localhost URL into your API client.";
    }

    private async Task StartAllAsync()
    {
        var errors = new List<string>();
        foreach (var item in Profiles.Where(x => x.State is "Stopped" or "Faulted"))
            try
            {
                await sessions.StartAsync(item.Profile);
            }
            catch (Exception error)
            {
                errors.Add(FriendlyError(error));
            }

        RefreshLive();
        Message = errors.Count == 0
            ? "All proxies are running."
            : $"{errors.Count} proxies could not start. {errors[0]}";
    }

    private async Task TrustAsync()
    {
        var thumbprint = certificate!.Thumbprint!;
        if (!interaction.Confirm("Trust local HTTPS?",
                $"Trust this app's localhost certificate for your Windows user?\n\n{thumbprint}\n\nWindows may ask you to confirm. Clients with separate trust stores may need the public certificate export."))
            return;
        certificate = await certificates.TrustAsync(thumbprint);
        UpdateCertificate();
        Message = "Local HTTPS is trusted.";
    }

    private async Task ExportAsync()
    {
        var file = interaction.ChooseSaveFile("Export public certificate", "localhost-public.pem",
            "PEM certificate|*.pem");
        if (file is null) return;
        var pem = await certificates.ExportPublicPemAsync(certificate!.Thumbprint!);
        await File.WriteAllTextAsync(file, pem);
        Message = "Public certificate exported. No private key was included.";
    }

    private async Task RemoveCertificateAsync()
    {
        if (Profiles.Any(x => x.State == "Running" && x.Profile.Protocol == LocalProtocol.Https))
        {
            Message = "Stop HTTPS proxies before removing their certificate.";
            return;
        }

        if (!interaction.Confirm("Remove local certificate?",
                "Remove this app's selected certificate and its private key? HTTPS profiles will need certificate setup again."))
            return;
        await certificates.RemoveAsync(certificate!.Thumbprint!);
        certificate = await certificates.InspectAsync();
        UpdateCertificate();
        Message = "Selected app certificate removed.";
    }

    private async Task BackupAsync()
    {
        var path = interaction.ChooseSaveFile("Back up settings", $"local-api-proxy-{DateTime.Now:yyyyMMdd-HHmmss}.db",
            "SQLite database|*.db");
        if (path is null) return;
        await backup(path);
        Message = "Settings backup created.";
    }

    private void UpdateCertificate()
    {
        Notify(nameof(CertificateSummary));
        Notify(nameof(CertificateDetails));
        RefreshCommands();
    }

    private AsyncCommand Command(Func<Task> operation, Func<bool>? condition = null)
    {
        var command = new AsyncCommand(async () =>
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingOperation = completion;
            IsBusy = true;
            try
            {
                await operation();
            }
            finally
            {
                IsBusy = false;
                RefreshLive();
                completion.TrySetResult();
            }
        }, () => IsReady && !busy && (condition?.Invoke() ?? true), ShowError);
        commands.Add(command);
        return command;
    }

    private void RefreshCommands()
    {
        foreach (var command in commands) command.Refresh();
    }

    private void ShowError(Exception error)
    {
        Message = FriendlyError(error);
        RefreshLive();
    }

    public static string FriendlyError(Exception error)
    {
        return error switch
        {
            UserFacingException { Code: "CertificateMissing" or "CertificateNotReady" } =>
                "Open Local HTTPS to create and trust a localhost certificate, then start this proxy again. You can also choose HTTP in its settings.",
            UserFacingException safe => safe.Message,
            ArgumentException => "Check the upstream URL, local port, and browser policy settings.",
            CryptographicException =>
                "Windows could not complete the certificate operation. Trust may have been declined or blocked by policy.",
            SqliteException or DbUpdateException =>
                "The settings database could not be read or written. Preserve the data folder and check the database recovery guide.",
            IOException =>
                "The file, port, or settings folder is unavailable. Check access or choose another port/path.",
            UnauthorizedAccessException =>
                "Access to the settings or export folder was denied. Choose a writable location.",
            _ => "The operation could not be completed. Check your settings and the troubleshooting guide."
        };
    }
}
