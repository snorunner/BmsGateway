using Microsoft.Extensions.Options;
using BmsGateway.App.Options;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Auth;
namespace BmsGateway.App.Factories;

public class CloudEdgeDeviceFactory(
    IOptions<AzureOptions> options,
    ICertificateProvider certificateProvider,
    ILoggerFactory loggerFactory,
    IDeviceProvisioningStore store)
{
    private readonly AzureOptions _azureOptions = options.Value;
    private readonly ICertificateProvider _certificateProvider = certificateProvider;
    private readonly ILoggerFactory _loggerFactory = loggerFactory;
    private readonly IDeviceProvisioningStore _store = store;

    public ICloudEdgeDevice CreateAzure()
    {
        var keyVaultService = new KeyVaultService(
            certificateProvider: _certificateProvider,
            keyvaultName: _azureOptions.VaultName,
            tenantId: _azureOptions.TenantId,
            clientId: _azureOptions.ClientId,
            secretName: _azureOptions.SecretName,
            logger: _loggerFactory.CreateLogger<KeyVaultService>());

        var deviceProvisioningService = new DeviceProvisioningService(
            keyVaultService: keyVaultService,
            store: _store,
            deviceId: _azureOptions.DeviceId,
            scopeId: _azureOptions.ScopeId,
            logger: _loggerFactory.CreateLogger<DeviceProvisioningService>());

        return new AzureIotDevice(
            deviceProvisioningService: deviceProvisioningService,
            logger: _loggerFactory.CreateLogger<AzureIotDevice>());
    }

    public static ICloudEdgeDevice CreateVoid()
    {
        throw new NotImplementedException("For future implementation.");
    }

    public static ICloudEdgeDevice CreateConsole()
    {
        throw new NotImplementedException("For future implementation.");
    }
}
