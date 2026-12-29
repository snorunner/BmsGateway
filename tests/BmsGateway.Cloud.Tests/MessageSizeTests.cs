using System.Text;
using System.Text.Json.Nodes;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Azure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ZstdNet;

namespace BmsGateway.Cloud.Tests;

/// <summary>IoT Hub rejects messages that are too large, and a rejected message also stops the ones after it.</summary>
public sealed class MessageSizeTests
{
    private const int MaxBytes = 238_000;

    private readonly FakeTimeProvider _time = new();
    private readonly FakeHubClient _client;
    private int _messages;
    private int _failingMessage;
    private SendResult? _result;
    private readonly WarningLog _log = new();

    // Fixed seed, so that every run uses the same data.
    private readonly Random _random = new(1);

    public MessageSizeTests() =>
        _client = new(() => ++_messages == _failingMessage
            ? Task.FromException(new InvalidOperationException("Refused."))
            : Task.CompletedTask);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_that_is_too_large_is_split_without_losing_values(bool compress)
    {
        var large = Enumerable.Range(0, 1000).ToDictionary(i => $"key{i}", _ => RandomText(1000));

        var items = await SendAsync(compress, Item("before", Small), Item("large", large), Item("after", Small));

        Assert.All(items, i => Assert.Equal("127.0.0.1", (string?)i["Ip"]));
        Assert.Equal(Small, ValuesOf(items, "before"));
        Assert.Equal(large, ValuesOf(items, "large"));
        Assert.Equal(Small, ValuesOf(items, "after"));
        Assert.Empty(_log.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_value_that_is_too_large_by_itself_is_skipped(bool compress)
    {
        var tooLarge = RandomText(300_000);
        var values = new Dictionary<string, string> { ["a"] = "1", ["huge"] = tooLarge, ["b"] = "2" };

        var items = await SendAsync(compress, Item("before", Small), Item("large", values), Item("after", Small));

        values.Remove("huge");
        Assert.Equal(Small, ValuesOf(items, "before"));
        Assert.Equal(values, ValuesOf(items, "large"));
        Assert.Equal(Small, ValuesOf(items, "after"));

        var warning = Assert.Single(_log.Warnings);
        Assert.Contains("huge", warning);
        Assert.Contains("large", warning);
        Assert.DoesNotContain(tooLarge, warning);

        // Otherwise it would be tried again forever.
        Assert.Contains("huge", ValuesOf([.. _result!.Done], "large"));
        Assert.Empty(_result.Failed);
    }

    [Fact]
    public async Task The_result_tells_what_arrived_and_what_failed()
    {
        // Two of these do not fit in one message.
        Dictionary<string, string> Large() => new() { ["key"] = RandomText(150_000) };
        _failingMessage = 2;

        await SendAsync(false, Item("first", Large()), Item("second", Large()), Item("third", Large()));

        Assert.Equal(["first"], _result!.Done.Select(i => (string?)i["DeviceKey"]));
        Assert.Equal(["second"], _result.Failed.Select(i => (string?)i["DeviceKey"]));
        Assert.Equal(2, _messages);
    }

    private static Dictionary<string, string> Small => new() { ["key"] = "value" };

    private static JsonObject Item(string deviceKey, Dictionary<string, string> values)
    {
        var data = new JsonObject();
        foreach (var (key, value) in values)
            data[key] = value;

        return new JsonObject { ["Ip"] = "127.0.0.1", ["DeviceKey"] = deviceKey, ["Data"] = data };
    }

    /// <summary>All values sent for a device. Fails if a value was sent twice.</summary>
    private static Dictionary<string, string> ValuesOf(List<JsonNode> items, string deviceKey) =>
        items
            .Where(i => (string?)i["DeviceKey"] == deviceKey)
            .SelectMany(i => i["Data"]!.AsObject())
            .ToDictionary(p => p.Key, p => (string)p.Value!);

    /// <summary>Random, so that compression cannot make it smaller than the original.</summary>
    private string RandomText(int length)
    {
        const string characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        return new string(_random.GetItems<char>(characters, length));
    }

    /// <summary>Sends the items and returns what arrived, after checking the size of every message.</summary>
    private async Task<List<JsonNode>> SendAsync(bool compress, params JsonNode[] items)
    {
        var provisioning = new DeviceProvisioningService(
            _ => throw new InvalidOperationException("The stored key should be used."),
            (_, _) => throw new InvalidOperationException("The stored key should be used."),
            new StoredKey(),
            "device",
            NullLogger<DeviceProvisioningService>.Instance,
            _time);

        var device = new AzureIotDevice(provisioning, _ => _client, _log, compress, _time);
        var send = device.SendAsync(new JsonArray(items), CancellationToken.None);

        for (var i = 0; i < 1000 && !send.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(1);
        }

        Assert.True(send.IsCompleted, "The device stopped responding.");
        _result = await send;

        Assert.All(_client.Bodies, b => Assert.InRange(b.Length, 1, MaxBytes));

        return _client.Bodies
            .Select(b => Encoding.UTF8.GetString(b))
            .Select(text => compress ? Decompress(text) : text)
            .SelectMany(json => JsonNode.Parse(json)!.AsArray())
            .Select(item => item!)
            .ToList();
    }

    private static string Decompress(string text)
    {
        using var decompressor = new Decompressor();
        return Encoding.UTF8.GetString(decompressor.Unwrap(Convert.FromBase64String(text)));
    }

    private sealed class WarningLog : ILogger<AzureIotDevice>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class StoredKey : IDeviceProvisioningStore
    {
        public Task<DeviceProvisioningResult?> GetAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult<DeviceProvisioningResult?>(
                new("device", "device", "hub.example.test", "stored-key", DateTimeOffset.UnixEpoch));

        public Task SaveAsync(DeviceProvisioningResult result, CancellationToken ct = default) => Task.CompletedTask;
    }
}
