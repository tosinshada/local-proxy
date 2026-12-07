using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace LocalApiProxy.App.Tests;

public sealed class ResponsivenessTests
{
    [Fact]
    public async Task DispatcherKeepsProcessingMessagesDuringConcurrentProxyTraffic()
    {
        // A dedicated dispatcher, without creating a second Application in this test process.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                _ = dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        var builder = WebApplication.CreateSlimBuilder();
                        builder.Configuration.Sources.Clear();
                        builder.Logging.ClearProviders();
                        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                        await using var upstream = builder.Build();
                        upstream.Run(async context =>
                        {
                            await Task.Delay(50, context.RequestAborted);
                            await context.Response.WriteAsync("ok");
                        });
                        await upstream.StartAsync();
                        var address =
                            upstream.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
                                .Addresses.Single();
                        var profile = new ProxyProfile
                        {
                            Name = "UI load", UpstreamBaseUrl = address, Protocol = LocalProtocol.Http, AutoStart = true
                        };
                        var store = new MemoryProfiles();
                        store.Profiles.Add(profile);
                        await using var sessions = new ProxySessionManager();
                        var model = new MainViewModel(store, sessions, new FakeCertificates(), new FakeInteraction(),
                            _ => Task.CompletedTask);
                        await model.InitializeAsync();
                        var ticks = 0;
                        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
                        timer.Tick += (_, _) =>
                        {
                            ticks++;
                            model.RefreshLive();
                        };
                        timer.Start();
                        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                        await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
                        {
                            using var response = await client.GetAsync(model.Selected!.LocalEndpoint);
                            response.EnsureSuccessStatusCode();
                        }));
                        timer.Stop();
                        model.RefreshLive();
                        Assert.True(ticks > 0, "The dispatcher did not process any heartbeat during network traffic.");
                        Assert.Equal(100, model.Requests.Count);
                        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                            "../../../../../.artifacts"));
                        Directory.CreateDirectory(root);
                        await File.WriteAllTextAsync(Path.Combine(root, "ui-performance.json"),
                            JsonSerializer.Serialize(new
                            {
                                concurrentRequests = 100, dispatcherHeartbeats = ticks,
                                completedRows = model.Requests.Count
                            }));
                        await upstream.StopAsync();
                        completion.TrySetResult();
                    }
                    catch (Exception error)
                    {
                        completion.TrySetException(error);
                    }
                    finally
                    {
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                });
                Dispatcher.Run();
            })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
