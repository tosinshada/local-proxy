using LocalApiProxy.Core;
using Microsoft.AspNetCore.Http;

namespace LocalApiProxy.Engine;

internal static class LocalBrowserPolicy
{
    // Returns an error category when the request is rejected, and marks local preflight completion.
    public static string? Apply(HttpContext context, ProxyProfile profile, out bool completed)
    {
        completed = false;
        var origin = context.Request.Headers.Origin.ToString();
        var sameOrigin = string.Equals(origin, $"{context.Request.Scheme}://{context.Request.Host}",
            StringComparison.OrdinalIgnoreCase);
        var allowed = origin.Length > 0 && origin != "null" && (sameOrigin ||
                                                                profile.AllowedOrigins.Contains(origin,
                                                                    StringComparer.OrdinalIgnoreCase));
        if (context.Request.Headers.Origin.Count > 0 && !allowed)
        {
            context.Response.StatusCode = 403;
            completed = true;
            return "OriginDenied";
        }

        if (!profile.LocalCorsEnabled || context.WebSockets.IsWebSocketRequest) return null;

        // Run after the upstream response transform, including on transport-error responses.
        context.Response.OnStarting(() =>
        {
            foreach (var key in context.Response.Headers.Keys
                         .Where(x => x.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)).ToArray())
                context.Response.Headers.Remove(key);
            AddVary(context.Response, "Origin");
            if (allowed && context.Items.ContainsKey(typeof(LocalBrowserPolicy)))
            {
                context.Response.Headers.AccessControlAllowOrigin = origin;
                if (profile.AllowCredentials) context.Response.Headers.AccessControlAllowCredentials = "true";
                if (context.Items[typeof(LocalBrowserPolicy)] is true)
                {
                    context.Response.Headers.AccessControlAllowMethods = string.Join(", ", profile.AllowedMethods);
                    if (profile.AllowedRequestHeaders.Count > 0)
                        context.Response.Headers.AccessControlAllowHeaders =
                            string.Join(", ", profile.AllowedRequestHeaders);
                    context.Response.Headers.AccessControlMaxAge = "600";
                    AddVary(context.Response, "Access-Control-Request-Method", "Access-Control-Request-Headers");
                }
                else if (profile.ExposedResponseHeaders.Count > 0)
                {
                    context.Response.Headers.AccessControlExposeHeaders =
                        string.Join(", ", profile.ExposedResponseHeaders);
                }
            }

            return Task.CompletedTask;
        });
        if (!allowed || sameOrigin) return null;
        var requestedMethod = context.Request.Headers.AccessControlRequestMethod.ToString();
        var preflight = HttpMethods.IsOptions(context.Request.Method) &&
                        context.Request.Headers.ContainsKey("Access-Control-Request-Method");
        if (preflight)
        {
            var headers = context.Request.Headers.AccessControlRequestHeaders.ToString()
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!profile.AllowedMethods.Contains(requestedMethod, StringComparer.Ordinal) ||
                headers.Any(x => !x.All(ProfileValidator.IsHttpTokenCharacter) ||
                                 !profile.AllowedRequestHeaders.Contains(x, StringComparer.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 403;
                completed = true;
                return "CorsPreflightDenied";
            }

            context.Items[typeof(LocalBrowserPolicy)] = true;
            context.Response.StatusCode = 204;
            completed = true;
            return null;
        }

        if (!profile.AllowedMethods.Contains(context.Request.Method, StringComparer.Ordinal))
        {
            context.Response.StatusCode = 403;
            completed = true;
            return "CorsMethodDenied";
        }

        context.Items[typeof(LocalBrowserPolicy)] = false;
        return null;
    }

    private static void AddVary(HttpResponse response, params string[] names)
    {
        var values = response.Headers.Vary.ToString()
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (values.Contains("*")) return;
        response.Headers.Vary = string.Join(", ", values.Concat(names).Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
