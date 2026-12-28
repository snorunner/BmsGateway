using Microsoft.EntityFrameworkCore;
using EFCore.BulkExtensions;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;

namespace BmsGateway.Storage.Telemetry;

public class DbReader(IServiceScopeFactory serviceScopeFactory, TimeProvider? timeProvider = null)
{
    private readonly IServiceScopeFactory _serviceScopeFactory = serviceScopeFactory;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task ReplaceSnapshotAsync(CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.Database.ExecuteSqlRawAsync("DELETE FROM TelemetrySnapshot;", ct);

        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO TelemetrySnapshot (Ip, DeviceKey, DataKey, Source, DataValue, Timestamp)
            SELECT Ip, DeviceKey, DataKey, Source, DataValue, Timestamp
            FROM Telemetry;
        ", ct);
    }

    /// <summary>
    /// Deletes everything that has not been reported for the given time. Values that are still reported get a new
    /// timestamp on every read, even if they do not change.
    /// </summary>
    /// <returns>The number of values deleted.</returns>
    public async Task<int> CleanDbAsync(TimeSpan maxAge, CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var oldest = _timeProvider.GetUtcNow().UtcDateTime - maxAge;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var deleted = await db.Telemetry
            .Where(x => x.Timestamp < oldest)
            .ExecuteDeleteAsync(ct);

        // Timestamps in the snapshot show when a value was copied, not when it was last reported. A row that stays
        // behind would hide a device that returns with the same value.
        await db.TelemetrySnapshot
            .Where(s => !db.Telemetry.Any(x =>
                x.Ip == s.Ip && x.DeviceKey == s.DeviceKey && x.DataKey == s.DataKey))
            .ExecuteDeleteAsync(ct);

        await transaction.CommitAsync(ct);

        return deleted;
    }

    public async Task<JsonArray> GetDeltaAsync(CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Telemetry
            .AsNoTracking()
            .GroupJoin(
                db.TelemetrySnapshot,
                c => new { c.Ip, c.DeviceKey, c.DataKey },
                s => new { s.Ip, s.DeviceKey, s.DataKey },
                (c, sGroup) => new { c, sGroup }
            )
            .SelectMany(
                x => x.sGroup.DefaultIfEmpty(),
                (x, s) => new { x.c, s }
            )
            .Where(x =>
                x.s == null ||
                x.s.DataValue != x.c.DataValue
            )
            .Select(x => x.c)
            .ToListAsync(ct);

        await UpsertSnapshotAsync(rows, ct);

        return GroupRows(rows);
    }

    private async Task UpsertSnapshotAsync(List<TelemetryRecord> changed, CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (changed.Count == 0)
            return;

        // Convert TelemetryRecord -> TelemetrySnapshotRecord
        var snapshotRows = changed.ConvertAll(static x => new TelemetrySnapshotRecord
        {
            Ip = x.Ip,
            DeviceKey = x.DeviceKey,
            DataKey = x.DataKey,
            DataValue = x.DataValue,
            Source = x.Source,
            Timestamp = x.Timestamp
        });

        // Bulk upsert into snapshot table
        await db.BulkInsertOrUpdateAsync(snapshotRows, cancellationToken: ct);
    }

    public async Task<JsonArray> GetSnapRowsAsJsonAsync(CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.TelemetrySnapshot
            .AsNoTracking()
            .ToListAsync(ct);

        return GroupRows(rows);
    }

    public async Task<JsonArray> GetHotRowsAsJsonAsync(CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Telemetry
            .AsNoTracking()
            .ToListAsync(ct);

        return GroupRows(rows);
    }

    public async Task<JsonArray> GetHotRowsAsJsonAsync(string ip, CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Telemetry
            .Where(x => x.Ip == ip)
            .AsNoTracking()
            .ToListAsync(ct);

        return GroupRows(rows);
    }

    public async Task<JsonArray> GetHotRowsAsJsonAsync(string ip, string source, CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Telemetry
            .Where(x => x.Ip == ip && x.Source == source)
            .AsNoTracking()
            .ToListAsync(ct);

        return GroupRows(rows);
    }

    private JsonArray GroupRows(List<TelemetryRecord> rows)
    {
        var grouped = rows
            .GroupBy(r => new { r.Ip, r.DeviceKey })
            .ToList();

        var result = new JsonArray();

        foreach (var deviceGroup in grouped)
        {
            var obj = new JsonObject
            {
                ["Ip"] = deviceGroup.Key.Ip,
                ["DeviceKey"] = deviceGroup.Key.DeviceKey
            };

            var dataObj = new JsonObject();

            foreach (var row in deviceGroup)
            {
                dataObj[row.DataKey] = row.DataValue;
            }

            obj["Data"] = dataObj;
            result.Add(obj);
        }

        return result;
    }

    private JsonArray GroupRows(List<TelemetrySnapshotRecord> rows)
    {
        var grouped = rows
            .GroupBy(r => new { r.Ip, r.DeviceKey })
            .ToList();

        var result = new JsonArray();

        foreach (var deviceGroup in grouped)
        {
            var obj = new JsonObject
            {
                ["Ip"] = deviceGroup.Key.Ip,
                ["DeviceKey"] = deviceGroup.Key.DeviceKey
            };

            var dataObj = new JsonObject();

            foreach (var row in deviceGroup)
            {
                dataObj[row.DataKey] = row.DataValue;
            }

            obj["Data"] = dataObj;
            result.Add(obj);
        }

        return result;
    }
}
