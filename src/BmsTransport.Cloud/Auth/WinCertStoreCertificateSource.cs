// TODO: implement
// using System.Security.Cryptography.X509Certificates;
// using System.Security.Principal;
// using System.Runtime.InteropServices;

// namespace BmsTransport.Cloud.Auth;

// public sealed class WinCertStoreCertificateSource : ICertificateSource
// {
//     private readonly string _subjectName;
//     private readonly ILogger<WinCertStoreCertificateSource> _logger;

//     public WinCertStoreCertificateSource(
//         IOptions<AzureSettings> azureSettings,
//         ILogger<WinCertStoreCertificateSource> logger)
//     {
//         _subjectName = azureSettings.Value.certificate_subject;
//         _logger = logger;

//         _logger.LogInformation("Certificate subject configured as: {Subject}", _subjectName);
//     }

//     public X509Certificate2? LoadX509Certificate2()
//     {
//         _logger.LogInformation("Opening CurrentUser My certificate store.");
//         if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
//             _logger.LogInformation("Running as: {User}", WindowsIdentity.GetCurrent().Name);

//         using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
//         store.Open(OpenFlags.ReadOnly);

//         _logger.LogInformation("Store opened. Total certificates found: {Count}", store.Certificates.Count);

//         var certs = store.Certificates
//             .Find(X509FindType.FindBySubjectName, _subjectName, validOnly: false);

//         _logger.LogInformation("Matching certificates found: {Count}", certs.Count);

//         var selected = certs
//             .Cast<X509Certificate2>()
//             .FirstOrDefault();

//         if (selected == null)
//         {
//             _logger.LogWarning("No matching certificate found.");
//         }
//         else
//         {
//             _logger.LogInformation("Found valid certificate!");
//         }

//         return selected;
//     }
// }
