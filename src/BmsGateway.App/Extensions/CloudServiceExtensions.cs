using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Persistence.Secure;
using BmsGateway.App.Factories;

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

        services.AddSingleton<CloudEdgeDeviceFactory>();

        services.AddSingleton<ICloudEdgeDevice>(sp =>
            sp.GetRequiredService<CloudEdgeDeviceFactory>()
                .CreateAzure());

        return services;
    }
}
