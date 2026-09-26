using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Persistence.Json;
using BmsGateway.App.Factories;

namespace BmsGateway.App.Extensions;

public static class CloudServiceExtensions
{
    public static IServiceCollection AddCloudServices(
        this IServiceCollection services)
    {
        services.AddSingleton<IDeviceProvisioningStore>(_ =>
            new JsonDeviceProvisioningStore(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "Data",
                    "cloudpersistence.json")));

        services.AddSingleton<CloudEdgeDeviceFactory>();

        services.AddSingleton<ICloudEdgeDevice>(sp =>
            sp.GetRequiredService<CloudEdgeDeviceFactory>()
                .CreateAzure());

        return services;
    }
}
