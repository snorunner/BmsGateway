using Microsoft.Extensions.Options;
using BmsGateway.App.Options;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Auth;
using BmsGateway.Cloud.Persistence.Json;
namespace BmsGateway.App.Factories;

public class CloudEdgeDeviceFactory
{
    private readonly IDeviceProvisioningStore _store;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ICertificateProvider _certificateProvider;
    private readonly AzureOptions _azureOptions;
    public CloudEdgeDeviceFactory(IOptions<AzureOptions> options, ILoggerFactory loggerFactory)
    {
        _azureOptions = options.Value;
        _loggerFactory = loggerFactory;
        _store = new JsonDeviceProvisioningStore(Path.Combine(AppContext.BaseDirectory, "Data", "cloudpersistence.json"));

        var certificateSources = new List<ICertificateSource>();

        var devCertPath = Path.Combine(
            "/home/henry/Projects/BmsGateway/src/BmsGateway.Cloud",
            "DevelopmentKeys",
            "CertificateTest.pfx");

        certificateSources.Add(new WinCertStoreCertificateSource(_azureOptions.CertificateSubject, _loggerFactory.CreateLogger<WinCertStoreCertificateSource>()));
        certificateSources.Add(new PfxFileCertificateSource(devCertPath, _loggerFactory.CreateLogger<PfxFileCertificateSource>()));

        _certificateProvider = new CertificateProvider(certificateSources);
    }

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
            logger: _loggerFactory.CreateLogger<AzureIotDevice>(),
            useCompression: _azureOptions.UseZstdBase64Compression);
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
