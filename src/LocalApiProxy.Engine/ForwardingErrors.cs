using Yarp.ReverseProxy.Forwarder;

namespace LocalApiProxy.Engine;

internal static class ForwardingErrors
{
    public static string Classify(ForwarderError error, Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is not HttpRequestException request) continue;
            return request.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "DnsFailure",
                HttpRequestError.ConnectionError => "ConnectionFailure",
                HttpRequestError.SecureConnectionError => "UpstreamTlsFailure",
                _ => error.ToString()
            };
        }

        return error.ToString();
    }
}
