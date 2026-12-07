using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LocalApiProxy.Engine;

namespace LocalApiProxy.IntegrationTests;

// Schannel needs a named key for a TLS server. It is deleted on disposal and never installed in a certificate/trust store.
internal sealed class TestServerCertificate : IDisposable
{
    private readonly CngKey key;

    public TestServerCertificate()
    {
        var parameters = new CngKeyCreationParameters { KeyUsage = CngKeyUsages.Signing | CngKeyUsages.Decryption };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        key = CngKey.Create(CngAlgorithm.Rsa, "LocalApiProxy-Tests-" + Guid.NewGuid().ToString("N"), parameters);
        using var rsa = new RSACng(key);
        Certificate = LocalCertificateFactory.Create(rsa);
    }

    public X509Certificate2 Certificate { get; }

    public void Dispose()
    {
        Certificate.Dispose();
        key.Delete();
        key.Dispose();
    }
}
