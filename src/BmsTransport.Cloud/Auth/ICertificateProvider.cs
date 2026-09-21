using System.Security.Cryptography.X509Certificates;

namespace BmsTransport.Cloud.Auth;

public interface ICertificateProvider
{
    X509Certificate2 GetX509Certificate2();
}
