using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;

namespace BmsGateway.Cloud.Persistence.Sqlite;

public sealed class SqliteDeviceProvisioningStore(
    CloudDbContext db)
    : IDeviceProvisioningStore
{
    public async Task<DeviceProvisioningResult?> GetAsync(
        string deviceId,
        CancellationToken ct = default)
    {
        var entity = await db.DeviceProvisioning
            .FindAsync([deviceId], ct);

        return entity is null
            ? null
            : new DeviceProvisioningResult(
                entity.DeviceId,
                entity.AssignedHub);
    }

    public async Task SaveAsync(
        DeviceProvisioningResult result,
        CancellationToken ct = default)
    {
        var entity = await db.DeviceProvisioning
            .FindAsync([result.DeviceId], ct);

        if (entity is null)
        {
            db.DeviceProvisioning.Add(new DeviceProvisioningEntity
            {
                DeviceId = result.DeviceId,
                AssignedHub = result.AssignedHub
            });
        }
        else
        {
            entity.AssignedHub = result.AssignedHub;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(
        string deviceId,
        CancellationToken ct = default)
    {
        var entity = await db.DeviceProvisioning
            .FindAsync([deviceId], ct);

        if (entity is not null)
        {
            db.DeviceProvisioning.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }
}
