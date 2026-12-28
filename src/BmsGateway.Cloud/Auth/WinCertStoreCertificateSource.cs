using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Cloud.Auth;

public sealed class WinCertStoreCertificateSource(
    string certificateSubject,
    StoreLocation location,
    ILogger<WinCertStoreCertificateSource> logger,
    TimeProvider? timeProvider = null) : ICertificateSource
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public X509Certificate2? LoadX509Certificate2()
    {
        // Other systems have no personal store for the whole machine, and opening it fails.
        if (location == StoreLocation.LocalMachine && !OperatingSystem.IsWindows())
            return null;

        if (OperatingSystem.IsWindows())
            logger.LogInformation("Running as: {User}", WindowsIdentity.GetCurrent().Name);

        using var store = new X509Store(StoreName.My, location);
        store.Open(OpenFlags.ReadOnly);

        var certs = store.Certificates
            .Find(X509FindType.FindBySubjectName, certificateSubject, validOnly: false);

        logger.LogInformation(
            "Certificates matching {Subject} in the {Location} store: {Count}", certificateSubject, location, certs.Count);

        var selected = CertificateValidator.SelectBest(certs, certificateSubject, _timeProvider.GetUtcNow());

        if (selected != null)
        {
            logger.LogInformation(
                "Using the certificate from the {Location} store that expires on {Expiry:u}.",
                location, selected.NotAfter.ToUniversalTime());
        }
        else if (certs.Count > 0)
        {
            logger.LogWarning(
                "The {Location} store has {Count} certificates matching {Subject}, but none can be used: they are expired, not valid yet, or have no private key.",
                location, certs.Count, certificateSubject);
        }

        return selected;
    }
}
