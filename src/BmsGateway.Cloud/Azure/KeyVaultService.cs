using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using BmsGateway.Cloud.Auth;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Cloud.Azure;

public sealed class KeyVaultService
{
    private readonly ILogger<KeyVaultService> _logger;
    private readonly ICertificateProvider _certificateProvider;
    private readonly string _keyvaultName;
    private readonly string _tenantId;
    private readonly string _clientId;
    private readonly string _secretName;

    public KeyVaultService(
        ICertificateProvider certificateProvider,
        string keyvaultName,
        string tenantId,
        string clientId,
        string secretName,
        ILogger<KeyVaultService> logger)
    {
        _certificateProvider = certificateProvider;
        _keyvaultName = keyvaultName;
        _tenantId = tenantId;
        _clientId = clientId;
        _secretName = secretName;
        _logger = logger;

        try
        {
            CreateSecretClient();
        }
        catch (Exception e)
        {
            // Only needed to provision the device. Checked here so that a problem is visible before that.
            _logger.LogWarning(
                e,
                "Key Vault cannot be used, probably because there is no valid certificate. Polling continues, and so does sending to Azure if a device key is stored. The device cannot be provisioned until this is solved.");
        }
    }

    private SecretClient CreateSecretClient() =>
        new(
            new Uri($"https://{_keyvaultName}.vault.azure.net/"),
            new ClientCertificateCredential(_tenantId, _clientId, _certificateProvider.GetX509Certificate2()));

    public async Task<string> GetDeviceProvisioningEnrollmentGroupKeyAsync(CancellationToken ct = default)
    {
        // Created each time, so that a certificate installed or renewed later is found without a restart.
        var secretClient = CreateSecretClient();

        // Not cached, so that a rotated key is picked up without a restart.
        _logger.LogInformation("Retrieving Azure KeyVault secret for the Device Provisioning enrollment group key.");
        KeyVaultSecret secret = await secretClient.GetSecretAsync(name: _secretName, cancellationToken: ct);
        _logger.LogInformation("Successfully retrieved the Azure KeyVault secret for the Device Provisioning enrollment group key.");
        return secret.Value;
    }
}
