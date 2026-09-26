using System.Text.Json;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;

namespace BmsGateway.Cloud.Persistence.Json;

public sealed class JsonDeviceProvisioningStore(string filePath) : IDeviceProvisioningStore
{
    private readonly string _filePath = filePath;

    public async Task<DeviceProvisioningResult?> GetAsync(
        string deviceId,
        CancellationToken ct = default)
    {
        if (!File.Exists(_filePath))
            return null;

        await using var stream = File.OpenRead(_filePath);

        var result =
            await JsonSerializer.DeserializeAsync<DeviceProvisioningResult>(
                stream,
                cancellationToken: ct);

        if (result is null || result.DeviceId != deviceId)
            return null;

        return result;
    }

    public async Task SaveAsync(
        DeviceProvisioningResult result,
        CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(_filePath);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await using var stream = File.Create(_filePath);

        await JsonSerializer.SerializeAsync(
            stream,
            result,
            new JsonSerializerOptions
            {
                WriteIndented = true
            },
            ct);
    }
}

