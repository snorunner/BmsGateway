using System.ComponentModel.DataAnnotations;

namespace BmsGateway.App.Options;

public sealed class AzureOptions
{
    public const string SectionName = "Azure";

    [Required]
    public string TenantId { get; set; } = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Required]
    public string ClientId { get; set; } = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Required]
    public string DeviceId { get; set; } = "my-device-name";

    [Required]
    public string ScopeId { get; set; } = "XXXXXXXXXXX";

    [Required]
    public string SecretName { get; set; } = "my-vault-secret";

    [Required]
    public string VaultName { get; set; } = "my-vault-name";

    [Required]
    public string CertificateSubject { get; set; } = "my-certificate-subject";

    /// <summary>Optional PFX file without a password. Used before the certificate stores.</summary>
    public string? CertificatePath { get; set; }

    [Required]
    public bool UseZstdBase64Compression { get; set; } = true;
}