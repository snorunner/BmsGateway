using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Cloud.Auth;

public sealed class PfxFileCertificateSource(
    string path,
    ILogger<PfxFileCertificateSource> logger,
    string? password = null,
    TimeProvider? timeProvider = null) : ICertificateSource
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public X509Certificate2? LoadX509Certificate2()
    {
        if (!File.Exists(path))
        {
            logger.LogWarning("The certificate file {Path} does not exist.", path);
            return null;
        }

        var cert = X509CertificateLoader.LoadPkcs12(
            File.ReadAllBytes(path),
            password,
            X509KeyStorageFlags.MachineKeySet |
            X509KeyStorageFlags.Exportable |
            X509KeyStorageFlags.EphemeralKeySet);

        if (CertificateValidator.IsValid(cert, _timeProvider.GetUtcNow()))
            return cert;

        logger.LogWarning(
            "The certificate file {Path} cannot be used: it is expired, not valid yet, or has no private key.", path);
        cert.Dispose();
        return null;
    }
}
