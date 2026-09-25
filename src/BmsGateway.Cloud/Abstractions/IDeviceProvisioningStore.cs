using BmsGateway.Cloud.Azure;

namespace BmsGateway.Cloud.Abstractions;

public interface IDeviceProvisioningStore
{
    Task<DeviceProvisioningResult?> GetAsync(
        string deviceId,
        CancellationToken ct = default);

    Task SaveAsync(
        DeviceProvisioningResult result,
        CancellationToken ct = default);

    Task DeleteAsync(
        string deviceId,
        CancellationToken ct = default);
}
