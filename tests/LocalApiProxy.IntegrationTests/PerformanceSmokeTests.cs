using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class PerformanceSmokeTests
{
    [Fact]
    public async Task ConcurrentProfilesAndLargeTransferProduceAMeasuredReportWithoutLosingRequests()
    {
        await using var upstream = await TestUpstream.StartAsync();
        await using var manager = new ProxySessionManager();
        var profiles = Enumerable.Range(0, 3).Select(i => new ProxyProfile
            {
                Name = "performance-" + i, UpstreamBaseUrl = upstream.Address + "/mount", Protocol = LocalProtocol.Http
            })
            .ToArray();
        var sessions = await Task.WhenAll(profiles.Select(x => manager.StartAsync(x)));
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(30) };
        var baseline = new List<double>();
        foreach (var _ in Enumerable.Range(0, 10))
        {
            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync(upstream.Address + "/mount/echo");
            response.EnsureSuccessStatusCode();
            baseline.Add(timer.Elapsed.TotalMilliseconds);
        }

        var memoryBefore = GC.GetTotalMemory(false);
        var total = Stopwatch.StartNew();
        var latency = await Task.WhenAll(Enumerable.Range(0, 100).Select(async i =>
        {
            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync(sessions[i % 3].LocalEndpoint + "echo");
            response.EnsureSuccessStatusCode();
            return timer.Elapsed.TotalMilliseconds;
        }));
        total.Stop();
        var bytes = RandomNumberGenerator.GetBytes(16 * 1024 * 1024);
        using var upload = new ByteArrayContent(bytes);
        using var uploaded = await client.PostAsync(sessions[0].LocalEndpoint + "hash-upload", upload);
        uploaded.EnsureSuccessStatusCode();
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), await uploaded.Content.ReadAsStringAsync());
        using var download = await client.GetAsync(sessions[0].LocalEndpoint + "download",
            HttpCompletionOption.ResponseHeadersRead);
        download.EnsureSuccessStatusCode();
        await using var stream = await download.Content.ReadAsStreamAsync();
        var hash = await SHA256.HashDataAsync(stream);
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        for (var i = 0; i < buffer.Length; i++) buffer[i] = (byte)(i % 251);
        for (var i = 0; i < 256; i++) expected.AppendData(buffer);
        Assert.Equal(expected.GetHashAndReset(), hash);
        Assert.Equal(3, manager.Snapshots.Count(x => x.State == ProxyState.Running));
        var ordered = latency.Order().ToArray();
        var report = new
        {
            timestampUtc = DateTime.UtcNow,
            profileCount = 3,
            concurrentRequests = 100,
            elapsedMs = total.Elapsed.TotalMilliseconds,
            requestsPerSecond = 100 / total.Elapsed.TotalSeconds,
            baselineMeanMs = baseline.Average(),
            proxyMeanMs = latency.Average(),
            proxyP95Ms = ordered[94],
            managedHeapBeforeBytes = memoryBefore,
            managedHeapAfterBytes = GC.GetTotalMemory(false),
            transferBytes = bytes.Length,
            transferSha256Verified = true,
            note =
                "Local smoke measurements include test-host and parallel-test load; not a production throughput guarantee."
        };
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.artifacts"));
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "performance.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}
