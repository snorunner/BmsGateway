using System.Security.Cryptography.X509Certificates;

namespace BmsGateway.Cloud.Auth;

public interface ICertificateProvider
{
    X509Certificate2 GetX509Certificate2();
}
