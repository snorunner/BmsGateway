using System.Text.Json.Nodes;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using Microsoft.Azure.Devices.Client.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Cloud.Tests;

/// <summary>Runs the real device and provisioning service against a fake Azure and a fake clock.</summary>
public sealed class RejectedDeviceKeyTests
{
    private const string OldHub = "old.example.test";
    private const string NewHub = "new.example.test";

    private static readonly DeviceProvisioningResult Stored =
        new("device", "device", OldHub, "stored-key", DateTimeOffset.UnixEpoch);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeStore _store = new() { Current = Stored };
    private readonly List<DeviceProvisioningResult> _attempts = [];
    private readonly AzureIotDevice _device;

    private string _groupKey = "Z3JvdXAta2V5LTE=";
    private int _registrations;
    private Exception? _registrationError;
    private Func<DeviceProvisioningResult, Exception?> _hubError = _ => null;

    public RejectedDeviceKeyTests()
    {
        var provisioning = new DeviceProvisioningService(
            _ => Task.FromResult(_groupKey),
            (_, _) =>
            {
                _registrations++;
                return _registrationError is null
                    ? Task.FromResult(("device", NewHub))
                    : Task.FromException<(string, string)>(_registrationError);
            },
            _store,
            "device",
            NullLogger<DeviceProvisioningService>.Instance,
            _time);

        _device = new AzureIotDevice(
            provisioning,
            credentials => new FakeHubClient(() =>
            {
                _attempts.Add(credentials);
                return _hubError(credentials) is { } error ? Task.FromException(error) : Task.CompletedTask;
            }),
            NullLogger<AzureIotDevice>.Instance,
            useCompression: false,
            _time);
    }

    private static UnauthorizedException Rejection() => new("CONNECT failed: RefusedNotAuthorized");

    /// <summary>Sends one message, moving the clock past the pauses that follow it.</summary>
    private async Task SendAsync()
    {
        var send = _device.SendAsync(new JsonObject { ["Data"] = "value" }, default);

        for (var i = 0; i < 1000 && !send.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(1);
        }

        Assert.True(send.IsCompleted, "The device stopped responding.");
        await send;
    }

    [Fact]
    public async Task A_rejected_stored_key_is_replaced()
    {
        _hubError = credentials => credentials.AssignedHub == OldHub ? Rejection() : null;

        await SendAsync();
        await SendAsync();

        Assert.Equal([OldHub, NewHub], _attempts.Select(a => a.AssignedHub));
        Assert.Equal(1, _registrations);
        Assert.Equal(NewHub, _store.Current!.AssignedHub);
    }

    [Fact]
    public async Task Other_failures_keep_the_stored_key()
    {
        _hubError = _ => new IotHubCommunicationException("Network is down.");

        for (var i = 0; i < 5; i++)
            await SendAsync();

        Assert.Equal(0, _registrations);
        Assert.All(_attempts, a => Assert.Equal(Stored, a));
    }

    [Fact]
    public async Task A_key_that_stays_rejected_is_replaced_at_most_once_per_hour()
    {
        _hubError = _ => Rejection();
        await SendAsync();
        await SendAsync();
        Assert.Equal(1, _registrations);
        var firstReplacement = _time.GetUtcNow();

        while (_time.GetUtcNow() - firstReplacement < TimeSpan.FromMinutes(50))
            await SendAsync();

        Assert.Equal(1, _registrations);

        while (_time.GetUtcNow() - firstReplacement < TimeSpan.FromMinutes(70))
            await SendAsync();

        Assert.Equal(2, _registrations);
    }

    [Fact]
    public async Task The_stored_key_is_kept_and_used_when_it_cannot_be_replaced()
    {
        _hubError = _ => Rejection();
        _registrationError = new InvalidOperationException("Provisioning is unavailable.");

        await SendAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(SendAsync);
        Assert.Equal(Stored, _store.Current);

        // The rejection turned out to be temporary.
        _hubError = _ => null;
        await SendAsync();

        Assert.Equal(1, _registrations);
        Assert.Equal(Stored, _attempts[^1]);
    }

    [Fact]
    public async Task A_replacement_uses_the_current_group_key()
    {
        _store.Current = null;
        await SendAsync();
        var firstKey = _store.Current!.DeviceKey;

        _groupKey = "Z3JvdXAta2V5LTI=";
        _hubError = credentials => credentials.DeviceKey == firstKey ? Rejection() : null;
        await SendAsync();
        await SendAsync();

        Assert.Equal(2, _registrations);
        Assert.NotEqual(firstKey, _attempts[^1].DeviceKey);
    }

    private sealed class FakeStore : IDeviceProvisioningStore
    {
        public DeviceProvisioningResult? Current { get; set; }

        public Task<DeviceProvisioningResult?> GetAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(Current);

        public Task SaveAsync(DeviceProvisioningResult result, CancellationToken ct = default)
        {
            Current = result;
            return Task.CompletedTask;
        }
    }
}
