using System.Security.Cryptography.X509Certificates;

namespace BmsGateway.Cloud.Auth;

public static class CertificateValidator
{
    /// <summary>Whether the certificate has a private key and is within its dates.</summary>
    public static bool IsValid(X509Certificate2 certificate, DateTimeOffset now) =>
        // The certificate returns its dates in local time.
        certificate.HasPrivateKey &&
        certificate.NotBefore.ToUniversalTime() <= now.UtcDateTime &&
        certificate.NotAfter.ToUniversalTime() >= now.UtcDateTime;

    /// <summary>
    /// Returns the valid certificate that expires last. One named exactly <paramref name="subjectName"/> goes
    /// first, because searching a store by subject also finds names that only contain it.
    /// </summary>
    public static X509Certificate2? SelectBest(
        IEnumerable<X509Certificate2> certificates, string subjectName, DateTimeOffset now) =>
        certificates
            .Where(c => IsValid(c, now))
            .OrderByDescending(c => string.Equals(
                c.GetNameInfo(X509NameType.SimpleName, forIssuer: false), subjectName, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.NotAfter)
            .FirstOrDefault();
}
