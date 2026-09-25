using Microsoft.Extensions.Logging;
using Microsoft.Azure.Devices.Client;
using Microsoft.Azure.Devices.Provisioning.Client;
using Microsoft.Azure.Devices.Provisioning.Client.Transport;
using Microsoft.Azure.Devices.Shared;
using System.Security.Cryptography;
using System.Text;
using BmsTransport.Cloud.Auth;

namespace BmsTransport.Cloud.Azure;

public class DeviceProvisioningService(
    KeyVaultService keyVaultService,
    string deviceId,
    string scopeId,
    ILogger<DeviceProvisioningService> logger)
{
    private readonly KeyVaultService _keyVaultService = keyVaultService;
    private readonly ILogger<DeviceProvisioningService> _logger = logger;
    private DeviceClient? _deviceClient;
    private string? _groupKey;
    private string? _hostName;
    private string? _deviceId = deviceId;
    private readonly string? _scopeId = scopeId;
    private ProvisioningDeviceClient? _provisioningDeviceClient;

    public async Task<DeviceClient> ProvisionDeviceAsync(string secretName, CancellationToken ct = default)
    {
        if (_deviceClient != null)
            return _deviceClient;

        _logger.LogInformation("Provisioning Azure IoT device.");

        if (string.IsNullOrEmpty(_groupKey))
            _groupKey = await _keyVaultService.GetDeviceProvisioningEnrollmentGroupKeyAsync(secretName);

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

        _provisioningDeviceClient = ProvisioningDeviceClient.Create(
            globalDeviceEndpoint: "global.azure-devices-provisioning.net",
            idScope: _scopeId,
            securityProvider: security,
            transport: transport
        );

        var registrationResult = await _provisioningDeviceClient.RegisterAsync(ct);

        _logger.LogInformation("Azure DPS registration result: {result}.", registrationResult.Status);

        if (registrationResult.Status != ProvisioningRegistrationStatusType.Assigned)
        {
            throw new Exception($"DPS registration failed: {registrationResult.Status}");
        }

        _hostName = registrationResult.AssignedHub;
        _deviceId = registrationResult.DeviceId;

        var auth = new DeviceAuthenticationWithRegistrySymmetricKey(
            _deviceId,
            deviceKey
        );

        _deviceClient = DeviceClient.Create(_hostName, auth, TransportType.Mqtt);

        _logger.LogInformation("Azure IoT device has been successfully provisioned in IoTHub.");
        return _deviceClient;
    }
}
