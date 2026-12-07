namespace LocalApiProxy.Core;

public enum LocalProtocol
{
    Https,
    Http
}

public enum PortMode
{
    Automatic,
    Fixed
}

public enum ProxyState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Faulted
}

public sealed record ProxyProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required string UpstreamBaseUrl { get; init; }
    public LocalProtocol Protocol { get; init; } = LocalProtocol.Https;
    public PortMode PortMode { get; init; }
    public int? PreferredPort { get; init; }
    public int? LastPort { get; init; }
    public bool AutoStart { get; init; }
    public int ConnectTimeoutSeconds { get; init; } = 10;
    public int ActivityTimeoutSeconds { get; init; } = 120;
    public long MaxRequestBodyBytes { get; init; } = 100 * 1024 * 1024;
    public bool RewriteRedirects { get; init; }
    public bool ForwardedHeaders { get; init; }
    public bool LocalCorsEnabled { get; init; }
    public bool AllowCredentials { get; init; }
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];

    public IReadOnlyList<string> AllowedMethods { get; init; } =
        ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];

    public IReadOnlyList<string> AllowedRequestHeaders { get; init; } = ["Authorization", "Content-Type"];
    public IReadOnlyList<string> ExposedResponseHeaders { get; init; } = ["Location", "Retry-After", "X-Request-Id"];
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; init; } = DateTime.UtcNow;
}

public static class ProfileValidator
{
    public static ProxyProfile Validate(ProxyProfile profile)
    {
        if (profile.Id == Guid.Empty) throw new ArgumentException("Profile ID is required.");
        if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 200)
            throw new ArgumentException("Profile name must contain 1–200 characters.");
        if (!Enum.IsDefined(profile.Protocol) || !Enum.IsDefined(profile.PortMode))
            throw new ArgumentException("Invalid protocol or port mode.");
        var upstream = NormalizeUpstream(profile.UpstreamBaseUrl);
        if (profile.PortMode == PortMode.Fixed && profile.PreferredPort is null)
            throw new ArgumentException("Fixed port mode requires a port.");
        if (profile.PreferredPort is < 1 or > 65535 || profile.LastPort is < 1 or > 65535)
            throw new ArgumentException("Ports must be between 1 and 65535.");
        if (profile.ConnectTimeoutSeconds is < 1 or > 3600 || profile.ActivityTimeoutSeconds is < 1 or > 86400)
            throw new ArgumentException(
                "Connection timeout must be 1–3600 seconds; inactivity timeout 1–86400 seconds.");
        if (profile.MaxRequestBodyBytes < 1) throw new ArgumentException("Request size must be positive.");
        var origins = profile.AllowedOrigins.Select(NormalizeOrigin).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var methods = NormalizeTokens(profile.AllowedMethods, true);
        if (methods.Count == 0) throw new ArgumentException("At least one allowed method is required.");
        return profile with
        {
            Name = profile.Name.Trim(),
            UpstreamBaseUrl = upstream,
            AllowedOrigins = Array.AsReadOnly(origins),
            AllowedMethods = methods,
            AllowedRequestHeaders = NormalizeTokens(profile.AllowedRequestHeaders, false),
            ExposedResponseHeaders = NormalizeTokens(profile.ExposedResponseHeaders, false)
        };
    }

    private static IReadOnlyList<string> NormalizeTokens(IReadOnlyList<string> values, bool methods)
    {
        if (values.Count > 100) throw new ArgumentException("Limit each browser policy list to 100 values.");
        var tokens = values.Select(x => x.Trim()).ToArray();
        if (tokens.Any(x => x.Length is 0 or > 200 || x == "*" || !x.All(IsHttpTokenCharacter)))
            throw new ArgumentException(
                "Methods and header names must be HTTP tokens, without wildcards or line breaks.");
        return Array.AsReadOnly(tokens.Select(x => methods ? x.ToUpperInvariant() : x)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static bool IsHttpTokenCharacter(char c)
    {
        return char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c);
    }

    public static string NormalizeUpstream(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\\') || value.Any(char.IsControl) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) || value.Contains('?') || value.Contains('#'))
            throw new ArgumentException("Enter an absolute HTTP/S base URL without credentials, query, or fragment.");
        // A trailing slash makes the upstream an explicit mount prefix, never a file name.
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
    }

    private static string NormalizeOrigin(string value)
    {
        var normalized = NormalizeUpstream(value);
        var uri = new Uri(normalized);
        if (uri.AbsolutePath != "/") throw new ArgumentException("An allowed origin cannot contain a path.");
        return uri.GetLeftPart(UriPartial.Authority);
    }
}
