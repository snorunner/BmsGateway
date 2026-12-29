using Microsoft.EntityFrameworkCore;

namespace BmsGateway.Storage.Recording;

/// <summary>Saves and finds the raw responses of controllers.</summary>
/// <param name="contextFactory">Opens the database.</param>
/// <param name="maxResponsesPerCommand">Older responses to the same command are deleted.</param>
/// <param name="timeProvider">The clock for the time of each response.</param>
public sealed class RecordingStore(
    IDbContextFactory<RecordingDbContext> contextFactory,
    int maxResponsesPerCommand,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    // Controllers are polled at the same time. Writing at the same time is slower, and sometimes fails because
    // the database is locked.
    private readonly SemaphoreSlim _turn = new(1, 1);

    public void EnsureCreated()
    {
        using var db = contextFactory.CreateDbContext();
        db.Database.EnsureCreated();

        // For people who open the file: the table has the responses as bytes.
        db.Database.ExecuteSqlRaw("""
            CREATE VIEW IF NOT EXISTS Captures AS
            SELECT DeviceType, Ip, RawCommand, CAST(RawResponse AS TEXT) AS RawResponse, StatusCode, FirstSeen, LastSeen
            FROM Exchanges;
            """);
    }

    /// <summary>
    /// Saves a response. If it is the same as the previous one to that command, only the time of that one changes.
    /// </summary>
    public async Task SaveAsync(RawExchange exchange, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            await SaveCoreAsync(exchange, ct);
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task SaveCoreAsync(RawExchange exchange, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var sameCommand = SameCommand(db, exchange.DeviceType, exchange.Ip, exchange.LookupKey);
        var previous = await sameCommand.OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);

        if (previous is not null &&
            previous.StatusCode == exchange.StatusCode &&
            previous.ContentType == exchange.ContentType &&
            previous.RawResponse.AsSpan().SequenceEqual(exchange.RawResponse))
        {
            await db.Exchanges
                .Where(e => e.Id == previous.Id)
                .ExecuteUpdateAsync(e => e.SetProperty(x => x.LastSeen, now), ct);
            return;
        }

        exchange.FirstSeen = exchange.LastSeen = now;
        db.Exchanges.Add(exchange);
        await db.SaveChangesAsync(ct);

        // Counted separately, so that a series of errors does not push out the last usable response.
        var sameKind = sameCommand.Where(e => e.IsUsable == exchange.IsUsable);
        var newestToDelete = await sameKind
            .OrderByDescending(e => e.Id)
            .Skip(maxResponsesPerCommand)
            .Select(e => e.Id)
            .FirstOrDefaultAsync(ct);

        if (newestToDelete > 0)
            await sameKind.Where(e => e.Id <= newestToDelete).ExecuteDeleteAsync(ct);
    }

    /// <summary>Finds the newest usable response to a command.</summary>
    /// <param name="deviceType">The type of the controller.</param>
    /// <param name="ip">The IP of the controller.</param>
    /// <param name="lookupKey">The key of the command.</param>
    /// <param name="orUnusable">Whether to return the newest error if there is no usable response.</param>
    /// <param name="ct">Cancels the search.</param>
    public async Task<RawExchange?> FindAsync(
        string deviceType, string ip, string lookupKey, bool orUnusable, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);

            return await SameCommand(db, deviceType, ip, lookupKey)
                .Where(e => e.IsUsable || orUnusable)
                .OrderByDescending(e => e.IsUsable)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync(ct);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>
    /// Finds the responses that match every given filter, newest first. Text is found anywhere, and upper and
    /// lower case are the same for the letters A to Z.
    /// </summary>
    public async Task<List<RawExchange>> SearchAsync(
        string? ip = null,
        string? command = null,
        string? response = null,
        DateTime? sinceUtc = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);

        IQueryable<RawExchange> query = db.Exchanges;

        if (response is not null)
        {
            var pattern = ToPattern(response);
            query = db.Exchanges.FromSql(
                $"SELECT * FROM Exchanges WHERE CAST(RawResponse AS TEXT) LIKE {pattern} ESCAPE '\\'");
        }

        if (command is not null)
        {
            var pattern = ToPattern(command);
            query = query.Where(e => EF.Functions.Like(e.RawCommand, pattern, "\\"));
        }

        if (ip is not null)
            query = query.Where(e => e.Ip == ip);

        if (sinceUtc is not null)
            query = query.Where(e => e.LastSeen >= sinceUtc);

        return await query
            .AsNoTracking()
            .OrderByDescending(e => e.LastSeen)
            .ThenByDescending(e => e.Id)
            .Take(limit)
            .ToListAsync(ct);
    }

    // The newest row always has the highest ID, even if the clock was changed.
    private static IQueryable<RawExchange> SameCommand(
        RecordingDbContext db, string deviceType, string ip, string lookupKey) =>
        db.Exchanges
            .AsNoTracking()
            .Where(e => e.Ip == ip && e.DeviceType == deviceType && e.LookupKey == lookupKey);

    private static string ToPattern(string text) =>
        $"%{text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
}
