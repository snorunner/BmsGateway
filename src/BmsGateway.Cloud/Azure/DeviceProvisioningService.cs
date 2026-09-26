using Microsoft.Extensions.Logging;
using Microsoft.Azure.Devices.Provisioning.Client;
using Microsoft.Azure.Devices.Provisioning.Client.Transport;
using Microsoft.Azure.Devices.Shared;
using System.Security.Cryptography;
using System.Text;
using BmsGateway.Cloud.Abstractions;

namespace BmsGateway.Cloud.Azure;

public sealed class DeviceProvisioningService(
    KeyVaultService keyVaultService,
    IDeviceProvisioningStore store,
    string deviceId,
    string scopeId,
    ILogger<DeviceProvisioningService> logger)
{
    private readonly KeyVaultService _keyVaultService = keyVaultService;
    private readonly IDeviceProvisioningStore _store = store;
    private readonly ILogger<DeviceProvisioningService> _logger = logger;
    private string? _groupKey;
    private readonly string _deviceId = deviceId;
    private string? _registrationID;
    private readonly string _scopeId = scopeId;

    public async Task<DeviceProvisioningResult> ProvisionAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Provisioning Azure IoT device.");

        if (string.IsNullOrEmpty(_groupKey))
            _groupKey = await _keyVaultService.GetDeviceProvisioningEnrollmentGroupKeyAsync(ct);

        var keyBytes = Convert.FromBase64String(_groupKey);
        using var hmac = new HMACSHA256(keyBytes);
        var deviceKeyBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(_deviceId ?? String.Empty));
        var deviceKey = Convert.ToBase64String(deviceKeyBytes);

        var security = new SecurityProviderSymmetricKey(
            registrationId: _deviceId,
            primaryKey: deviceKey,
            secondaryKey: null
        );

        var transport = new ProvisioningTransportHandlerMqtt();

        var provisioningDeviceClient = ProvisioningDeviceClient.Create(
            globalDeviceEndpoint: "global.azure-devices-provisioning.net",
            idScope: _scopeId,
            securityProvider: security,
            transport: transport
        );

        var registrationResult = await provisioningDeviceClient.RegisterAsync(ct);

        _logger.LogInformation("Azure DPS registration result: {result}.", registrationResult.Status);

        if (registrationResult.Status != ProvisioningRegistrationStatusType.Assigned)
        {
            throw new Exception($"DPS registration failed: {registrationResult.Status}");
        }

        _registrationID = registrationResult.DeviceId;

        var result = new DeviceProvisioningResult(
            RegistrationId: _registrationID,
            DeviceId: _deviceId ?? "Unconfigured",
            AssignedHub: registrationResult.AssignedHub,
            DeviceKey: deviceKey,
            ProvisionedAt: DateTimeOffset.UtcNow);

        await _store.SaveAsync(result, ct);

        return result;
    }

    public async Task<DeviceProvisioningResult> GetOrProvisionAsync(CancellationToken ct = default)
    {
        var existing = await _store.GetAsync(
            _deviceId,
            ct);

        if (existing is not null)
        {
            _logger.LogInformation(
                "Found existing Azure IoT provisioning for registration {RegistrationId} on hub {AssignedHub}.",
                existing.RegistrationId,
                existing.AssignedHub);

            return existing;
        }

        _logger.LogInformation(
            "No existing Azure IoT provisioning found for registration {DeviceId}.",
            _deviceId);

        return await ProvisionAsync(ct);
    }
}
