using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class ProxyEngineTests
{
    private static ProxyProfile Profile(TestUpstream upstream)
    {
        return new ProxyProfile
            { Name = "test", UpstreamBaseUrl = upstream.Address + "/mount", Protocol = LocalProtocol.Http };
    }

    private static HttpClient Client()
    {
        return new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(15) };
    }

    [Fact]
    public async Task ShutdownAbortsAnActiveStreamWithinTheDrainDeadlineAndReleasesThePort()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var profile = Profile(upstream);
        var session = await proxy.StartAsync(profile);
        using var client = Client();
        using var response =
            await client.GetAsync(session.LocalEndpoint + "events", HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("data: first", await reader.ReadLineAsync());
        await proxy.StopAsync(profile.Id).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ProxyState.Stopped, Assert.Single(proxy.Snapshots).State);
        using var reclaimed = new TcpListener(IPAddress.Loopback, session.LocalEndpoint!.Port);
        reclaimed.Start();
    }

    [Fact]
    public async Task ClientCancellationCancelsItsUpstreamRequest()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetAsync(session.LocalEndpoint + "slow", cancel.Token));
        await upstream.CancelledRequest.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    [InlineData("CUSTOM")]
    public async Task ForwardsMethodsIncludingHeadAndCustomTokens(string method)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var request = new HttpRequestMessage(new HttpMethod(method), session.LocalEndpoint + "echo");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        if (method == "HEAD") Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        else
            Assert.Equal(method,
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("method").GetString());
    }

    [Theory]
    [InlineData("encoded/a%2Fb?empty=&plus=%2B", "/mount/encoded/a%2Fb?empty=&plus=%2B")]
    [InlineData("encoded/caf%C3%A9/", "/mount/encoded/caf%C3%A9/")]
    public async Task PreservesEscapedPathAndQueryInSupportedUriStack(string target, string expected)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        var echo = await client.GetFromJsonAsync<JsonElement>(session.LocalEndpoint + target);
        Assert.Equal(expected, echo.GetProperty("rawTarget").GetString());
    }

    [Fact]
    public async Task ForwardsPrefixQueryAuthBodyAndUpstreamHostWithoutSpoofedForwardingHeaders()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var profile = Profile(upstream);
        var session = await proxy.StartAsync(profile);
        using var client = Client();
        using var request =
            new HttpRequestMessage(HttpMethod.Patch, session.LocalEndpoint + "echo?a=1&a=2&empty=&encoded=%2F%2B")
                { Content = new StringContent("{\"amount\":10}", Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer test-only");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "spoofed");
        request.Headers.TryAddWithoutValidation("Forwarded", "host=spoofed");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var echo = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/mount/echo", echo.GetProperty("path").GetString());
        Assert.Equal("?a=1&a=2&empty=&encoded=%2F%2B", echo.GetProperty("query").GetString());
        Assert.Equal("PATCH", echo.GetProperty("method").GetString());
        Assert.Equal("{\"amount\":10}", echo.GetProperty("body").GetString());
        Assert.Equal("Bearer test-only", echo.GetProperty("authorization").GetString());
        Assert.Equal(new Uri(upstream.Address).Authority, echo.GetProperty("host").GetString());
        Assert.Equal("", echo.GetProperty("forwarded").GetString());
        Assert.Single(proxy.History(profile.Id));
    }

    [Theory]
    [InlineData(201)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task PreservesUpstreamStatusAndBody(int status)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var profile = Profile(upstream);
        var session = await proxy.StartAsync(profile);
        using var client = Client();
        using var response = await client.GetAsync(session.LocalEndpoint + "status/" + status);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("upstream response", await response.Content.ReadAsStringAsync());
        Assert.Equal(ProxyState.Running, Assert.Single(proxy.Snapshots).State);
        Assert.Equal(1, upstream.Hits); // no automatic retry
    }

    [Fact]
    public async Task StreamsBinaryUploadsAndEnforcesBodyLimit()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream) with { MaxRequestBodyBytes = 1024 * 1024 });
        using var client = Client();
        var bytes = RandomNumberGenerator.GetBytes(512 * 1024);
        using var upload = new ByteArrayContent(bytes);
        using var response = await client.PostAsync(session.LocalEndpoint + "upload", upload);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        using var tooLarge = new ByteArrayContent(new byte[1024 * 1024 + 1]);
        using var rejected = await client.PostAsync(session.LocalEndpoint + "upload", tooLarge);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
    }

    [Fact]
    public async Task ReturnsSseBeforeTheUpstreamCompletes()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var response =
            await client.GetAsync(session.LocalEndpoint + "events", HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("data: first", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(upstream.ReleaseStream.Task.IsCompleted);
        upstream.ReleaseStream.SetResult();
        Assert.Contains("data: second", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task WebSocketEchoAndGracefulCloseWork()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new Uri(session.LocalEndpoint!.ToString().Replace("http://", "ws://") + "ws"),
            timeout.Token);
        await socket.SendAsync("hello"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        var buffer = new byte[16];
        var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
        Assert.Equal("hello", Encoding.UTF8.GetString(buffer, 0, result.Count));
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token);
    }

    [Fact]
    public async Task LocalBoundaryRejectsHostAndOriginBeforeReachingUpstream()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var origin = new HttpRequestMessage(HttpMethod.Get, session.LocalEndpoint);
        origin.Headers.Add("Origin", "https://unapproved.example");
        using var deniedOrigin = await client.SendAsync(origin);
        Assert.Equal(HttpStatusCode.Forbidden, deniedOrigin.StatusCode);
        using var host = new HttpRequestMessage(HttpMethod.Get, session.LocalEndpoint);
        host.Headers.Host = "unrelated.example:" + session.LocalEndpoint!.Port;
        using var deniedHost = await client.SendAsync(host);
        Assert.Equal(HttpStatusCode.BadRequest, deniedHost.StatusCode);
        Assert.Equal(0, upstream.Hits);
    }

    [Fact]
    public async Task RedirectsAreNotFollowedAndCookieJarIsNotShared()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var redirect = await client.GetAsync(session.LocalEndpoint + "redirect");
        Assert.Equal(HttpStatusCode.TemporaryRedirect, redirect.StatusCode);
        Assert.Equal(upstream.Address + "/mount/echo?q=1", redirect.Headers.Location!.ToString());
        Assert.Equal(1, upstream.Hits);
        using var cookies = await client.GetAsync(session.LocalEndpoint + "cookies");
        Assert.Equal(2, cookies.Headers.GetValues("Set-Cookie").Count());
        using var cleanClient = Client();
        var echo = await cleanClient.GetFromJsonAsync<JsonElement>(session.LocalEndpoint + "echo");
        Assert.Equal("", echo.GetProperty("cookie").GetString());
    }

    [Fact]
    public async Task AutomaticPortRetriesConflictWhileFixedPortFailsAndStopReleasesPort()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var fixedProfile = Profile(upstream) with { PortMode = PortMode.Fixed, PreferredPort = port };
        await Assert.ThrowsAsync<IOException>(() => proxy.StartAsync(fixedProfile));
        Assert.Equal(ProxyState.Faulted, Assert.Single(proxy.Snapshots).State);
        var automatic = Profile(upstream) with { LastPort = port };
        var session = await proxy.StartAsync(automatic);
        Assert.NotEqual(port, session.LocalEndpoint!.Port);
        await proxy.StopAsync(automatic.Id);
        using var reclaimed = new TcpListener(IPAddress.Loopback, session.LocalEndpoint.Port);
        reclaimed.Start();
        Assert.Equal(ProxyState.Stopped, proxy.Snapshots.Single(x => x.ProfileId == automatic.Id).State);
    }

    [Fact]
    public async Task AutomaticPortDoesNotMistakeTheUpstreamPortForItsOwnListener()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream) with { LastPort = new Uri(upstream.Address).Port });
        Assert.NotEqual(new Uri(upstream.Address).Port, session.LocalEndpoint!.Port);
        using var client = Client();
        using var response = await client.GetAsync(session.LocalEndpoint + "echo");
        response.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("/../escape")]
    [InlineData("/%2e%2e/escape")]
    [InlineData("//unrelated.example/path")]
    [InlineData("http://unrelated.example/path")]
    public async Task RejectsRawRequestTargetsThatEscapeTheConfiguredMount(string target)
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, session.LocalEndpoint!.Port);
        await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $"GET {target} HTTP/1.1\r\nHost: localhost:{session.LocalEndpoint.Port}\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(tcp.GetStream());
        Assert.Contains("400", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(0, upstream.Hits);
    }

    [Fact]
    public async Task SimultaneousStartsShareOneSessionAndProfilesRunIndependently()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var first = Profile(upstream);
        var starts = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => proxy.StartAsync(first)));
        Assert.Single(starts.Select(x => x.LocalEndpoint).Distinct());
        var other = Profile(upstream);
        var second = await proxy.StartAsync(other);
        Assert.NotEqual(starts[0].LocalEndpoint, second.LocalEndpoint);
        await proxy.StopAsync(first.Id);
        using var client = Client();
        using var response = await client.GetAsync(second.LocalEndpoint + "echo");
        response.EnsureSuccessStatusCode();
        var restart = await proxy.RestartAsync(other);
        Assert.Equal(ProxyState.Running, restart.State);
        Assert.Equal(second.LocalEndpoint, restart.LocalEndpoint);
    }

    [Fact]
    public async Task UpstreamCanBeOfflineAtStartupAndTimeoutsRemainRequestFailures()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager();
        var profile = Profile(upstream) with { ActivityTimeoutSeconds = 1 };
        var session = await proxy.StartAsync(profile);
        using var client = Client();
        using var timeout = await client.GetAsync(session.LocalEndpoint + "slow");
        Assert.Equal(HttpStatusCode.GatewayTimeout, timeout.StatusCode);
        await upstream.CancelledRequest.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ProxyState.Running, Assert.Single(proxy.Snapshots).State);

        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var offline = await proxy.StartAsync(new ProxyProfile
            { Name = "offline", UpstreamBaseUrl = $"http://127.0.0.1:{port}", Protocol = LocalProtocol.Http });
        using var refused = await client.GetAsync(offline.LocalEndpoint);
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains(proxy.History(offline.ProfileId), x => x.ErrorCategory == "ConnectionFailure");
    }

    [Fact]
    public async Task RejectsDirectAndManagedIndirectLoops()
    {
        await using var proxy = new ProxySessionManager();
        await Assert.ThrowsAsync<UserFacingException>(() => proxy.StartAsync(new ProxyProfile
        {
            Name = "self", UpstreamBaseUrl = "http://localhost:12490", Protocol = LocalProtocol.Http,
            PortMode = PortMode.Fixed, PreferredPort = 12490
        }));
        // A targets B's future endpoint, then B tries to target A's live endpoint.
        var first = await proxy.StartAsync(new ProxyProfile
            { Name = "a", UpstreamBaseUrl = "http://localhost:12491", Protocol = LocalProtocol.Http });
        await Assert.ThrowsAsync<UserFacingException>(() => proxy.StartAsync(new ProxyProfile
        {
            Name = "b", UpstreamBaseUrl = first.LocalEndpoint!.ToString(), Protocol = LocalProtocol.Http,
            PortMode = PortMode.Fixed, PreferredPort = 12491
        }));
    }

    [Fact]
    public async Task LocalHttpsValidatesWithAnExplicitTestTrustAnchorAndSupportsHttp2()
    {
        using var serverCertificate = new TestServerCertificate();
        var certificate = serverCertificate.Certificate;
        await using var upstream = await TestUpstream.StartAsync();
        await using var proxy = new ProxySessionManager(certificates: new TestCertificateProvider(certificate));
        var session = await proxy.StartAsync(Profile(upstream) with { Protocol = LocalProtocol.Https });
        using var handler = new SocketsHttpHandler { UseProxy = false };
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            CustomTrustStore = { certificate }
        };
        using var client = new HttpClient(handler)
        {
            DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        using var response = await client.GetAsync(session.LocalEndpoint + "echo");
        response.EnsureSuccessStatusCode();
        Assert.Equal(HttpVersion.Version20, response.Version);
        using var untrusted = Client();
        await Assert.ThrowsAsync<HttpRequestException>(() => untrusted.GetAsync(session.LocalEndpoint));
    }

    [Fact]
    public async Task UpstreamTlsValidationIsNotBypassed()
    {
        using var serverCertificate = new TestServerCertificate();
        var certificate = serverCertificate.Certificate;
        await using var upstream = await TestUpstream.StartAsync(certificate);
        await using var proxy = new ProxySessionManager();
        var session = await proxy.StartAsync(Profile(upstream));
        using var client = Client();
        using var response = await client.GetAsync(session.LocalEndpoint + "echo");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(0, upstream.Hits);
        Assert.Contains(proxy.History(session.ProfileId), x => x.ErrorCategory == "UpstreamTlsFailure");
    }

    private sealed class TestCertificateProvider(X509Certificate2 certificate) : ILocalCertificateProvider
    {
        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new X509Certificate2(certificate));
        }
    }
}
