using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BmsGateway.Cloud.Azure;
using BmsGateway.Cloud.Persistence.Json;
using BmsGateway.Cloud.Persistence.Secure;

namespace BmsGateway.Cloud.Tests;

public sealed class SecureDeviceProvisioningStoreTests : IDisposable
{
    private const string DeviceId = "test-device";

    // Generated per run, so no key-shaped literal lives in the repository.
    private static readonly string DeviceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static readonly DeviceProvisioningResult Provisioning = new(
        RegistrationId: "test-registration",
        DeviceId: DeviceId,
        AssignedHub: "test-hub.azure-devices.net",
        DeviceKey: DeviceKey,
        ProvisionedAt: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"bmsgateway-tests-{Guid.NewGuid():N}");
    private string FilePath => Path.Combine(_directory, "Data", "cloudpersistence.json");
    private string KeyPath => Path.Combine(_directory, "Data", "cloudpersistence.key");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    /// <summary>The store as the application creates it: DPAPI on Windows, AES-GCM elsewhere.</summary>
    private SecureDeviceProvisioningStore CreatePlatformStore() => new(FilePath);

    /// <summary>The non-Windows variant. AES-GCM works everywhere, so this is testable on Windows too.</summary>
    private SecureDeviceProvisioningStore CreateAesStore() => new(FilePath, new AesGcmSecretProtector(KeyPath));

    private SecureDeviceProvisioningStore CreateStore(bool aes) => aes ? CreateAesStore() : CreatePlatformStore();

    private async Task<JsonObject> ReadFileAsync() =>
        JsonNode.Parse(await File.ReadAllTextAsync(FilePath))!.AsObject();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saved_result_is_returned_by_a_new_instance(bool aes)
    {
        await CreateStore(aes).SaveAsync(Provisioning);

        Assert.Equal(Provisioning, await CreateStore(aes).GetAsync(DeviceId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saving_again_replaces_the_result_and_leaves_no_temp_files(bool aes)
    {
        var store = CreateStore(aes);
        var updated = Provisioning with { AssignedHub = "other-hub.azure-devices.net" };

        await store.SaveAsync(Provisioning);
        await store.SaveAsync(updated);

        Assert.Equal(updated, await store.GetAsync(DeviceId));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_contains_neither_the_plain_nor_the_rot13_key(bool aes)
    {
        await CreateStore(aes).SaveAsync(Provisioning);

        var file = await ReadFileAsync();
        var values = file.Select(p => p.Value!.ToString()).ToList();
        var protectedBytes = Convert.FromBase64String(file["ProtectedDeviceKey"]!.ToString());

        Assert.False(file.ContainsKey("DeviceKey"));
        Assert.DoesNotContain(DeviceKey, values);
        Assert.DoesNotContain(Rot13(DeviceKey), values);
        Assert.Equal(-1, protectedBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(DeviceKey)));
    }

    [Fact]
    public async Task Missing_file_returns_null()
    {
        Assert.Null(await CreatePlatformStore().GetAsync(DeviceId));
    }

    [Fact]
    public async Task Other_device_id_returns_null()
    {
        var store = CreatePlatformStore();
        await store.SaveAsync(Provisioning);

        Assert.Null(await store.GetAsync("other-device"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "DeviceId": "test-device", "Protection": "dpapi-current-user" }""")]
    public async Task Unusable_file_returns_null_and_can_be_replaced(string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, contents);
        var store = CreatePlatformStore();

        Assert.Null(await store.GetAsync(DeviceId));

        await store.SaveAsync(Provisioning);
        Assert.Equal(Provisioning, await store.GetAsync(DeviceId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tampered_key_returns_null(bool aes)
    {
        var store = CreateStore(aes);
        await store.SaveAsync(Provisioning);

        var file = await ReadFileAsync();
        var bytes = Convert.FromBase64String(file["ProtectedDeviceKey"]!.ToString());
        bytes[^1] ^= 0xFF;
        file["ProtectedDeviceKey"] = Convert.ToBase64String(bytes);
        await File.WriteAllTextAsync(FilePath, file.ToJsonString());

        Assert.Null(await store.GetAsync(DeviceId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Key_cannot_be_moved_to_another_device_id(bool aes)
    {
        var store = CreateStore(aes);
        await store.SaveAsync(Provisioning);

        var file = await ReadFileAsync();
        file["DeviceId"] = "other-device";
        await File.WriteAllTextAsync(FilePath, file.ToJsonString());

        Assert.Null(await store.GetAsync("other-device"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_rot13_file_is_read_and_upgraded(bool aes)
    {
        await new JsonDeviceProvisioningStore(FilePath).SaveAsync(Provisioning);
        Assert.Equal(Rot13(DeviceKey), (await ReadFileAsync())["DeviceKey"]!.ToString());

        Assert.Equal(Provisioning, await CreateStore(aes).GetAsync(DeviceId));

        Assert.False((await ReadFileAsync()).ContainsKey("DeviceKey"));
        Assert.Equal(Provisioning, await CreateStore(aes).GetAsync(DeviceId));
    }

    [Fact]
    public async Task Legacy_file_is_still_usable_when_the_upgrade_fails()
    {
        await new JsonDeviceProvisioningStore(FilePath).SaveAsync(Provisioning);
        var before = await File.ReadAllTextAsync(FilePath);
        var store = new SecureDeviceProvisioningStore(FilePath, new FailingProtector());

        Assert.Equal(Provisioning, await store.GetAsync(DeviceId));
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task Cancelled_save_keeps_the_previous_file()
    {
        var store = CreatePlatformStore();
        await store.SaveAsync(Provisioning);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(
            Provisioning with { AssignedHub = "other-hub.azure-devices.net" },
            new CancellationToken(canceled: true)));

        Assert.Equal(Provisioning, await store.GetAsync(DeviceId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    [InlineData(32)]
    public async Task Aes_with_a_missing_invalid_or_different_key_file_returns_null_and_recovers(int? newKeyLength)
    {
        await CreateAesStore().SaveAsync(Provisioning);

        if (newKeyLength is { } length)
            await File.WriteAllBytesAsync(KeyPath, RandomNumberGenerator.GetBytes(length));
        else
            File.Delete(KeyPath);

        var store = CreateAesStore();
        Assert.Null(await store.GetAsync(DeviceId));

        await store.SaveAsync(Provisioning);
        Assert.Equal(Provisioning, await store.GetAsync(DeviceId));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task Windows_uses_dpapi_and_creates_no_key_file()
    {
        await CreatePlatformStore().SaveAsync(Provisioning);

        var file = await ReadFileAsync();
        Assert.Equal("dpapi-current-user", file["Protection"]!.ToString());
        Assert.False(File.Exists(KeyPath));

        // Decrypt with the Windows API directly, independent of the store.
        var decrypted = ProtectedData.Unprotect(
            Convert.FromBase64String(file["ProtectedDeviceKey"]!.ToString()),
            Encoding.UTF8.GetBytes($"BmsGateway.DeviceKey.v1:{DeviceId}"),
            DataProtectionScope.CurrentUser);
        Assert.Equal(DeviceKey, Encoding.UTF8.GetString(decrypted));
    }

    [WindowsFact]
    public async Task File_from_another_platform_returns_null()
    {
        await CreateAesStore().SaveAsync(Provisioning);

        Assert.Null(await CreatePlatformStore().GetAsync(DeviceId));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task Unix_uses_aes_with_owner_only_files()
    {
        await CreatePlatformStore().SaveAsync(Provisioning);

        Assert.Equal("aes-256-gcm", (await ReadFileAsync())["Protection"]!.ToString());
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(ownerOnly, File.GetUnixFileMode(KeyPath));
        Assert.Equal(ownerOnly, File.GetUnixFileMode(FilePath));
    }

    private static string Rot13(string value) => new([.. value.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
        >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
        _ => c
    })]);

    private sealed class FailingProtector : ISecretProtector
    {
        public string Scheme => "failing";

        public Task<byte[]> ProtectAsync(byte[] plaintext, byte[] context, CancellationToken ct = default) =>
            throw new CryptographicException("Test failure.");

        public Task<byte[]> UnprotectAsync(byte[] ciphertext, byte[] context, CancellationToken ct = default) =>
            throw new CryptographicException("Test failure.");
    }
}
