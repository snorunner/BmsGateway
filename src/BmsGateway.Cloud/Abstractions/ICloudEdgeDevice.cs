using System.Text.Json.Nodes;
namespace BmsGateway.Cloud.Abstractions;

public interface ICloudEdgeDevice
{
    Task ConnectAsync(CancellationToken ct = default);

    /// <summary>
    /// Sends the payload, in several messages if it is large. Stops at the first message that fails.
    /// </summary>
    Task<SendResult> SendAsync(JsonNode payload, CancellationToken ct = default);
}
