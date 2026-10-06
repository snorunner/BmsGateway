using System.Security.Cryptography.X509Certificates;

namespace BmsGateway.Cloud.Auth;

public interface ICertificateSource
{
    X509Certificate2? LoadX509Certificate2();
}
