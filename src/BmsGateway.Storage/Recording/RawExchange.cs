using System.Text;

namespace BmsGateway.Storage.Recording;

/// <summary>A command and the exact response that a controller gave to it.</summary>
public sealed class RawExchange
{
    public int Id { get; set; }
    public required string DeviceType { get; set; }
    public required string Ip { get; set; }

    /// <summary>Identifies the command. The same command always has the same key, even if its text differs.</summary>
    public required string LookupKey { get; set; }

    /// <summary>The command as readable text, without any secrets.</summary>
    public required string RawCommand { get; set; }

    /// <summary>The exact bytes, because the encoding that a controller claims to use may be wrong.</summary>
    public required byte[] RawResponse { get; set; }

    /// <summary>The HTTP status, or null for other connections.</summary>
    public int? StatusCode { get; set; }

    public string? ContentType { get; set; }

    /// <summary>False for errors and for answers that the client cannot use.</summary>
    public bool IsUsable { get; set; }

    public DateTime FirstSeen { get; set; }

    /// <summary>Later than <see cref="FirstSeen"/> if the controller repeated the same response.</summary>
    public DateTime LastSeen { get; set; }

    public string GetResponseText() => Encoding.UTF8.GetString(RawResponse);
}
