using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;

namespace BmsGateway.App.Options;

/// <summary>
/// Accepts only the usual notation of an IPv4 address, such as 192.168.1.10. .NET also reads "192.168.1" and
/// "192.168.1.010", but as other addresses than they appear to be. One notation per address also ensures that
/// a controller cannot be listed twice unnoticed.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class IPv4AddressAttribute()
    : ValidationAttribute("The {0} must be an IPv4 address without a port, such as 192.168.1.10.")
{
    public override bool IsValid(object? value) =>
        value is string text &&
        IPAddress.TryParse(text, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork &&
        address.ToString() == text;
}
