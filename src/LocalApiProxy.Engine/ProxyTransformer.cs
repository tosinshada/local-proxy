using LocalApiProxy.Core;
using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Forwarder;

namespace LocalApiProxy.Engine;

internal sealed class ProxyTransformer(ProxyProfile profile) : HttpTransformer
{
    public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request,
        string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(context, request, destinationPrefix, cancellationToken);
        // Use Kestrel's raw origin-form target: PathString would double-encode a retained %2F.
        request.RequestUri = (Uri)context.Items[typeof(DestinationBuilder)]!;
        request.Headers.Host = null;
        foreach (var name in request.Headers.Select(x => x.Key).Where(IsForwarded).ToArray())
            request.Headers.Remove(name);
        if (profile.ForwardedHeaders)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", context.Connection.RemoteIpAddress?.ToString());
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", context.Request.Scheme);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", context.Request.Host.Value);
        }
    }

    private static bool IsForwarded(string name)
    {
        return name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase);
    }

    public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? response,
        CancellationToken cancellationToken)
    {
        var copyBody = await base.TransformResponseAsync(context, response, cancellationToken);
        if (!profile.RewriteRedirects || response?.Headers.Location is not { } location ||
            response.RequestMessage?.RequestUri is not { } destination)
            return copyBody;
        if (!Uri.TryCreate(destination, location, out var redirect)) return copyBody;
        var upstream = new Uri(profile.UpstreamBaseUrl);
        if (redirect.Scheme != upstream.Scheme || redirect.Host != upstream.Host || redirect.Port != upstream.Port)
            return copyBody;
        var mount = upstream.AbsolutePath.TrimEnd('/');
        if (redirect.AbsolutePath != mount &&
            !redirect.AbsolutePath.StartsWith(mount + "/", StringComparison.Ordinal)) return copyBody;
        var path = redirect.AbsolutePath[mount.Length..];
        context.Response.Headers.Location =
            $"{context.Request.Scheme}://{context.Request.Host}{(path.Length == 0 ? "/" : path)}{redirect.Query}{redirect.Fragment}";
        return copyBody;
    }
}
