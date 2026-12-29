using System.Text.Json.Nodes;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using Microsoft.Azure.Devices.Client.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Cloud.Tests;

/// <summary>IoT Hub allows one connection per device, so a client must be closed before the next one is used.</summary>
public sealed class HubClientLifetimeTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly List<FakeHubClient> _clients = [];
    private readonly AzureIotDevice _device;

    private Exception? _sendError;
    private Action? _onDispose;

    public HubClientLifetimeTests()
    {
        var provisioning = new DeviceProvisioningService(
            _ => throw new InvalidOperationException("The stored key should be used."),
            (_, _) => throw new InvalidOperationException("The stored key should be used."),
            new StoredKey(),
            "device",
            NullLogger<DeviceProvisioningService>.Instance,
            _time);

        _device = new AzureIotDevice(
            provisioning,
            _ =>
            {
                Assert.All(_clients, c => Assert.True(c.IsDisposed, "The previous client is still open."));

                var client = new FakeHubClient(
                    () => _sendError is null ? Task.CompletedTask : Task.FromException(_sendError),
                    () => _onDispose?.Invoke());
                _clients.Add(client);
                return client;
            },
            NullLogger<AzureIotDevice>.Instance,
            useCompression: false,
            _time);
    }

    private Task<SendResult> StartSend(CancellationToken ct = default) =>
        _device.SendAsync(new JsonObject { ["Data"] = "value" }, ct);

    /// <summary>Sends one message, moving the clock past the pauses that follow it.</summary>
    private async Task<SendResult> SendAsync()
    {
        var send = StartSend();

        for (var i = 0; i < 1000 && !send.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(1);
        }

        Assert.True(send.IsCompleted, "The device stopped responding.");
        return await send;
    }

    public static TheoryData<Exception> SendErrors => new()
    {
        new IotHubCommunicationException("Network is down."),
        new InvalidOperationException("Something else."),
    };

    [Theory]
    [MemberData(nameof(SendErrors))]
    public async Task A_client_that_failed_is_closed_before_the_next_one_is_created(Exception error)
    {
        _sendError = error;
        await SendAsync();
        _sendError = null;
        await SendAsync();

        Assert.Equal([true, false], _clients.Select(c => c.IsDisposed));
    }

    [Theory]
    [MemberData(nameof(SendErrors))]
    public async Task The_caller_is_told_whether_everything_was_sent(Exception error)
    {
        _sendError = error;
        Assert.NotEmpty((await SendAsync()).Failed);

        _sendError = null;
        Assert.Empty((await SendAsync()).Failed);
    }

    // Otherwise it could keep reconnecting during the pause.
    [Fact]
    public async Task A_client_that_failed_is_closed_before_the_pause()
    {
        _sendError = new IotHubCommunicationException("Network is down.");
        using var stop = new CancellationTokenSource();

        // The clock does not move, so this stays in the pause until it is cancelled.
        var send = StartSend(stop.Token);

        Assert.False(send.IsCompleted);
        Assert.True(Assert.Single(_clients).IsDisposed);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
    }

    [Fact]
    public async Task A_client_that_works_is_kept()
    {
        await SendAsync();
        await SendAsync();

        Assert.False(Assert.Single(_clients).IsDisposed);
    }

    [Fact]
    public async Task Sending_continues_when_the_old_client_cannot_be_closed()
    {
        _onDispose = () => throw new IotHubCommunicationException("Network is down.");
        _sendError = new IotHubCommunicationException("Network is down.");
        await SendAsync();
        _sendError = null;
        await SendAsync();

        Assert.Equal([true, false], _clients.Select(c => c.IsDisposed));
    }

    private sealed class StoredKey : IDeviceProvisioningStore
    {
        public Task<DeviceProvisioningResult?> GetAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult<DeviceProvisioningResult?>(
                new("device", "device", "hub.example.test", "stored-key", DateTimeOffset.UnixEpoch));

        public Task SaveAsync(DeviceProvisioningResult result, CancellationToken ct = default) => Task.CompletedTask;
    }
}
