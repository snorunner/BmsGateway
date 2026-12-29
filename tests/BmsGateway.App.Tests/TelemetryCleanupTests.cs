using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using BmsGateway.App.Options;
using BmsGateway.App.Workers;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Storage.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.App.Tests;

public sealed class TelemetryCleanupTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TempDatabase _db;
    private readonly FakeCloud _cloud = new();
    private readonly MetricsTracker _metrics = new(NullLogger<MetricsTracker>.Instance);
    private readonly TelemetryWorker _worker;

    public TelemetryCleanupTests()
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

    private DateTime Ago(TimeSpan age) => _time.GetUtcNow().UtcDateTime - age;

    /// <summary>Moves the clock in small steps until the worker has sent this many more messages.</summary>
    private async Task RunUntilSentAsync(int messages)
    {
        var target = _cloud.Sent.Count + messages;

        for (var i = 0; i < 1000 && _cloud.Sent.Count < target; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(5);
        }

        Assert.True(_cloud.Sent.Count >= target, "The worker stopped sending.");
    }

    [Fact]
    public async Task Expired_rows_are_removed_soon_after_startup()
    {
        await _db.StoreAsync("expired", "1", Ago(TimeSpan.FromDays(4)));
        await _db.StoreAsync("current", "1", Ago(TimeSpan.FromDays(1)));

        await _worker.StartAsync(default);
        await RunUntilSentAsync(messages: 1);
        await _worker.StopAsync(default);

        Assert.Equal(["current"], await _db.GetDevicesAsync());
        Assert.DoesNotContain("expired", _cloud.Sent.First());
    }

    [Fact]
    public async Task Rows_that_expire_later_are_not_in_the_next_full_frame()
    {
        await _worker.StartAsync(default);
        await RunUntilSentAsync(messages: 1);

        // Expires within the hour, so after the cleanup at startup but before the first full frame.
        await _db.StoreAsync("expiring", "1", Ago(TimeSpan.FromDays(3) - TimeSpan.FromMinutes(20)));
        await _db.StoreAsync("current", "1", Ago(TimeSpan.Zero));
        await RunUntilSentAsync(messages: 40);
        await _worker.StopAsync(default);

        Assert.Equal(["current"], await _db.GetDevicesAsync());

        // Deltas contain each value once, so the last message with "current" is the full frame.
        Assert.True(_cloud.Sent.Count(m => m.Contains("current")) >= 2, "No full frame was sent.");
        Assert.DoesNotContain("expiring", _cloud.Sent.Last(m => m.Contains("current")));
    }

    [Fact]
    public async Task The_reason_of_a_failed_request_is_sent_with_the_health_status()
    {
        _metrics.RequestFailed("192.0.2.1", "read_sensors", "Refused.");

        await _worker.StartAsync(default);
        await RunUntilSentAsync(messages: 1);
        await _worker.StopAsync(default);

        var health = JsonNode.Parse(_cloud.Sent.First())!.AsArray()
            .Single(entry => (string?)entry!["DeviceKey"] == "HealthTelemetry")!["Data"]!;
        Assert.Equal("read_sensors: Refused.", (string?)health["LastFailureReason"]);
        Assert.NotNull(health["LastFailure"]);
    }

    private sealed class FakeCloud : ICloudEdgeDevice
    {
        public ConcurrentQueue<string> Sent { get; } = new();

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task SendAsync(JsonNode payload, CancellationToken ct = default)
        {
            Sent.Enqueue(payload.ToJsonString());
            return Task.CompletedTask;
        }
    }
}
