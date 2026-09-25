namespace BmsGateway.Cloud.Abstractions;

public interface ICloudEdgeDevice
{
    Task ConnectAsync(CancellationToken ct = default);
}
