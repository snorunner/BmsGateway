using BmsGateway.App.Options;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Auth;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Persistence.Secure;
using BmsGateway.App.Factories;
using Microsoft.Extensions.Options;
using System.Security.Cryptography.X509Certificates;

namespace BmsGateway.App.Extensions;

public static class CloudServiceExtensions
{
    public static IServiceCollection AddCloudServices(
        this IServiceCollection services)
    {
        services.AddSingleton<IDeviceProvisioningStore>(sp =>
            new SecureDeviceProvisioningStore(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "Data",
                    "cloudpersistence.json"),
                sp.GetRequiredService<ILogger<SecureDeviceProvisioningStore>>()));

        services.AddSingleton(CreateCertificateProvider);

        services.AddSingleton<CloudEdgeDeviceFactory>();

        services.AddSingleton<ICloudEdgeDevice>(sp =>
            sp.GetRequiredService<CloudEdgeDeviceFactory>()
                .CreateAzure());

        return services;
    }

    private static ICertificateProvider CreateCertificateProvider(IServiceProvider sp)
    {
        var options = sp.GetRequiredService<IOptions<AzureOptions>>().Value;
        var storeLogger = sp.GetRequiredService<ILogger<WinCertStoreCertificateSource>>();
        var sources = new List<ICertificateSource>();

        if (!string.IsNullOrWhiteSpace(options.CertificatePath))
            sources.Add(new PfxFileCertificateSource(
                options.CertificatePath, sp.GetRequiredService<ILogger<PfxFileCertificateSource>>()));

        sources.Add(new WinCertStoreCertificateSource(options.CertificateSubject, StoreLocation.CurrentUser, storeLogger));
        sources.Add(new WinCertStoreCertificateSource(options.CertificateSubject, StoreLocation.LocalMachine, storeLogger));

        return new CertificateProvider(sources, sp.GetRequiredService<ILogger<CertificateProvider>>());
    }
}
