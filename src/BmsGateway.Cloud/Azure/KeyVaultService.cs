using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using BmsGateway.Cloud.Auth;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Cloud.Azure;

public sealed class KeyVaultService
{
    private readonly ILogger<KeyVaultService> _logger;
    private readonly SecretClient _secretClient;
    private readonly string _secretName;

    public KeyVaultService(
        ICertificateProvider certificateProvider,
        string keyvaultName,
        string tenantId,
        string clientId,
        string secretName,
        ILogger<KeyVaultService> logger)
    {
        string keyvaultUrl = $"https://{keyvaultName}.vault.azure.net/";
        var clientCertificateCredential = new ClientCertificateCredential(
            tenantId,
            clientId,
            certificateProvider.GetX509Certificate2());

        _logger = logger;

        _secretName = secretName;

        _secretClient = new SecretClient(
            new Uri(keyvaultUrl),
            clientCertificateCredential);
    }

    public async Task<string> GetDeviceProvisioningEnrollmentGroupKeyAsync(CancellationToken ct = default)
    {
        // Not cached, so that a rotated key is picked up without a restart.
        _logger.LogInformation("Retrieving Azure KeyVault secret for the Device Provisioning enrollment group key.");
        KeyVaultSecret secret = await _secretClient.GetSecretAsync(name: _secretName, cancellationToken: ct);
        _logger.LogInformation("Successfully retrieved the Azure KeyVault secret for the Device Provisioning enrollment group key.");
        return secret.Value;
    }
}
