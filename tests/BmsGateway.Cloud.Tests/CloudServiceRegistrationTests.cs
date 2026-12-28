using BmsGateway.App.Extensions;
using BmsGateway.App.Factories;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Persistence.Secure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BmsGateway.Cloud.Tests;

public sealed class CloudServiceRegistrationTests
{
    private static IServiceCollection CreateServices() =>
        new ServiceCollection().AddLogging().AddOptions().AddCloudServices();

    [Fact]
    public void Registers_the_secure_store()
    {
        using var provider = CreateServices().BuildServiceProvider();

        Assert.IsType<SecureDeviceProvisioningStore>(provider.GetRequiredService<IDeviceProvisioningStore>());
        Assert.NotNull(provider.GetRequiredService<CloudEdgeDeviceFactory>());
    }

    // The factory used to construct its own store, which made the registration above irrelevant.
    [Fact]
    public void Device_factory_takes_its_store_from_the_container()
    {
        var services = CreateServices();
        services.RemoveAll<IDeviceProvisioningStore>();
        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<CloudEdgeDeviceFactory>());

        Assert.Contains(nameof(IDeviceProvisioningStore), error.Message);
    }
}
