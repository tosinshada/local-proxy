using System.Net;
using System.Text.Json;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Xunit;
using Cookie = Microsoft.Playwright.Cookie;

namespace LocalApiProxy.IntegrationTests;

public sealed class BrowserAcceptanceTests
{
    [EdgeFact]
    public async Task EdgeCanPreflightPostReadExposedHeadersAndSendApprovedCookiesButDeniedOriginsCannotReachUpstream()
    {
        await using var frontend = await Frontend.StartAsync();
        await using var deniedFrontend = await Frontend.StartAsync();
        await using var upstream = await TestUpstream.StartAsync();
        await using var sessions = new ProxySessionManager();
        var profile = new ProxyProfile
        {
            Name = "browser acceptance",
            Protocol = LocalProtocol.Http,
            UpstreamBaseUrl = upstream.Address + "/mount",
            LocalCorsEnabled = true,
            AllowedOrigins = [frontend.Address],
            AllowCredentials = true,
            AllowedRequestHeaders = ["Content-Type", "X-Test"],
            ExposedResponseHeaders = ["X-Upstream-Id"]
        };
        var session = await sessions.StartAsync(profile);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            { Channel = "msedge", Headless = true });
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(frontend.Address);
        await context.AddCookiesAsync([
            new Cookie { Name = "acceptance", Value = "fixture-cookie", Url = session.LocalEndpoint!.ToString() }
        ]);
        var result = await page.EvaluateAsync<JsonElement>("""
                                                           async url => {
                                                             const response = await fetch(url, { method: 'POST', credentials: 'include',
                                                               headers: { 'Content-Type': 'application/json', 'X-Test': 'fixture' }, body: JSON.stringify({ amount: 42 }) });
                                                             return { status: response.status, exposed: response.headers.get('X-Upstream-Id'), echo: await response.json() };
                                                           }
                                                           """, session.LocalEndpoint + "cors");
        Assert.Equal(200, result.GetProperty("status").GetInt32());
        Assert.Equal("fixture-42", result.GetProperty("exposed").GetString());
        Assert.Equal("{\"amount\":42}", result.GetProperty("echo").GetProperty("body").GetString());
        Assert.Contains("acceptance=fixture-cookie", result.GetProperty("echo").GetProperty("cookie").GetString());
        Assert.Equal(1, upstream.Hits); // preflight was answered locally
        await page.GotoAsync(deniedFrontend.Address);
        var denied = await page.EvaluateAsync<string>("""
                                                      async url => { try { await fetch(url, { method: 'POST', body: 'simple request' }); return 'unexpected'; }
                                                        catch { return 'blocked'; } }
                                                      """, session.LocalEndpoint + "echo");
        Assert.Equal("blocked", denied);
        Assert.Equal(1, upstream.Hits);
    }

    private sealed class EdgeFactAttribute : FactAttribute
    {
        public EdgeFactAttribute()
        {
            if (!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Microsoft/Edge/Application/msedge.exe")) &&
                !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Microsoft/Edge/Application/msedge.exe")))
                Skip = "Microsoft Edge is required for browser acceptance. Install it and rerun before release.";
        }
    }

    private sealed class Frontend(WebApplication app, string address) : IAsyncDisposable
    {
        public string Address { get; } = address;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        public static async Task<Frontend> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            app.Run(context =>
                context.Response.WriteAsync(
                    "<!doctype html><title>Local proxy acceptance fixture</title><p>Browser acceptance fixture</p>"));
            await app.StartAsync();
            return new Frontend(app,
                app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()
                    .Replace("127.0.0.1", "localhost"));
        }
    }
}
