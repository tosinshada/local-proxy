using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LocalApiProxy.IntegrationTests;

internal sealed class TestUpstream(WebApplication app, string address) : IAsyncDisposable
{
    public int Hits;
    public string Address { get; } = address;
    public TaskCompletionSource ReleaseStream { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource CancelledRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask DisposeAsync()
    {
        ReleaseStream.TrySetResult();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public static async Task<TestUpstream> StartAsync(X509Certificate2? certificate = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener =>
        {
            if (certificate is not null) listener.UseHttps(certificate);
        }));
        var app = builder.Build();
        app.UseWebSockets();
        TestUpstream? upstream = null;
        app.Run(async context =>
        {
            Interlocked.Increment(ref upstream!.Hits);
            var path = context.Request.Path.Value!;
            if (path == "/mount/cors")
            {
                context.Response.Headers.AccessControlAllowOrigin = "*";
                context.Response.Headers.AccessControlAllowCredentials = "true";
                context.Response.Headers.AccessControlExposeHeaders = "X-Unrelated";
                context.Response.Headers.Vary = "Accept-Encoding";
                context.Response.Headers["X-Upstream-Id"] = "fixture-42";
            }

            if (path == "/mount/slow")
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), context.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    upstream.CancelledRequest.TrySetResult();
                }

                return;
            }

            if (path == "/mount/events")
            {
                context.Response.ContentType = "text/event-stream";
                await context.Response.WriteAsync("data: first\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await upstream.ReleaseStream.Task.WaitAsync(context.RequestAborted);
                await context.Response.WriteAsync("data: second\n\n", context.RequestAborted);
                return;
            }

            if (path == "/mount/ws" && context.WebSockets.IsWebSocketRequest)
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                var bytes = new byte[4096];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var message = await socket.ReceiveAsync(bytes.AsMemory(), context.RequestAborted);
                        if (message.MessageType == WebSocketMessageType.Close)
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "",
                                CancellationToken.None);
                            break;
                        }

                        await socket.SendAsync(bytes.AsMemory(0, message.Count), message.MessageType,
                            message.EndOfMessage, context.RequestAborted);
                    }
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
                {
                }

                return;
            }

            if (path == "/mount/upload")
            {
                await context.Request.Body.CopyToAsync(context.Response.Body, context.RequestAborted);
                return;
            }

            if (path == "/mount/hash-upload")
            {
                var hash = await SHA256.HashDataAsync(context.Request.Body, context.RequestAborted);
                await context.Response.WriteAsync(Convert.ToHexString(hash));
                return;
            }

            if (path == "/mount/download")
            {
                var buffer = new byte[64 * 1024];
                for (var i = 0; i < buffer.Length; i++) buffer[i] = (byte)(i % 251);
                for (var i = 0; i < 256; i++) await context.Response.Body.WriteAsync(buffer, context.RequestAborted);
                return;
            }

            if (path.StartsWith("/mount/status/", StringComparison.Ordinal))
            {
                context.Response.StatusCode = int.Parse(path.Split('/')[^1]);
                await context.Response.WriteAsync("upstream response");
                return;
            }

            if (path == "/mount/redirect")
            {
                context.Response.StatusCode = 307;
                context.Response.Headers.Location = context.Request.Query["to"].FirstOrDefault() ??
                                                    upstream.Address + "/mount/echo?q=1";
                return;
            }

            if (path == "/mount/cookies")
            {
                context.Response.Headers.Append("Set-Cookie", "one=1; Path=/; HttpOnly");
                context.Response.Headers.Append("Set-Cookie", "two=2; Path=/; HttpOnly");
            }

            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new
            {
                path,
                query = context.Request.QueryString.Value,
                method = context.Request.Method,
                body,
                host = context.Request.Host.Value,
                authorization = context.Request.Headers.Authorization.ToString(),
                cookie = context.Request.Headers.Cookie.ToString(),
                forwarded = context.Request.Headers["X-Forwarded-For"].ToString(),
                rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget,
                contentType = context.Request.ContentType,
                protocol = context.Request.Protocol
            });
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Single();
        upstream = new TestUpstream(app, address);
        return upstream;
    }
}
