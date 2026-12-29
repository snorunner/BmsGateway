using Microsoft.EntityFrameworkCore;
using EFCore.BulkExtensions;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;

namespace BmsGateway.Storage.Telemetry;

public class DbReader(IServiceScopeFactory serviceScopeFactory, TimeProvider? timeProvider = null)
{
    private readonly IServiceScopeFactory _serviceScopeFactory = serviceScopeFactory;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// Records that these items of the frame have arrived, so that the next delta only contains what differs from them.
    /// Values that changed after the frame was read are still in the next delta.
    /// </summary>
    public async Task MarkAsSentAsync(TelemetryFrame frame, IEnumerable<JsonObject> items, CancellationToken ct = default)
    {
        // A large device can be divided over several items, so this has to look at each value.
        var sent = items
            .SelectMany(item => item["Data"]!.AsObject()
                .Select(value => ((string?)item["Ip"], (string?)item["DeviceKey"], (string?)value.Key)))
            .ToHashSet();

        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await UpsertSnapshotAsync(db, frame.Rows.FindAll(x => sent.Contains((x.Ip, x.DeviceKey, x.DataKey))), ct);
    }

    /// <summary>Forgets what was sent, so that the next delta contains every value.</summary>
    public async Task ForgetSentAsync(CancellationToken ct = default)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.TelemetrySnapshot.ExecuteDeleteAsync(ct);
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

    /// <summary>
    /// Reads the values that differ from what was last sent. They stay in every delta until
    /// <see cref="MarkAsSentAsync"/> is called.
    /// </summary>
    public async Task<TelemetryFrame> GetDeltaAsync(CancellationToken ct = default)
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

        return new TelemetryFrame(GroupRows(rows), rows);
    }

    private static async Task UpsertSnapshotAsync(AppDbContext db, List<TelemetryRecord> sent, CancellationToken ct)
    {
        if (sent.Count == 0)
            return;

        // Convert TelemetryRecord -> TelemetrySnapshotRecord
        var snapshotRows = sent.ConvertAll(static x => new TelemetrySnapshotRecord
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
