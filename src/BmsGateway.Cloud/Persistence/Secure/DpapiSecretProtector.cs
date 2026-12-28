using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace BmsGateway.Cloud.Persistence.Secure;

/// <summary>
/// Windows DPAPI, scoped to the account running the gateway. Windows owns the key,
/// so other accounts and other machines cannot decrypt the data.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DpapiSecretProtector : ISecretProtector
{
    // CurrentUser rather than LocalMachine: LocalMachine lets any account on the VM decrypt.
    private const DataProtectionScope Scope = DataProtectionScope.CurrentUser;

    public string Scheme => "dpapi-current-user";

    public Task<byte[]> ProtectAsync(byte[] plaintext, byte[] context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ProtectedData.Protect(plaintext, context, Scope));
    }

    public Task<byte[]> UnprotectAsync(byte[] ciphertext, byte[] context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ProtectedData.Unprotect(ciphertext, context, Scope));
    }
}
