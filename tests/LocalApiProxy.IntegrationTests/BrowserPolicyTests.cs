using System.Net;
using System.Net.WebSockets;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class BrowserPolicyTests
{
    private const string Origin = "http://localhost:5173";

    private static ProxyProfile Profile(TestUpstream upstream)
    {
        return new ProxyProfile
        {
            Name = "browser",
            UpstreamBaseUrl = upstream.Address + "/mount",
            Protocol = LocalProtocol.Http,
            LocalCorsEnabled = true,
            AllowedOrigins = [Origin],
            AllowedMethods = ["GET", "POST"],
            AllowedRequestHeaders = ["Content-Type", "Authorization", "X-Test"],
            ExposedResponseHeaders = ["X-Upstream-Id"]
        };
    }

    private static HttpClient Client()
    {
        return new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
    }

    [Fact]
    public async Task PreflightIsAnsweredLocallyWithExplicitPolicyAndVary()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream) with { AllowCredentials = true });
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Options, session.LocalEndpoint + "echo");
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization, content-type, X-Test");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));
        Assert.Contains("POST", response.Headers.GetValues("Access-Control-Allow-Methods").Single());
        Assert.Contains("Access-Control-Request-Headers", response.Headers.Vary);
        Assert.Contains("Origin", response.Headers.Vary);
        Assert.Equal(0, upstream.Hits);
    }

    [Theory]
    [InlineData("DELETE", "X-Test")]
    [InlineData("POST", "X-Unapproved")]
    public async Task DeniedPreflightDoesNotReachTheUpstream(string method, string headers)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream));
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Options, session.LocalEndpoint + "echo");
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(0, upstream.Hits);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("https://unapproved.example")]
    public async Task SimpleRequestsFromDeniedOriginsAreRejectedBeforeForwarding(string origin)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream));
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, session.LocalEndpoint + "echo")
            { Content = new StringContent("simple request") };
        request.Headers.Add("Origin", origin);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, upstream.Hits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualResponseReplacesUpstreamCorsPreservesVaryAndExposesOnlyConfiguredHeaders(bool credentials)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream) with { AllowCredentials = credentials });
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, session.LocalEndpoint + "cors");
        request.Headers.Add("Origin", Origin);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(Origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal(credentials, response.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.Equal("X-Upstream-Id", Assert.Single(response.Headers.GetValues("Access-Control-Expose-Headers")));
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Contains("Origin", response.Headers.Vary);
        using var noOrigin = await client.GetAsync(session.LocalEndpoint + "cors");
        Assert.False(noOrigin.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task LocalMethodRestrictionsApplyToBrowserCallsWhileNativeClientsRemainUsable()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream));
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Delete, session.LocalEndpoint + "echo");
        request.Headers.Add("Origin", Origin);
        using var denied = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, upstream.Hits);
        using var native = await client.DeleteAsync(session.LocalEndpoint + "echo");
        native.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task DisabledLocalCorsPreservesUpstreamPolicy()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream) with { LocalCorsEnabled = false });
        using var client = Client();
        using var response = await client.GetAsync(session.LocalEndpoint + "cors");
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task WebSocketOriginGuardRejectsAnUnapprovedHandshake()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream));
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://unapproved.example");
        await Assert.ThrowsAsync<WebSocketException>(() =>
            socket.ConnectAsync(new Uri(session.LocalEndpoint!.ToString().Replace("http:", "ws:") + "ws"),
                CancellationToken.None));
        Assert.Equal(0, upstream.Hits);
    }

    [Theory]
    [InlineData("echo?q=1", true)]
    [InlineData("/mount/echo?q=1#fragment", true)]
    [InlineData("/mountain/elsewhere", false)]
    [InlineData("https://login.example.com/callback", false)]
    [InlineData("//login.example.com/callback", false)]
    public async Task RedirectRewritingIsLimitedToTheConfiguredOriginAndMount(string location, bool rewrites)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var session = await manager.StartAsync(Profile(upstream) with { RewriteRedirects = true });
        using var client = Client();
        using var response =
            await client.GetAsync(session.LocalEndpoint + "redirect?to=" + Uri.EscapeDataString(location));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        var actual = response.Headers.Location!.ToString();
        if (rewrites) Assert.StartsWith(session.LocalEndpoint!.ToString(), actual);
        else Assert.Equal(location, actual);
        Assert.Equal(1, upstream.Hits);
    }
}
