using System.Text.Json.Nodes;
using BmsGateway.App.Options;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.App.Tests;

/// <summary>No message means no change, so a change must be sent until it has arrived.</summary>
public sealed class TelemetryDeliveryTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TempDatabase _db;
    private readonly FakeCloud _cloud = new();
    private readonly MetricsTracker _metrics = new(NullLogger<MetricsTracker>.Instance);
    private readonly TelemetryWorker _worker;

    public TelemetryDeliveryTests()
    {
        _db = new TempDatabase(_time);
        _worker = new TelemetryWorker(
            _cloud,
            _db.Reader,
            NullLogger<TelemetryWorker>.Instance,
            _metrics,
            Microsoft.Extensions.Options.Options.Create(new BmsOptions { Entries = [new BmsRecord { Ip = "192.0.2.1" }] }),
            _time);
    }

    public void Dispose()
    {
        _worker.Dispose();
        _metrics.Dispose();
        _db.Dispose();
    }

    private Task StoreAsync(string device, string value) =>
        _db.StoreAsync(device, value, _time.GetUtcNow().UtcDateTime);

    private static bool Has(string message, string device) => message.Contains($"\"{device}\"");

    /// <summary>The value of the device in each message, or null if the message does not contain the device.</summary>
    private List<string?> ValuePerMessage(string device) =>
        _cloud.Sent
            .Select(json => JsonNode.Parse(json)!.AsArray()
                .SingleOrDefault(item => (string?)item!["DeviceKey"] == device))
            .Select(item => (string?)item?["Data"]!["value"])
            .ToList();

    /// <summary>Moves the clock in small steps until the condition is true.</summary>
    private async Task RunUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 2000 && !condition(); i++)
        {
            _time.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(5);
        }

        Assert.True(condition(), "This never happened.");
    }

    private Task RunUntilSentAsync(int messages) => RunUntilAsync(() => _cloud.Sent.Count >= messages);

    /// <summary>
    /// Runs until two frames after the first full frame, and returns the values in that frame and those two.
    /// </summary>
    private async Task<List<string?>> RunPastFullFrameAsync(Func<Task<bool>> onFullFrame)
    {
        // The value is only in the first delta and in full frames, because it does not change in between.
        await StoreAsync("device", "1");
        var times = 0;

        _cloud.OnSend = async message =>
            !Has(message, "device") || Interlocked.Increment(ref times) != 2 || await onFullFrame();

        await _worker.StartAsync(default);
        await RunUntilAsync(() => Volatile.Read(ref times) >= 2);
        await RunUntilSentAsync(_cloud.Sent.Count + 2);
        await _worker.StopAsync(default);

        var values = ValuePerMessage("device");
        return values.GetRange(values.FindIndex(1, value => value is not null), 3);
    }

    [Fact]
    public async Task Changes_that_could_not_be_sent_are_in_the_next_delta()
    {
        await StoreAsync("device", "1");
        _cloud.OnSend = _ => Task.FromResult(_cloud.Sent.Count > 1);

        await _worker.StartAsync(default);
        await RunUntilSentAsync(3);
        await _worker.StopAsync(default);

        Assert.Equal(["1", "1", null], ValuePerMessage("device").Take(3));
    }

    [Fact]
    public async Task Changes_are_sent_again_when_sending_throws()
    {
        await StoreAsync("device", "1");
        _cloud.OnSend = _ => _cloud.Sent.Count > 1
            ? Task.FromResult(true)
            : Task.FromException<bool>(new InvalidOperationException("Provisioning is unavailable."));

        await _worker.StartAsync(default);
        await RunUntilSentAsync(3);
        await _worker.StopAsync(default);

        Assert.Equal(["1", "1", null], ValuePerMessage("device").Take(3));
    }

    [Fact]
    public async Task A_full_frame_that_could_not_be_sent_is_repeated()
    {
        var values = await RunPastFullFrameAsync(() => Task.FromResult(false));

        Assert.Equal(["1", "1", null], values);
    }

    [Fact]
    public async Task A_value_that_changes_while_a_full_frame_is_sent_is_in_the_next_delta()
    {
        var values = await RunPastFullFrameAsync(async () =>
        {
            await StoreAsync("device", "2");
            return true;
        });

        Assert.Equal(["1", "2", null], values);
    }

    [Fact]
    public async Task A_message_that_fails_twice_is_dropped_and_does_not_hold_up_the_rest()
    {
        foreach (var device in new[] { "a", "bad", "c" })
            await StoreAsync(device, "1");

        _cloud.ItemsPerMessage = 1;
        _cloud.OnSend = message => Task.FromResult(!Has(message, "bad"));

        await _worker.StartAsync(default);
        await RunUntilSentAsync(8);
        await _worker.StopAsync(default);

        // Nothing is sent after a failure, so "c" waits until "bad" is dropped. What arrived is not repeated.
        Assert.Equal(
            ["a", "bad", "bad", "c", "HealthTelemetry", "HealthTelemetry"],
            _cloud.Sent.Take(6).Select(json => (string?)JsonNode.Parse(json)![0]!["DeviceKey"]));
    }

    [Fact]
    public async Task A_dropped_value_is_sent_again_with_the_next_full_frame()
    {
        await StoreAsync("device", "1");
        var times = 0;
        _cloud.OnSend = message => Task.FromResult(!Has(message, "device") || ++times > 2);

        await _worker.StartAsync(default);
        await RunUntilAsync(() => _cloud.Arrived.Any(message => Has(message, "device")));
        await _worker.StopAsync(default);

        Assert.Equal(["1", "1", null], ValuePerMessage("device").Take(3));
        Assert.Equal(3, ValuePerMessage("device").Count(value => value is not null));
    }

    [Fact]
    public async Task A_dropped_value_is_sent_again_when_it_changes()
    {
        await StoreAsync("device", "1");
        _cloud.OnSend = _ => Task.FromResult(_cloud.Sent.Count > 2);

        await _worker.StartAsync(default);
        await RunUntilSentAsync(3);
        await StoreAsync("device", "2");
        await RunUntilAsync(() => _cloud.Arrived.Any(message => Has(message, "device")));
        await _worker.StopAsync(default);

        Assert.Equal(["1", "1", "2"], ValuePerMessage("device").Where(value => value is not null));
    }
}
