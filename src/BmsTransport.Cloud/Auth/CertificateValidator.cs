using System.Security.Cryptography.X509Certificates;

namespace BmsTransport.Cloud.Auth;

public static class CertificateValidator
{
    public static bool IsValid(X509Certificate2 certificate2)
    {
        var now = DateTime.UtcNow;
        return certificate2.NotBefore <= now && certificate2.NotAfter >= now;
    }
}
