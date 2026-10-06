using System.Text.Json.Nodes;
namespace BmsGateway.Cloud.Abstractions;

public interface ICloudEdgeDevice
{
    Task ConnectAsync(CancellationToken ct = default);
    Task SendAsync(JsonNode payload, CancellationToken ct = default);
}
