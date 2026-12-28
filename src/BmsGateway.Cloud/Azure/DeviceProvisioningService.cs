using Microsoft.Extensions.Logging;
using Microsoft.Azure.Devices.Provisioning.Client;
using Microsoft.Azure.Devices.Provisioning.Client.Transport;
using Microsoft.Azure.Devices.Shared;
using System.Security.Cryptography;
using System.Text;
using BmsGateway.Cloud.Abstractions;

namespace BmsGateway.Cloud.Azure;

public sealed class DeviceProvisioningService
{
    private readonly Func<CancellationToken, Task<string>> _getGroupKey;
    private readonly RegisterDevice _register;
    private readonly IDeviceProvisioningStore _store;
    private readonly ILogger<DeviceProvisioningService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly string _deviceId;
    private bool _isRejected;
    private DateTimeOffset? _lastReplacement;

    /// <summary>
    /// The shortest time between two attempts to replace a rejected key. A device that is disabled in
    /// Azure stays rejected however often it is provisioned.
    /// </summary>
    private static readonly TimeSpan ReplacementInterval = TimeSpan.FromHours(1);

    /// <summary>Registers the device with Azure and returns its registration ID and hub.</summary>
    internal delegate Task<(string RegistrationId, string AssignedHub)> RegisterDevice(
        string deviceKey, CancellationToken ct);

    public DeviceProvisioningService(
        KeyVaultService keyVaultService,
        IDeviceProvisioningStore store,
        string deviceId,
        string scopeId,
        ILogger<DeviceProvisioningService> logger,
        TimeProvider? timeProvider = null)
        : this(
            keyVaultService.GetDeviceProvisioningEnrollmentGroupKeyAsync,
            (deviceKey, ct) => RegisterWithDpsAsync(deviceId, scopeId, deviceKey, logger, ct),
            store,
            deviceId,
            logger,
            timeProvider)
    {
    }

    /// <summary>Lets tests replace Key Vault and the Device Provisioning Service.</summary>
    internal DeviceProvisioningService(
        Func<CancellationToken, Task<string>> getGroupKey,
        RegisterDevice register,
        IDeviceProvisioningStore store,
        string deviceId,
        ILogger<DeviceProvisioningService> logger,
        TimeProvider? timeProvider = null)
    {
        _getGroupKey = getGroupKey;
        _register = register;
        _store = store;
        _deviceId = deviceId;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<DeviceProvisioningResult> ProvisionAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Provisioning Azure IoT device.");

        // Not cached: after a key rotation, an old group key would only produce another rejected device key.
        var keyBytes = Convert.FromBase64String(await _getGroupKey(ct));
        using var hmac = new HMACSHA256(keyBytes);
        var deviceKeyBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(_deviceId ?? String.Empty));
        var deviceKey = Convert.ToBase64String(deviceKeyBytes);

        var (registrationId, assignedHub) = await _register(deviceKey, ct);

        var result = new DeviceProvisioningResult(
            RegistrationId: registrationId,
            DeviceId: _deviceId ?? "Unconfigured",
            AssignedHub: assignedHub,
            DeviceKey: deviceKey,
            ProvisionedAt: _timeProvider.GetUtcNow());

        await _store.SaveAsync(result, ct);

        return result;
    }

    private static async Task<(string RegistrationId, string AssignedHub)> RegisterWithDpsAsync(
        string deviceId, string scopeId, string deviceKey, ILogger logger, CancellationToken ct)
    {
        var security = new SecurityProviderSymmetricKey(
            registrationId: deviceId,
            primaryKey: deviceKey,
            secondaryKey: null
        );

        var transport = new ProvisioningTransportHandlerMqtt();

        var provisioningDeviceClient = ProvisioningDeviceClient.Create(
            globalDeviceEndpoint: "global.azure-devices-provisioning.net",
            idScope: scopeId,
            securityProvider: security,
            transport: transport
        );

        var registrationResult = await provisioningDeviceClient.RegisterAsync(ct);

        logger.LogInformation("Azure DPS registration result: {result}.", registrationResult.Status);

        if (registrationResult.Status != ProvisioningRegistrationStatusType.Assigned)
        {
            throw new Exception($"DPS registration failed: {registrationResult.Status}");
        }

        return (registrationResult.DeviceId, registrationResult.AssignedHub);
    }

    /// <summary>
    /// Reports that IoT Hub rejected the current key, so that the next <see cref="GetOrProvisionAsync"/>
    /// replaces it, at most once per <see cref="ReplacementInterval"/>.
    /// </summary>
    public void ReportRejected() => _isRejected = true;

    public async Task<DeviceProvisioningResult> GetOrProvisionAsync(CancellationToken ct = default)
    {
        var existing = await _store.GetAsync(
            _deviceId,
            ct);

        if (existing is not null)
        {
            // Cleared even if replacing fails: the stored key is then tried again, and reported again if still rejected.
            var isRejected = _isRejected;
            _isRejected = false;

            if (isRejected)
            {
                var now = _timeProvider.GetUtcNow();

                if (_lastReplacement is null || now - _lastReplacement >= ReplacementInterval)
                {
                    _logger.LogWarning(
                        "Azure rejected the stored key for hub {AssignedHub}. Provisioning the device again.",
                        existing.AssignedHub);

                    _lastReplacement = now;

                    // The stored key is only overwritten when this succeeds.
                    return await ProvisionAsync(ct);
                }

                _logger.LogWarning(
                    "Azure rejected the stored key for hub {AssignedHub}. The device was already provisioned again at {LastReplacement}, so the stored key is tried again for now.",
                    existing.AssignedHub,
                    _lastReplacement);
            }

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
