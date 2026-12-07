using System.Globalization;
using LocalApiProxy.Core;

namespace LocalApiProxy.App.ViewModels;

public sealed class ProfileEditorViewModel : ObservableObject
{
    private readonly ProxyProfile original;
    private readonly IReadOnlyList<ProxyProfile> others;
    private string error = "";
    private string name;
    private string upstream;

    public ProfileEditorViewModel(ProxyProfile? profile, IReadOnlyList<ProxyProfile> others)
    {
        original = profile ?? new ProxyProfile { Name = "", UpstreamBaseUrl = "" };
        this.others = others;
        name = original.Name;
        upstream = original.UpstreamBaseUrl;
        UseHttps = original.Protocol == LocalProtocol.Https;
        FixedPort = original.PortMode == PortMode.Fixed;
        Port = original.PreferredPort?.ToString() ?? "12490";
        AutoStart = original.AutoStart;
        ConnectTimeout = original.ConnectTimeoutSeconds.ToString();
        ActivityTimeout = original.ActivityTimeoutSeconds.ToString();
        MaxBodyMiB = ((decimal)original.MaxRequestBodyBytes / (1024 * 1024)).ToString(CultureInfo.CurrentCulture);
        RewriteRedirects = original.RewriteRedirects;
        ForwardedHeaders = original.ForwardedHeaders;
        CorsEnabled = original.LocalCorsEnabled;
        AllowCredentials = original.AllowCredentials;
        Origins = string.Join(Environment.NewLine, original.AllowedOrigins);
        Methods = string.Join(", ", original.AllowedMethods);
        RequestHeaders = string.Join(", ", original.AllowedRequestHeaders);
        ExposedHeaders = string.Join(", ", original.ExposedResponseHeaders);
    }

    public string Title => original.Name.Length == 0 ? "Add a proxy" : "Edit proxy";

    public string Name
    {
        get => name;
        set
        {
            Set(ref name, value);
            Notify(nameof(DuplicateWarning));
        }
    }

    public string Upstream
    {
        get => upstream;
        set
        {
            Set(ref upstream, value);
            Notify(nameof(DuplicateWarning));
        }
    }

    public string DuplicateWarning => others.Any(x => x.Id != original.Id &&
                                                      (x.Name.Equals(Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                                       x.UpstreamBaseUrl.TrimEnd('/')
                                                           .Equals(Upstream.Trim().TrimEnd('/'),
                                                               StringComparison.OrdinalIgnoreCase)))
        ? "A saved profile uses this name or upstream. You can still save a separate profile."
        : "";

    public bool UseHttps { get; set; }
    public bool FixedPort { get; set; }
    public string Port { get; set; }
    public bool AutoStart { get; set; }
    public string ConnectTimeout { get; set; }
    public string ActivityTimeout { get; set; }
    public string MaxBodyMiB { get; set; }
    public bool RewriteRedirects { get; set; }
    public bool ForwardedHeaders { get; set; }
    public bool CorsEnabled { get; set; }
    public bool AllowCredentials { get; set; }
    public string Origins { get; set; }
    public string Methods { get; set; }
    public string RequestHeaders { get; set; }
    public string ExposedHeaders { get; set; }

    public string Error
    {
        get => error;
        private set => Set(ref error, value);
    }

    public ProxyProfile? Validate()
    {
        try
        {
            if (CorsEnabled && string.IsNullOrWhiteSpace(Origins))
                throw new ArgumentException("Add at least one allowed origin when local browser access is enabled.");
            var profile = original with
            {
                Name = Name,
                UpstreamBaseUrl = Upstream,
                Protocol = UseHttps ? LocalProtocol.Https : LocalProtocol.Http,
                PortMode = FixedPort ? PortMode.Fixed : PortMode.Automatic,
                PreferredPort = FixedPort ? int.Parse(Port, CultureInfo.CurrentCulture) : null,
                AutoStart = AutoStart,
                ConnectTimeoutSeconds = int.Parse(ConnectTimeout, CultureInfo.CurrentCulture),
                ActivityTimeoutSeconds = int.Parse(ActivityTimeout, CultureInfo.CurrentCulture),
                MaxRequestBodyBytes =
                checked((long)(decimal.Parse(MaxBodyMiB, CultureInfo.CurrentCulture) * 1024 * 1024)),
                RewriteRedirects = RewriteRedirects,
                ForwardedHeaders = ForwardedHeaders,
                LocalCorsEnabled = CorsEnabled,
                AllowCredentials = AllowCredentials,
                AllowedOrigins = Origins.Split(['\r', '\n'],
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                AllowedMethods = Tokens(Methods),
                AllowedRequestHeaders = Tokens(RequestHeaders),
                ExposedResponseHeaders = Tokens(ExposedHeaders)
            };
            var validated = ProfileValidator.Validate(profile);
            Error = "";
            return validated;
        }
        catch (ArgumentException exception)
        {
            Error = exception.Message;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            Error = "Enter valid numbers for port, timeouts, and request size.";
        }

        return null;
    }

    private static string[] Tokens(string text)
    {
        return text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }
}
