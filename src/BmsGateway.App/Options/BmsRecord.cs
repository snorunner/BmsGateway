using System.ComponentModel.DataAnnotations;

namespace BmsGateway.App.Options;

public record BmsRecord : IValidatableObject
{
    [IPv4Address]
    public string Ip { get; set; } = "127.0.0.1";
    public BmsType BmsType { get; set; } = BmsType.Danfoss;

    /// <summary>The TCP port of a serial device server. Only for <see cref="BmsType.VeederRootTls350"/>.</summary>
    [Range(1, 65535)]
    public int? Port { get; set; }

    /// <summary>
    /// A secret: 6 characters, or empty if the console does not require one. Only for
    /// <see cref="BmsType.VeederRootTls350"/>.
    /// </summary>
    [RegularExpression("[ -~]{6}", ErrorMessage = "The {0} must be 6 printable ASCII characters, or empty.")]
    public string? SecurityCode { get; set; }

    /// <summary>Refuses settings that would be ignored.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (BmsType == BmsType.VeederRootTls350)
            yield break;

        if (Port is not null)
            yield return new ValidationResult($"{nameof(Port)} cannot be set for {BmsType}.", [nameof(Port)]);

        if (!string.IsNullOrEmpty(SecurityCode))
            yield return new ValidationResult($"{nameof(SecurityCode)} cannot be set for {BmsType}.", [nameof(SecurityCode)]);
    }

    /// <summary>Replaces the generated version, which would include the security code.</summary>
    public sealed override string ToString() => $"{BmsType} {Ip}";
}
