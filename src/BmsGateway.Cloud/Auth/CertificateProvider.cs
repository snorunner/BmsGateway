using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Cloud.Auth;

/// <summary>Returns the certificate of the first source that has a valid one.</summary>
public class CertificateProvider(
    IEnumerable<ICertificateSource> sources,
    ILogger<CertificateProvider>? logger = null) : ICertificateProvider
{
    public X509Certificate2 GetX509Certificate2()
    {
        foreach (var source in sources)
        {
            try
            {
                var cert = source.LoadX509Certificate2();
                if (cert != null)
                    return cert;
            }
            catch (Exception e)
            {
                logger?.LogWarning(e, "Could not read certificates from {Source}. Trying the next source.", source.GetType().Name);
            }
        }

        throw new InvalidOperationException("No valid certificates were found");
    }
}
