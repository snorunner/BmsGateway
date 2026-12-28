using BmsGateway.Storage.Telemetry;
using EFCore.BulkExtensions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BmsGateway.Storage.Tests;

/// <summary>A real SQLite database in a temporary file, deleted afterwards.</summary>
internal sealed class TempDatabase : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bmsgateway-test-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider _services;

    public TempDatabase(TimeProvider timeProvider)
    {
        _services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_path}"))
            .BuildServiceProvider();
        Reader = new DbReader(ScopeFactory, timeProvider);

        using var scope = ScopeFactory.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    public IServiceScopeFactory ScopeFactory => _services.GetRequiredService<IServiceScopeFactory>();

    public DbReader Reader { get; }

    /// <summary>Stores a value the way BmsHandler does.</summary>
    public async Task StoreAsync(string deviceKey, string value, DateTime timestamp)
    {
        using var scope = ScopeFactory.CreateScope();
        var row = new TelemetryRecord
        {
            Ip = "192.0.2.1",
            DeviceKey = deviceKey,
            DataKey = "value",
            DataValue = value,
            Source = "Test",
            Timestamp = timestamp
        };

        await scope.ServiceProvider.GetRequiredService<AppDbContext>().BulkInsertOrUpdateAsync([row]);
    }

    public Task<List<string>> GetDevicesAsync() =>
        QueryAsync(db => db.Telemetry.Select(x => x.DeviceKey));

    public Task<List<string>> GetSnapshotDevicesAsync() =>
        QueryAsync(db => db.TelemetrySnapshot.Select(x => x.DeviceKey));

    private async Task<List<string>> QueryAsync(Func<AppDbContext, IQueryable<string>> query)
    {
        using var scope = ScopeFactory.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>()).Order().ToListAsync();
    }

    public void Dispose()
    {
        _services.Dispose();

        // Pooled connections keep the file open.
        using (var connection = new SqliteConnection($"Data Source={_path}"))
            SqliteConnection.ClearPool(connection);

        File.Delete(_path);
    }
}
