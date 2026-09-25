using Microsoft.EntityFrameworkCore;
namespace BmsGateway.Cloud.Persistence.Sqlite;

public sealed class CloudDbContext(
    DbContextOptions<CloudDbContext> options)
    : DbContext(options)
{
    public DbSet<DeviceProvisioningEntity> DeviceProvisioning =>
        Set<DeviceProvisioningEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeviceProvisioningEntity>()
            .HasKey(x => x.DeviceId);
    }
}
