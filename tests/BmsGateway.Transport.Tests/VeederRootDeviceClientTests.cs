using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Handlers;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Tcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Transport.Tests;

/// <summary>The real handler, client and protocol, with an in-memory console and a fake clock.</summary>
public sealed class VeederRootDeviceClientTests : IDisposable, ITransport<TcpRequest, byte[]>
{
    private const string Ip = "192.0.2.1"; // Reserved for documentation, never a real device.
    private const string Unsupported = "unsupported";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TempDatabase _database;
    private readonly ConcurrentQueue<string> _commands = new();
    private BmsHandler? _handler;

    private readonly ConcurrentDictionary<string, string?> _console = new()
    {
        ["i90200"] = "SOFTWARE# 346110-101-BCREATED - 95.11.20.13.28",
        ["i50500"] = "11",
        ["i60200"] = "01REGULAR UNLEADED    ",
        ["i20100"] = "01100010745A6880045A928004592D8004243E1480000000042158F5C00000000",
        ["i20500"] = "010105",
        ["i10100"] = "020501",
        ["i30100"] = "010000"
    };

    public VeederRootDeviceClientTests() => _database = new TempDatabase(_time);

    public Task<TransportResult<byte[]>> SendAsync(TcpRequest request, CancellationToken cancellationToken = default)
    {
        var command = Encoding.ASCII.GetString(request.Payload.Span)[1..];
        _commands.Enqueue(command);

        return Task.FromResult(_console[command] switch
        {
            null => TransportResult<byte[]>.Failure("Offline."),
            Unsupported => TransportResult<byte[]>.Success(request.FindAnswer(FakeConsole.UnknownCommand)!),
            var data => TransportResult<byte[]>.Success(request.FindAnswer(FakeConsole.Message(command, data))!)
        });
    }

    private int Count(string command) => _commands.Count(c => c == command);

    private async Task PollAsync(TimeSpan duration)
    {
        _handler ??= new BmsHandler(
            Ip, "VeederRootTls350", new VeederRootDeviceClient(this, new VeederRootProtocol(), Ip, new IgnoredFailures(), timeProvider: _time),
            _database.ScopeFactory, NullLogger<BmsHandler>.Instance, _time);

        for (var elapsed = TimeSpan.Zero; elapsed <= duration; elapsed += TimeSpan.FromSeconds(10))
        {
            await Task.Delay(5); // Gives the handler time to notice that the clock moved.

            for (var i = 0; i < 1000 && !_handler.IsIdle; i++)
                await Task.Delay(5);

            Assert.True(_handler.IsIdle, "The handler is stuck.");
            _time.Advance(TimeSpan.FromSeconds(10));
        }
    }

    private async Task<JsonNode?> GetAsync(string device) =>
        (await _database.Reader.GetHotRowsAsJsonAsync(Ip))
            .SingleOrDefault(d => d!["DeviceKey"]!.GetValue<string>() == $"VeederRootTls350:{device}")?["Data"];

    [Fact]
    public async Task Everything_is_stored()
    {
        await PollAsync(TimeSpan.Zero);

        AssertData(
            """
            {
              "product_label": "REGULAR UNLEADED", "product_code": "1",
              "volume": "5329", "tc_volume": "5413", "ullage": "4699", "height": "48.97", "water": "0",
              "temperature": "37.39", "water_volume": "0",
              "delivery_in_progress": "true", "leak_test_in_progress": "false", "invalid_fuel_height": "false",
              "alarms": "[\u0022Tank Low Product Alarm\u0022]"
            }
            """, await GetAsync("tank1"));
        AssertData(
            """
            {
              "software": "346110-101-B", "units": "US",
              "active_alarm_count": "1", "active_alarms": "[\u0022Tank Low Product Alarm (1)\u0022]"
            }
            """, await GetAsync("system"));
        AssertData("""{ "status": "Normal" }""", await GetAsync("liquidSensor1"));
    }

    private static void AssertData(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"Stored: {actual?.ToJsonString()}");

    [Fact]
    public async Task Alarms_disappear_when_they_clear()
    {
        await PollAsync(TimeSpan.Zero);
        _console["i20500"] = "0100";
        _console["i10100"] = "000000";

        await PollAsync(TimeSpan.FromMinutes(2));

        Assert.Equal("[]", (string?)(await GetAsync("tank1"))!["alarms"]);
        Assert.Equal("[]", (string?)(await GetAsync("system"))!["active_alarms"]);
        Assert.Equal("0", (string?)(await GetAsync("system"))!["active_alarm_count"]);
    }

    [Fact]
    public async Task Readings_are_requested_once_per_minute_and_lists_rarely()
    {
        await PollAsync(TimeSpan.FromMinutes(30));

        Assert.InRange(Count("i20100"), 25, 32);
        Assert.Equal(Count("i20100"), Count("i10100"));
        Assert.All(["i90200", "i50500", "i60200"], list => Assert.Equal(1, Count(list)));
    }

    /// <summary>A site without liquid sensors, or a console that does not know the report.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(Unsupported)]
    public async Task A_report_without_data_is_requested_less_often(string answer)
    {
        _console["i30100"] = answer;

        await PollAsync(TimeSpan.FromMinutes(35));

        Assert.Equal(3, Count("i30100")); // At 0, 10 and 30 minutes.
        Assert.True(Count("i20100") > 25);
    }

    [Fact]
    public async Task A_failed_report_does_not_affect_the_others_and_is_tried_again()
    {
        _console["i20100"] = null;
        await PollAsync(TimeSpan.FromMinutes(3));

        Assert.Null((await GetAsync("tank1"))!["volume"]);
        Assert.NotNull((await GetAsync("tank1"))!["alarms"]);

        _console["i20100"] = "011000001" + "3F800000";
        await PollAsync(TimeSpan.FromMinutes(2));

        Assert.Equal("1", (string?)(await GetAsync("tank1"))!["volume"]);
    }

    [Fact]
    public async Task Damaged_data_is_not_stored()
    {
        _console["i20100"] = "011000007" + "3F800000";

        await PollAsync(TimeSpan.Zero);

        Assert.Null((await GetAsync("tank1"))!["volume"]);
        Assert.NotNull(await GetAsync("liquidSensor1"));
    }

    public void Dispose()
    {
        _handler?.Stop();
        _handler?.LoopTask.Wait(TimeSpan.FromSeconds(10));
        _database.Dispose();
    }
}
