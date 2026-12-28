using System.Security.Cryptography;

namespace BmsGateway.Cloud.Persistence.Secure;

/// <summary>
/// AES-256-GCM with a random key kept in a separate file, for systems without DPAPI.
/// </summary>
/// <remarks>
/// On Unix the key file is readable by its owner only (0600). Unlike DPAPI, the key is still on disk:
/// anyone who can read files as the gateway's account, or as root, can decrypt the data.
/// </remarks>
internal sealed class AesGcmSecretProtector(string keyFilePath) : ISecretProtector
{
    private const int KeySize = 32;
    private static readonly int NonceSize = AesGcm.NonceByteSizes.MaxSize;
    private static readonly int TagSize = AesGcm.TagByteSizes.MaxSize;

    private readonly string _keyFilePath = keyFilePath;

    public string Scheme => "aes-256-gcm";

    // Output layout: nonce | tag | ciphertext
    public async Task<byte[]> ProtectAsync(byte[] plaintext, byte[] context, CancellationToken ct = default)
    {
        var key = await ReadKeyAsync(ct) ?? await CreateKeyAsync(ct);

        var output = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(
            nonce,
            plaintext,
            ciphertext: output.AsSpan(NonceSize + TagSize),
            tag: output.AsSpan(NonceSize, TagSize),
            associatedData: context);

        return output;
    }

    public async Task<byte[]> UnprotectAsync(byte[] ciphertext, byte[] context, CancellationToken ct = default)
    {
        if (ciphertext.Length < NonceSize + TagSize)
            throw new CryptographicException("The protected data is too short.");

        var key = await ReadKeyAsync(ct)
            ?? throw new CryptographicException("The encryption key file is missing or invalid.");

        var plaintext = new byte[ciphertext.Length - NonceSize - TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            nonce: ciphertext.AsSpan(0, NonceSize),
            ciphertext: ciphertext.AsSpan(NonceSize + TagSize),
            tag: ciphertext.AsSpan(NonceSize, TagSize),
            plaintext: plaintext,
            associatedData: context);

        return plaintext;
    }

    private async Task<byte[]?> ReadKeyAsync(CancellationToken ct)
    {
        if (!File.Exists(_keyFilePath))
            return null;

        var key = await File.ReadAllBytesAsync(_keyFilePath, ct);
        return key.Length == KeySize ? key : null;
    }

    private async Task<byte[]> CreateKeyAsync(CancellationToken ct)
    {
        var key = RandomNumberGenerator.GetBytes(KeySize);
        await PrivateFile.WriteAsync(_keyFilePath, key, ct);
        return key;
    }
}
