using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Persistence.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Cloud.Persistence.Secure;

/// <summary>
/// Stores the provisioning result as JSON with the device key encrypted: DPAPI on Windows, AES-256-GCM elsewhere.
/// </summary>
/// <remarks>
/// The file is a cache. If it cannot be decrypted or parsed, <see cref="GetAsync"/> returns null
/// so that the caller provisions the device again. Files written by <see cref="JsonDeviceProvisioningStore"/>
/// are upgraded in place the first time they are read.
/// </remarks>
public sealed class SecureDeviceProvisioningStore : IDeviceProvisioningStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly ISecretProtector _protector;
    private readonly ILogger<SecureDeviceProvisioningStore> _logger;

    public SecureDeviceProvisioningStore(
        string filePath,
        ILogger<SecureDeviceProvisioningStore>? logger = null)
        : this(filePath, CreatePlatformProtector(filePath), logger)
    {
    }

    internal SecureDeviceProvisioningStore(
        string filePath,
        ISecretProtector protector,
        ILogger<SecureDeviceProvisioningStore>? logger = null)
    {
        _filePath = filePath;
        _protector = protector;
        _logger = logger ?? NullLogger<SecureDeviceProvisioningStore>.Instance;
    }

    public async Task<DeviceProvisioningResult?> GetAsync(
        string deviceId,
        CancellationToken ct = default)
    {
        if (!File.Exists(_filePath))
            return null;

        try
        {
            var stored = JsonSerializer.Deserialize<StoredProvisioning>(
                await File.ReadAllBytesAsync(_filePath, ct));

            if (stored is { Protection: null, DeviceKey: not null })
                return await UpgradeLegacyFileAsync(deviceId, ct);

            if (stored is not
                {
                    Protection: not null,
                    RegistrationId: not null,
                    DeviceId: not null,
                    AssignedHub: not null,
                    ProtectedDeviceKey: not null
                })
            {
                _logger.LogWarning("The stored Azure IoT provisioning is incomplete and will be ignored.");
                return null;
            }

            if (stored.DeviceId != deviceId)
                return null;

            if (stored.Protection != _protector.Scheme)
            {
                _logger.LogWarning(
                    "The stored Azure IoT provisioning uses protection {Stored}, but this system uses {Expected}. It will be ignored.",
                    stored.Protection,
                    _protector.Scheme);
                return null;
            }

            var deviceKey = await _protector.UnprotectAsync(
                stored.ProtectedDeviceKey,
                GetContext(deviceId),
                ct);

            return new DeviceProvisioningResult(
                stored.RegistrationId,
                stored.DeviceId,
                stored.AssignedHub,
                Encoding.UTF8.GetString(deviceKey),
                stored.ProvisionedAt);
        }
        catch (Exception e) when (e is JsonException or CryptographicException)
        {
            _logger.LogWarning(
                e,
                "The stored Azure IoT provisioning could not be read and will be ignored. " +
                "This is expected if the gateway now runs as a different user or on a different machine.");
            return null;
        }
    }

    public async Task SaveAsync(
        DeviceProvisioningResult result,
        CancellationToken ct = default)
    {
        var protectedDeviceKey = await _protector.ProtectAsync(
            Encoding.UTF8.GetBytes(result.DeviceKey),
            GetContext(result.DeviceId),
            ct);

        var stored = new StoredProvisioning
        {
            RegistrationId = result.RegistrationId,
            DeviceId = result.DeviceId,
            AssignedHub = result.AssignedHub,
            Protection = _protector.Scheme,
            ProtectedDeviceKey = protectedDeviceKey,
            ProvisionedAt = result.ProvisionedAt
        };

        await PrivateFile.WriteAsync(
            _filePath,
            JsonSerializer.SerializeToUtf8Bytes(stored, SerializerOptions),
            ct);
    }

    private async Task<DeviceProvisioningResult?> UpgradeLegacyFileAsync(string deviceId, CancellationToken ct)
    {
        var result = await new JsonDeviceProvisioningStore(_filePath).GetAsync(deviceId, ct);

        if (result is null)
            return null;

        try
        {
            await SaveAsync(result, ct);
            _logger.LogInformation("Upgraded the stored Azure IoT provisioning to {Scheme} protection.", _protector.Scheme);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // The key itself is usable, so stay online and try the upgrade again on the next read.
            _logger.LogError(e, "Could not encrypt the stored Azure IoT provisioning. The device key is still stored unprotected.");
        }

        return result;
    }

    private static ISecretProtector CreatePlatformProtector(string filePath) =>
        OperatingSystem.IsWindows()
            ? new DpapiSecretProtector()
            : new AesGcmSecretProtector(Path.ChangeExtension(filePath, ".key"));

    // Ties the encrypted key to this purpose and device, so it cannot be reused under another device ID.
    private static byte[] GetContext(string deviceId) =>
        Encoding.UTF8.GetBytes($"BmsGateway.DeviceKey.v1:{deviceId}");

    private sealed record StoredProvisioning
    {
        public string? RegistrationId { get; init; }
        public string? DeviceId { get; init; }
        public string? AssignedHub { get; init; }
        public string? Protection { get; init; }
        public byte[]? ProtectedDeviceKey { get; init; }
        public DateTimeOffset ProvisionedAt { get; init; }

        /// <summary>Only present in files written by <see cref="JsonDeviceProvisioningStore"/>.</summary>
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? DeviceKey { get; init; }
    }
}
