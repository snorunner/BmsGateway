using Microsoft.EntityFrameworkCore;

namespace BmsGateway.Storage.Recording;

public sealed class RecordingDbContext(DbContextOptions<RecordingDbContext> options) : DbContext(options)
{
    public DbSet<RawExchange> Exchanges { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RawExchange>(entity =>
        {
            entity.ToTable("Exchanges");
            entity.HasIndex(e => new { e.Ip, e.DeviceType, e.LookupKey });
        });
    }
}
