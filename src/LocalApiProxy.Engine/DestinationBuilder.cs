namespace LocalApiProxy.Engine;

internal static class DestinationBuilder
{
    public static bool TryBuild(string destinationPrefix, string rawTarget, out Uri? destination)
    {
        destination = null;
        if (!rawTarget.StartsWith('/') || rawTarget.StartsWith("//", StringComparison.Ordinal) ||
            rawTarget.Contains('\\') || rawTarget.Contains('#') || rawTarget.Any(char.IsControl)) return false;
        var prefix = new Uri(destinationPrefix);
        if (!Uri.TryCreate(destinationPrefix.TrimEnd('/') + rawTarget, UriKind.Absolute, out var candidate))
            return false;
        // URI canonicalization must not allow dot segments to escape the configured upstream mount.
        if (candidate.Scheme != prefix.Scheme || candidate.Host != prefix.Host || candidate.Port != prefix.Port ||
            !candidate.AbsolutePath.StartsWith(prefix.AbsolutePath, StringComparison.Ordinal)) return false;
        destination = candidate;
        return true;
    }
}
