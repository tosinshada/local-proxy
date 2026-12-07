using Xunit;

namespace LocalApiProxy.Core.Tests;

public sealed class ProfileValidationTests
{
    [Theory]
    [InlineData("https://api.example.com", "https://api.example.com/")]
    [InlineData("https://api.example.com/v1", "https://api.example.com/v1/")]
    [InlineData("http://127.0.0.1:12345/v1/", "http://127.0.0.1:12345/v1/")]
    public void NormalizesMountPrefix(string input, string expected)
    {
        Assert.Equal(expected, ProfileValidator.NormalizeUpstream(input));
    }

    [Theory]
    [InlineData("ftp://api.example.com")]
    [InlineData("api.example.com")]
    [InlineData("https://user:secret@api.example.com")]
    [InlineData("https://api.example.com/v1?token=secret")]
    [InlineData("https://api.example.com/#fragment")]
    [InlineData("https://api.example.com/?")]
    [InlineData("https:\\api.example.com")]
    public void RejectsAmbiguousOrSecretBearingUpstreams(string input)
    {
        Assert.Throws<ArgumentException>(() => ProfileValidator.NormalizeUpstream(input));
    }

    [Fact]
    public void FixedPortRequiresValidPortAndOriginsRequireOriginOnly()
    {
        var profile = new ProxyProfile
            { Name = "test", UpstreamBaseUrl = "https://api.example.com", PortMode = PortMode.Fixed };
        Assert.Throws<ArgumentException>(() => ProfileValidator.Validate(profile));
        Assert.Throws<ArgumentException>(() => ProfileValidator.Validate(profile with { PreferredPort = 65536 }));
        Assert.Throws<ArgumentException>(() =>
            ProfileValidator.Validate(profile with
            {
                PreferredPort = 12345, AllowedOrigins = ["http://localhost:5173/path"]
            }));
        Assert.Throws<ArgumentException>(() =>
            ProfileValidator.Validate(profile with { PreferredPort = 12345, AllowedOrigins = ["*"] }));
    }

    [Fact]
    public void SnapshotsOriginListRatherThanKeepingMutableInput()
    {
        var input = new List<string> { "http://localhost:5173/", "http://localhost:5173" };
        var validated = ProfileValidator.Validate(new ProxyProfile
            { Name = "test", UpstreamBaseUrl = "https://api.example.com", AllowedOrigins = input });
        input.Clear();
        Assert.Equal(["http://localhost:5173"], validated.AllowedOrigins);
    }
}
