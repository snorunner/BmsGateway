namespace BmsGateway.Cloud.Persistence.Secure;

/// <summary>
/// Encrypts small secrets for storage on the local machine.
/// </summary>
internal interface ISecretProtector
{
    /// <summary>
    /// Identifier stored next to the ciphertext, so a file written with one scheme is never decrypted with another.
    /// </summary>
    string Scheme { get; }

    /// <param name="plaintext">The secret to encrypt.</param>
    /// <param name="context">Non-secret data the ciphertext is bound to. The same value is required to decrypt.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<byte[]> ProtectAsync(byte[] plaintext, byte[] context, CancellationToken ct = default);

    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The data was tampered with, or was protected by another user, machine, key or context.
    /// </exception>
    Task<byte[]> UnprotectAsync(byte[] ciphertext, byte[] context, CancellationToken ct = default);
}
