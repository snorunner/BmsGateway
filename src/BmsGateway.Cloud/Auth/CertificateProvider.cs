using System.Collections;
using System.Security.Cryptography.X509Certificates;
namespace BmsGateway.Cloud.Auth;

public class CertificateProvider(IEnumerable<ICertificateSource> sources) : ICertificateProvider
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
            finally
            {
                ;
            }
        }
        throw new InvalidOperationException("No valid certificates were found");
    }
}
