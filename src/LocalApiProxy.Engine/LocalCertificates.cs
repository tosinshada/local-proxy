using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LocalApiProxy.Core;

namespace LocalApiProxy.Engine;

public enum CertificateStatus
{
    Missing,
    Expired,
    PrivateKeyUnavailable,
    Untrusted,
    Ready,
    RenewalDue
}

public sealed record CertificateInfo(CertificateStatus Status, string? Thumbprint, DateTime? ExpiresUtc);

public interface ILocalCertificateProvider
{
    // Returned certificate belongs to the caller. Never establishes trust as a side effect.
    Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default);
}

public interface ILocalCertificateService : ILocalCertificateProvider
{
    Task<CertificateInfo> InspectAsync(CancellationToken cancellationToken = default);
    Task<CertificateInfo> CreateOrRenewAsync(CancellationToken cancellationToken = default);
    Task<CertificateInfo> TrustAsync(string expectedThumbprint, CancellationToken cancellationToken = default);
    Task<string> ExportPublicPemAsync(string expectedThumbprint, CancellationToken cancellationToken = default);
    Task RemoveAsync(string thumbprint, CancellationToken cancellationToken = default);
}

public interface ICertificateRepository
{
    IReadOnlyList<X509Certificate2> FindOwned();
    X509Certificate2 Create();
    bool IsTrusted(X509Certificate2 certificate);
    void Trust(X509Certificate2 certificate);
    void Remove(X509Certificate2 certificate);
}

public static class LocalCertificateFactory
{
    // App-specific OU avoids allocating a private extension OID and is understood by Windows certificate APIs.
    private const string Subject = "CN=localhost, OU=LocalApiProxy-1795c648-0431-47c0-9d05-c7195194ff89";
    private static readonly byte[] SubjectName = new X500DistinguishedName(Subject).RawData;

    public static bool IsOwned(X509Certificate2 certificate)
    {
        return certificate.SubjectName.RawData.AsSpan().SequenceEqual(SubjectName);
    }

    public static X509Certificate2 Create(RSA key, DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
    {
        var request = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(notBefore ?? DateTimeOffset.UtcNow.AddMinutes(-5),
            notAfter ?? DateTimeOffset.UtcNow.AddYears(1));
    }
}

public sealed class WindowsCertificateRepository : ICertificateRepository
{
    public IReadOnlyList<X509Certificate2> FindOwned()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var result = new List<X509Certificate2>();
        foreach (var cert in store.Certificates)
            if (LocalCertificateFactory.IsOwned(cert)) result.Add(cert);
            else cert.Dispose();
        return result;
    }

    public X509Certificate2 Create()
    {
        var parameters = new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing | CngKeyUsages.Decryption
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        using var key = CngKey.Create(CngAlgorithm.Rsa, "LocalApiProxy-" + Guid.NewGuid().ToString("N"), parameters);
        try
        {
            using var rsa = new RSACng(key);
            var cert = LocalCertificateFactory.Create(rsa);
            cert.FriendlyName = "LocalApiProxy localhost";
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(cert);
            return cert;
        }
        catch
        {
            key.Delete();
            throw;
        }
    }

    public bool IsTrusted(X509Certificate2 certificate)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        return chain.Build(certificate);
    }

    public void Trust(X509Certificate2 certificate)
    {
        RequireOwned(certificate);
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        using var publicCertificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
        store.Add(publicCertificate);
    }

    public void Remove(X509Certificate2 certificate)
    {
        RequireOwned(certificate);
        using (var root = new X509Store(StoreName.Root, StoreLocation.CurrentUser))
        {
            root.Open(OpenFlags.ReadWrite);
            root.Remove(certificate);
        }

        using (var personal = new X509Store(StoreName.My, StoreLocation.CurrentUser))
        {
            personal.Open(OpenFlags.ReadWrite);
            personal.Remove(certificate);
        }

        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is RSACng cng && cng.Key.KeyName?.StartsWith("LocalApiProxy-", StringComparison.Ordinal) == true)
            cng.Key.Delete();
    }

    private static void RequireOwned(X509Certificate2 certificate)
    {
        if (!LocalCertificateFactory.IsOwned(certificate))
            throw new InvalidOperationException("The certificate does not belong to LocalApiProxy.");
    }
}

public sealed class LocalCertificateManager(ICertificateRepository repository, IAppSettingsStore settings)
    : ILocalCertificateService, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public void Dispose()
    {
        gate.Dispose();
    }

    public Task<CertificateInfo> InspectAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(() => WithSelected(null, cert => Describe(cert)), cancellationToken);
    }

    public Task<CertificateInfo> CreateOrRenewAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            using var current = Select();
            if (current is not null && current.HasPrivateKey &&
                current.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
                current.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(30))
            {
                settings.SetCertificateThumbprintAsync(current.Thumbprint, cancellationToken).GetAwaiter().GetResult();
                return Describe(current);
            }

            using var created = repository.Create();
            // Previous certificate remains until the user explicitly removes it after renewal.
            settings.SetCertificateThumbprintAsync(created.Thumbprint, cancellationToken).GetAwaiter().GetResult();
            return Describe(created);
        }, cancellationToken);
    }

    public Task<CertificateInfo> TrustAsync(string expectedThumbprint, CancellationToken cancellationToken = default)
    {
        return RunAsync(() => WithSelected(expectedThumbprint, cert =>
        {
            if (cert is null || !cert.HasPrivateKey || cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow ||
                cert.NotBefore.ToUniversalTime() > DateTime.UtcNow)
                throw new UserFacingException("CertificateInvalid", "Create a valid certificate before trusting it.");
            repository.Trust(cert);
            var info = Describe(cert);
            if (info.Status is not (CertificateStatus.Ready or CertificateStatus.RenewalDue))
                throw new UserFacingException("CertificateTrustBlocked",
                    "Windows did not establish trust. User policy may block this certificate.");
            return info;
        }), cancellationToken);
    }

    public Task<string> ExportPublicPemAsync(string expectedThumbprint, CancellationToken cancellationToken = default)
    {
        return RunAsync(() => WithSelected(expectedThumbprint, cert => cert!.ExportCertificatePem()),
            cancellationToken);
    }

    public Task RemoveAsync(string thumbprint, CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            var all = repository.FindOwned();
            try
            {
                var cert = all.SingleOrDefault(x => x.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase))
                           ?? throw new UserFacingException("CertificateNotFound",
                               "No app-owned certificate matches that thumbprint.");
                repository.Remove(cert);
                if (settings.GetCertificateThumbprintAsync(cancellationToken).GetAwaiter().GetResult() ==
                    cert.Thumbprint)
                    settings.SetCertificateThumbprintAsync(null, cancellationToken).GetAwaiter().GetResult();
                return true;
            }
            finally
            {
                foreach (var cert in all) cert.Dispose();
            }
        }, cancellationToken);
    }

    public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            var certificate = Select() ?? throw new UserFacingException("CertificateMissing",
                "Local HTTPS certificate is missing. Run certificate create, then explicitly trust it.");
            var status = Describe(certificate).Status;
            if (status is CertificateStatus.Ready or CertificateStatus.RenewalDue) return certificate;
            certificate.Dispose();
            throw new UserFacingException("CertificateNotReady",
                $"Local HTTPS certificate is {status}. Complete certificate setup or explicitly use HTTP.");
        }, cancellationToken);
    }

    private X509Certificate2? Select()
    {
        var thumbprint = settings.GetCertificateThumbprintAsync().GetAwaiter().GetResult();
        var all = repository.FindOwned();
        var selected = all.FirstOrDefault(x => x.Thumbprint == thumbprint)
                       ?? all.OrderByDescending(x => x.NotAfter).FirstOrDefault();
        foreach (var cert in all)
            if (!ReferenceEquals(cert, selected))
                cert.Dispose();
        return selected;
    }

    private T WithSelected<T>(string? expected, Func<X509Certificate2?, T> action)
    {
        using var cert = Select();
        if (expected is not null &&
            (cert is null || !cert.Thumbprint.Equals(expected, StringComparison.OrdinalIgnoreCase)))
            throw new UserFacingException("CertificateChanged",
                "Certificate changed. Inspect it again before changing trust.");
        return action(cert);
    }

    private CertificateInfo Describe(X509Certificate2? cert)
    {
        if (cert is null) return new CertificateInfo(CertificateStatus.Missing, null, null);
        var expiry = cert.NotAfter.ToUniversalTime();
        var status = expiry <= DateTime.UtcNow || cert.NotBefore.ToUniversalTime() > DateTime.UtcNow
            ? CertificateStatus.Expired
            : !cert.HasPrivateKey
                ? CertificateStatus.PrivateKeyUnavailable
                : !repository.IsTrusted(cert)
                    ? CertificateStatus.Untrusted
                    : expiry <= DateTime.UtcNow.AddDays(30)
                        ? CertificateStatus.RenewalDue
                        : CertificateStatus.Ready;
        return new CertificateInfo(status, cert.Thumbprint, expiry);
    }

    private async Task<T> RunAsync<T>(Func<T> operation, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(operation, token).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
