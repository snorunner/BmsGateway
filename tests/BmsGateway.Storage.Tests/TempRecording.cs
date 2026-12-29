using BmsGateway.Storage.Recording;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BmsGateway.Storage.Tests;

/// <summary>A real capture database in a temporary file, deleted afterwards.</summary>
internal sealed class TempRecording : IDisposable, IDbContextFactory<RecordingDbContext>
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bmsgateway-test-{Guid.NewGuid():N}.db");

    public TempRecording(int maxResponsesPerCommand = 20, TimeProvider? timeProvider = null)
    {
        Store = new RecordingStore(this, maxResponsesPerCommand, timeProvider);
        Store.EnsureCreated();
    }

    public RecordingStore Store { get; }

    /// <summary>Gets told about everything that is saved from then on.</summary>
    public List<IInterceptor> Interceptors { get; } = [];

    public RecordingDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<RecordingDbContext>()
            .UseSqlite($"Data Source={_path}")
            .AddInterceptors(Interceptors)
            .Options);

    /// <summary>Everything that was captured, oldest first.</summary>
    public List<RawExchange> GetAll()
    {
        using var db = CreateDbContext();
        return [.. db.Exchanges.AsNoTracking().OrderBy(e => e.Id)];
    }

    public void Dispose()
    {
        // Pooled connections keep the file open.
        using (var connection = new SqliteConnection($"Data Source={_path}"))
            SqliteConnection.ClearPool(connection);

        File.Delete(_path);
    }
}
