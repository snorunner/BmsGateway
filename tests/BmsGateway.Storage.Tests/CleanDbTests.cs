using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Storage.Tests;

public sealed class CleanDbTests : IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TempDatabase _db;

    public CleanDbTests() => _db = new TempDatabase(_time);

    public void Dispose() => _db.Dispose();

    private DateTime Ago(TimeSpan age) => _time.GetUtcNow().UtcDateTime - age;

    private async Task MarkAllAsSentAsync()
    {
        var frame = await _db.Reader.GetDeltaAsync();
        await _db.Reader.MarkAsSentAsync(frame, frame.Items);
    }

    [Fact]
    public async Task Only_rows_older_than_the_limit_are_deleted()
    {
        await _db.StoreAsync("new", "1", Ago(TimeSpan.Zero));
        await _db.StoreAsync("just inside", "1", Ago(MaxAge - TimeSpan.FromMilliseconds(1)));
        await _db.StoreAsync("just outside", "1", Ago(MaxAge + TimeSpan.FromMilliseconds(1)));
        await _db.StoreAsync("old", "1", Ago(TimeSpan.FromDays(40)));

        await _db.Reader.CleanDbAsync(MaxAge);

        Assert.Equal(["just inside", "new"], await _db.GetDevicesAsync());
    }

    [Fact]
    public async Task A_value_that_is_still_reported_is_kept_even_if_it_never_changes()
    {
        await _db.StoreAsync("steady", "1", Ago(TimeSpan.FromDays(10)));
        await _db.StoreAsync("steady", "1", Ago(TimeSpan.FromHours(1)));

        await _db.Reader.CleanDbAsync(MaxAge);

        Assert.Equal(["steady"], await _db.GetDevicesAsync());
    }

    [Fact]
    public async Task Cleaning_does_not_send_unchanged_values_again()
    {
        // The snapshot row is old because the value has not changed, not because the device is gone.
        await _db.StoreAsync("steady", "1", Ago(TimeSpan.FromDays(10)));
        await MarkAllAsSentAsync();
        await _db.StoreAsync("steady", "1", Ago(TimeSpan.Zero));

        await _db.Reader.CleanDbAsync(MaxAge);

        Assert.Empty((await _db.Reader.GetDeltaAsync()).Items);
    }

    [Fact]
    public async Task A_device_that_returns_with_the_same_value_is_sent_again()
    {
        await _db.StoreAsync("returning", "1", Ago(TimeSpan.FromDays(4)));
        await MarkAllAsSentAsync();

        await _db.Reader.CleanDbAsync(MaxAge);
        Assert.Empty(await _db.GetSnapshotDevicesAsync());

        await _db.StoreAsync("returning", "1", Ago(TimeSpan.Zero));
        Assert.Single((await _db.Reader.GetDeltaAsync()).Items);
    }
}
