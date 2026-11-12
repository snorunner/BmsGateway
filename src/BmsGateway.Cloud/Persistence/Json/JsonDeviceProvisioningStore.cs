using System.Text.Json;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;

namespace BmsGateway.Cloud.Persistence.Json;

public sealed class JsonDeviceProvisioningStore(string filePath) : IDeviceProvisioningStore
{
    private readonly string _filePath = filePath;

    private static string Scramble(string original)
    {
        return new string([.. original.Select(c => c switch
        {
            >= 'a' and <= 'z' => (char)('a' + ((c - 'a' + 13) % 26)),
            >= 'A' and <= 'Z' => (char)('A' + ((c - 'A' + 13) % 26)),
            _ => c
        })]);
    }

    private static string UnScramble(string scrambled)
    {
        return Scramble(scrambled);
    }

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

        if (result is null)
            return null;

        var unscrambledResult = result with
        {
            DeviceKey = UnScramble(result.DeviceKey)
        };

        if (unscrambledResult.DeviceId != deviceId)
            return null;

        return unscrambledResult;
    }

    public async Task SaveAsync(
        DeviceProvisioningResult result,
        CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(_filePath);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await using var stream = File.Create(_filePath);

        var scrambledResult = result with
        {
            DeviceKey = Scramble(result.DeviceKey)
        };

        await JsonSerializer.SerializeAsync(
            stream,
            scrambledResult,
            new JsonSerializerOptions
            {
                WriteIndented = true
            },
            ct);
    }
}

