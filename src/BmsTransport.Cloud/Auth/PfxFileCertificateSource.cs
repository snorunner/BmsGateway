using System.Security.Cryptography.X509Certificates;

namespace BmsTransport.Cloud.Auth;

public sealed class PfxFileCertificateSource(string path, string? password = null) : ICertificateSource
{
    private readonly string _path = path;
    private readonly string? _password = password;

    public X509Certificate2? LoadX509Certificate2()
    {
        if (!File.Exists(_path))
            return null;

        var cert = X509CertificateLoader.LoadPkcs12(
            File.ReadAllBytes(_path),
            _password,
            X509KeyStorageFlags.MachineKeySet |
            X509KeyStorageFlags.Exportable |
            X509KeyStorageFlags.EphemeralKeySet);

        return CertificateValidator.IsValid(cert) ? cert : null;
    }
}
