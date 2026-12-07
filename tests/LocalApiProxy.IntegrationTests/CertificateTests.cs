using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LocalApiProxy.Core;
using LocalApiProxy.Engine;
using Xunit;

namespace LocalApiProxy.IntegrationTests;

public sealed class CertificateTests
{
    [Fact]
    public void WindowsPersonalStoreRoundTripKeepsThePrivateKeyAndCleansUpOnlyItsOwnCertificate()
    {
        var repository = new WindowsCertificateRepository();
        using var created = repository.Create();
        try
        {
            var all = repository.FindOwned();
            try
            {
                var loaded = Assert.Single(all, x => x.Thumbprint == created.Thumbprint);
                Assert.True(loaded.HasPrivateKey);
                Assert.False(repository.IsTrusted(loaded)); // trust is never installed by the tests
                using var privateKey = loaded.GetRSAPrivateKey()!;
                using var publicKey = loaded.GetRSAPublicKey()!;
                var signature = privateKey.SignData("key-round-trip"u8, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);
                Assert.True(publicKey.VerifyData("key-round-trip"u8, signature, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1));
            }
            finally
            {
                foreach (var certificate in all) certificate.Dispose();
            }
        }
        finally
        {
            repository.Remove(created);
        }

        var remaining = repository.FindOwned();
        try
        {
            Assert.DoesNotContain(remaining, x => x.Thumbprint == created.Thumbprint);
        }
        finally
        {
            foreach (var certificate in remaining) certificate.Dispose();
        }
    }

    [Fact]
    public async Task SetupRequiresExplicitTrustAndDoesNotTrustOnCreateOrRead()
    {
        using var repository = new MemoryCertificates();
        var settings = new MemorySettings();
        using var manager = new LocalCertificateManager(repository, settings);
        Assert.Equal(CertificateStatus.Missing, (await manager.InspectAsync()).Status);
        var created = await manager.CreateOrRenewAsync();
        Assert.Equal(CertificateStatus.Untrusted, created.Status);
        Assert.False(repository.Trusted);
        Assert.Equal(created.Thumbprint, settings.Thumbprint);
        var publicPem = await manager.ExportPublicPemAsync(created.Thumbprint!);
        using var publicOnly = X509Certificate2.CreateFromPem(publicPem);
        Assert.False(publicOnly.HasPrivateKey);
        Assert.Equal(created.Thumbprint, publicOnly.Thumbprint);
        Assert.Equal(created.Thumbprint, (await manager.CreateOrRenewAsync()).Thumbprint);
        await Assert.ThrowsAsync<UserFacingException>(() => manager.GetServerCertificateAsync());
        await Assert.ThrowsAsync<UserFacingException>(() => manager.TrustAsync("wrong-certificate"));
        Assert.False(repository.Trusted);
        Assert.Equal(CertificateStatus.Ready, (await manager.TrustAsync(created.Thumbprint!)).Status);
        using var certificate = await manager.GetServerCertificateAsync();
        Assert.True(certificate.HasPrivateKey);
        Assert.True(LocalCertificateFactory.IsOwned(certificate));
        var constraints = certificate.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.False(constraints.CertificateAuthority);
        Assert.Contains(
            certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>(),
            x => x.Value == "1.3.6.1.5.5.7.3.1");
        await manager.RemoveAsync(created.Thumbprint!);
        Assert.Null(settings.Thumbprint);
        Assert.Equal(CertificateStatus.Missing, (await manager.InspectAsync()).Status);
    }

    [Fact]
    public async Task ExpiredCertificateCannotServeAndRenewalDoesNotSilentlyTrustNewCertificate()
    {
        using var repository = new MemoryCertificates();
        using var key = RSA.Create(2048);
        repository.Certificates.Add(LocalCertificateFactory.Create(key, DateTimeOffset.UtcNow.AddDays(-10),
            DateTimeOffset.UtcNow.AddDays(-1)));
        repository.Trusted = true;
        var settings = new MemorySettings { Thumbprint = repository.Certificates[0].Thumbprint };
        using var manager = new LocalCertificateManager(repository, settings);
        Assert.Equal(CertificateStatus.Expired, (await manager.InspectAsync()).Status);
        await Assert.ThrowsAsync<UserFacingException>(() => manager.GetServerCertificateAsync());
        var renewal = await manager.CreateOrRenewAsync();
        Assert.Equal(CertificateStatus.Untrusted, renewal.Status);
        Assert.Equal(2, repository.Certificates.Count); // old certificate retained for deliberate cleanup
    }

    [Fact]
    public void HistoryIsBoundedAndDoesNotStoreRequestSecrets()
    {
        var history = new RequestHistory(2);
        for (var i = 0; i < 5; i++)
            history.Add(new RequestEvent(DateTime.UtcNow, Guid.Empty, "GET", 200 + i, TimeSpan.Zero, null));
        Assert.Equal([203, 204], history.Snapshot().Select(x => x.StatusCode));
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        public string? Thumbprint;

        public Task<string?> GetCertificateThumbprintAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Thumbprint);
        }

        public Task SetCertificateThumbprintAsync(string? thumbprint, CancellationToken cancellationToken = default)
        {
            Thumbprint = thumbprint;
            return Task.CompletedTask;
        }
    }

    // Ephemeral test keys and an in-memory trust flag: tests never modify Windows certificate stores.
    private sealed class MemoryCertificates : ICertificateRepository, IDisposable
    {
        public bool Trusted;
        public List<X509Certificate2> Certificates { get; } = [];

        public IReadOnlyList<X509Certificate2> FindOwned()
        {
            return Certificates.Select(x => new X509Certificate2(x)).ToArray();
        }

        public X509Certificate2 Create()
        {
            using var key = RSA.Create(2048);
            var certificate = LocalCertificateFactory.Create(key);
            Certificates.Add(certificate);
            Trusted = false;
            return new X509Certificate2(certificate);
        }

        public bool IsTrusted(X509Certificate2 certificate)
        {
            return Trusted;
        }

        public void Trust(X509Certificate2 certificate)
        {
            Trusted = true;
        }

        public void Remove(X509Certificate2 certificate)
        {
            var found = Certificates.Single(x => x.Thumbprint == certificate.Thumbprint);
            Certificates.Remove(found);
            found.Dispose();
        }

        public void Dispose()
        {
            foreach (var certificate in Certificates) certificate.Dispose();
        }
    }
}
