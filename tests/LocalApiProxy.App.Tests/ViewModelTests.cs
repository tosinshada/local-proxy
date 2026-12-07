using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;
using Xunit;

namespace LocalApiProxy.App.Tests;

public sealed class ViewModelTests
{
    private static ProxyProfile Profile(string name = "Loans")
    {
        return new ProxyProfile { Name = name, UpstreamBaseUrl = "https://api.example.com/v1" };
    }

    private static MainViewModel Model(MemoryProfiles store, FakeSessions sessions, FakeInteraction interaction,
        FakeCertificates? certificates = null)
    {
        return new MainViewModel(store, sessions, certificates ?? new FakeCertificates(), interaction,
            _ => Task.CompletedTask);
    }

    [Fact]
    public async Task RestoresOnlyAutostartProfilesAndContinuesAfterOneFails()
    {
        var store = new MemoryProfiles();
        var sessions = new FakeSessions();
        var failing = Profile("Unavailable") with { AutoStart = true };
        var working = Profile("Working") with { AutoStart = true };
        var manual = Profile("Manual");
        store.Profiles.AddRange([failing, working, manual]);
        sessions.FailStart = failing.Id;
        var model = Model(store, sessions, new FakeInteraction());
        await model.InitializeAsync();
        Assert.True(model.IsReady);
        Assert.Equal([failing.Id, working.Id], sessions.Starts);
        Assert.DoesNotContain(manual.Id, sessions.Starts);
        Assert.Contains("fixture", model.Message);
    }

    [Fact]
    public async Task EditingARunningProfileRequiresConfirmationAndRestartsOnlyAfterSaving()
    {
        var profile = Profile();
        var store = new MemoryProfiles();
        store.Profiles.Add(profile);
        var sessions = new FakeSessions();
        await sessions.StartAsync(profile);
        var interaction = new FakeInteraction { NextEdit = profile with { Name = "Updated" } };
        var model = Model(store, sessions, interaction);
        await model.InitializeAsync();
        await model.Edit.ExecuteAsync();
        Assert.Equal("Loans", Assert.Single(store.Profiles).Name);
        Assert.Equal(0, sessions.RestartCount);
        interaction.Accept = true;
        await model.Edit.ExecuteAsync();
        Assert.Equal("Updated", Assert.Single(store.Profiles).Name);
        Assert.Equal(1, sessions.RestartCount);
    }

    [Fact]
    public async Task BusyCommandsCannotRaceAndCopyUsesTheBoundEndpoint()
    {
        var store = new MemoryProfiles();
        store.Profiles.Add(Profile());
        var sessions = new FakeSessions
            { HoldStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var interaction = new FakeInteraction();
        var model = Model(store, sessions, interaction);
        await model.InitializeAsync();
        var starting = model.Start.ExecuteAsync();
        Assert.True(model.IsBusy);
        Assert.False(model.Delete.CanExecute(null));
        Assert.False(model.StartAll.CanExecute(null));
        var idle = model.WaitForIdleAsync();
        Assert.False(idle.IsCompleted);
        sessions.HoldStart.SetResult();
        await starting;
        await idle;
        await model.CopyUrl.ExecuteAsync();
        Assert.Equal("http://localhost:12490/", interaction.Copied);
        Assert.Single(model.Requests);
    }

    [Fact]
    public async Task AddDeleteAndTrustRemainExplicitUserActions()
    {
        var store = new MemoryProfiles();
        var sessions = new FakeSessions();
        var interaction = new FakeInteraction { NextEdit = Profile() };
        var certificates = new FakeCertificates();
        var model = Model(store, sessions, interaction, certificates);
        await model.InitializeAsync();
        await model.Add.ExecuteAsync();
        Assert.Single(model.Profiles);
        await model.Delete.ExecuteAsync();
        Assert.Single(model.Profiles);
        await model.CreateCertificate.ExecuteAsync();
        Assert.Equal(0, certificates.TrustCalls);
        await model.TrustCertificate.ExecuteAsync();
        Assert.Equal(0, certificates.TrustCalls);
        interaction.Accept = true;
        await model.TrustCertificate.ExecuteAsync();
        Assert.Equal(1, certificates.TrustCalls);
        await model.Delete.ExecuteAsync();
        Assert.Empty(model.Profiles);
        Assert.Single(sessions.Stops);
    }

    [Fact]
    public void EditorValidatesNumericLimitsOriginsAndDuplicateProfiles()
    {
        var profile = Profile();
        var editor = new ProfileEditorViewModel(profile, [profile with { Id = Guid.NewGuid() }]);
        Assert.NotEmpty(editor.DuplicateWarning);
        editor.FixedPort = true;
        editor.Port = "not-a-port";
        Assert.Null(editor.Validate());
        Assert.Contains("numbers", editor.Error);
        editor.Port = "12490";
        editor.CorsEnabled = true;
        editor.Origins = "*";
        Assert.Null(editor.Validate());
        editor.Origins = "http://localhost:5173";
        editor.RequestHeaders = "Content-Type, X-Test";
        var valid = Assert.IsType<ProxyProfile>(editor.Validate());
        Assert.Equal(["Content-Type", "X-Test"], valid.AllowedRequestHeaders);
    }
}
