using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using System.Xml.Linq;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Handlers;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Transport.Tests;

public enum ControllerType
{
    E2,
    E3,
    Danfoss,
    DanfossLegacy
}

/// <summary>
/// A pretend controller polled by the real handler, client and transport. It answers in memory, so nothing
/// reaches the network, and the clock is fake, so hours of polling take moments.
/// The answers contain only what the clients need and are not recordings of real devices.
/// </summary>
internal sealed class FakeController : HttpMessageHandler, IHttpClientFactory
{
    private const string Ip = "192.0.2.1";

    private readonly ControllerType _type;
    private readonly ConcurrentQueue<(string Command, string Content)> _requests = new();
    private readonly HttpTransport _transport;
    private BmsHandler? _handler;

    public FakeController(ControllerType type)
    {
        _type = type;
        Database = new TempDatabase(Time);
        _transport = new HttpTransport(this, Ip, requestDelay: 0, breakDelay: 0);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));

    public TempDatabase Database { get; }

    /// <summary>Decides which commands fail. Every command succeeds by default.</summary>
    public Func<string, bool> Fails { get; set; } = _ => false;

    /// <summary>Decides which commands are never answered. Use it with a short <see cref="Timeout"/>.</summary>
    public Func<string, bool> Hangs { get; init; } = _ => false;

    /// <summary>How long the client waits for an answer, in real time.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>Commands that are answered with an error status.</summary>
    public Dictionary<string, HttpStatusCode> Statuses { get; } = [];

    /// <summary>The warnings and errors of the handler and the client.</summary>
    public WarningLog Log { get; } = new();

    /// <summary>Replaces the default answer to a command.</summary>
    public Dictionary<string, string> Answers { get; } = [];

    /// <summary>Answers that depend on more than the command. Null for the usual answer.</summary>
    public Func<string, string, string?> AnswerTo { get; set; } = (_, _) => null;

    /// <summary>The encoding of the answers. They never say which one it is.</summary>
    public Encoding AnswerEncoding { get; init; } = Encoding.UTF8;

    /// <summary>Puts something between the client and the transport.</summary>
    public Func<ITransport<HttpRequestMessage, HttpResponseMessage>, ITransport<HttpRequestMessage, HttpResponseMessage>> Wrap { get; init; } =
        transport => transport;

    /// <summary>The number of requests that arrived.</summary>
    public int TotalCount => _requests.Count;

    /// <summary>Every command, in the order they arrived.</summary>
    public IReadOnlyList<string> Commands => [.. _requests.Select(r => r.Command)];

    public int Count(string command) => _requests.Count(r => r.Command == command);

    /// <summary>The content of every request for a command, in the order they arrived.</summary>
    public IReadOnlyList<string> Requests(string command) =>
        [.. _requests.Where(r => r.Command == command).Select(r => r.Content)];

    /// <summary>The last command that is only sent for devices found in a stored list.</summary>
    public int ListDependentCount => _type switch
    {
        ControllerType.E2 => Count("E2.GetMultiExpandedStatus"),
        ControllerType.E3 => Count("GetAppDescription"),
        _ => _requests.Count(r => r.Command == "read_sensor" && r.Content.Contains("node="))
    };

    public void StartPolling()
    {
        var transport = Wrap(_transport);
        IBmsClient client = _type switch
        {
            ControllerType.E2 => new E2DeviceClient(transport, Ip, Database.Reader, Log.For<E2DeviceClient>(), new IgnoredFailures(), Time),
            ControllerType.E3 => new E3DeviceClient(transport, Ip, Database.Reader, $"http://{Ip}/cgi-bin/mgw.cgi", Log.For<E3DeviceClient>(), new IgnoredFailures(), Time),
            ControllerType.DanfossLegacy => new DanfossLegacyDeviceClient(transport, Ip, Database.Reader, Log.For<DanfossLegacyDeviceClient>(), new IgnoredFailures(), Time),
            _ => new DanfossDeviceClient(transport, Ip, Database.Reader, Log.For<DanfossDeviceClient>(), new IgnoredFailures(), Time)
        };

        _handler = new BmsHandler(
            Ip, _type.ToString(), client, Database.ScopeFactory, Log.For<BmsHandler>(), Time);
    }

    /// <summary>
    /// Lets the handler poll for a while. Stops early once the condition is met. There is one polling cycle per
    /// step, so long steps make long durations fast.
    /// </summary>
    public async Task<bool> PollAsync(TimeSpan duration, Func<bool>? until = null, TimeSpan? timePerCycle = null)
    {
        var step = timePerCycle ?? TimeSpan.FromSeconds(Math.Max(10, duration.TotalSeconds / 150));

        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += step)
        {
            await WaitUntilIdleAsync();
            if (until?.Invoke() == true)
                return true;

            Time.Advance(step);
        }

        await WaitUntilIdleAsync();
        return until?.Invoke() ?? true;
    }

    private async Task WaitUntilIdleAsync()
    {
        await Task.Delay(5); // Gives the handler time to notice that the clock moved.

        for (var i = 0; i < 1000 && !_handler!.IsIdle; i++)
            await Task.Delay(5);

        Assert.True(_handler!.IsIdle, "The handler is stuck.");
    }

    public HttpClient CreateClient(string name) =>
        new(this, disposeHandler: false) { BaseAddress = new Uri($"http://{Ip}/"), Timeout = Timeout };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var content = _type == ControllerType.E3
            ? HttpUtility.ParseQueryString(request.RequestUri!.Query)["m"]!
            : await request.Content!.ReadAsStringAsync(cancellationToken);
        var command = _type is ControllerType.Danfoss or ControllerType.DanfossLegacy
            ? XElement.Parse(content).Attribute("action")!.Value
            : JsonNode.Parse(content)!["method"]!.GetValue<string>();

        _requests.Enqueue((command, content));

        if (Fails(command))
            throw new HttpRequestException("Offline.");

        if (Hangs(command))
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);

        if (Statuses.TryGetValue(command, out var status))
            return new HttpResponseMessage(status);

        // What a real 255 does.
        if (_type == ControllerType.DanfossLegacy
            && request.Content!.Headers.ContentType?.ToString() != "application/x-www-form-urlencoded")
        {
            return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
        }

        var answer = AnswerTo(command, content)
            ?? Answers.GetValueOrDefault(command)
            ?? (_type == ControllerType.DanfossLegacy && command == "read_devices" ? LegacyRack : Answer(command, content));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(AnswerEncoding.GetBytes(answer)) };
    }

    private const string LegacyRack = """
        <resp>
          <device nodetype="255" comboindex="0" node="0" mod="0" point="0"><type>RACK_ONLY</type><rack_id num_suction="1">1</rack_id></device>
        </resp>
        """;

    private static string Answer(string command, string content) => command switch
    {
        "E2.GetControllerList" => """{ "result": [{ "name": "MAIN" }] }""",
        "E2.GetCellList" => """{ "result": { "data": [{ "cellname": "AC1", "celltype": "169" }] } }""",
        "E2.GetAlarmList" => """{ "result": { "data": [] } }""",
        "E2.GetMultiExpandedStatus" => """{ "result": { "data": [{ "prop": "MAIN:AC1:2057", "value": "1" }] } }""",

        "GetSessionID" => """{ "result": { "sid": "1" } }""",
        "GetSystemInventory" => """{ "result": { "aps": [{ "appname": "AC1", "iid": "1" }] } }""",
        "GetAppDescription" => """{ "result": { "points": [{ "name": "temperature", "val": "1" }] } }""",
        "GetAlarms" => """{ "result": { "alarms": [] } }""",

        "read_sensors" => """
            <resp>
              <sensor><node>1</node><mod>1</mod><point>1</point></sensor>
              <sensor><node>1</node><mod>1</mod><point>2</point></sensor>
            </resp>
            """,
        "read_devices" => """
            <resp>
              <device nodetype="16" node="1" mod="0" point="0" rack_id="1" suction_id="1" />
              <device nodetype="16" node="2" mod="0" point="0" rack_id="1" suction_id="1" />
            </resp>
            """,
        "read_suction_group" => SuctionGroup(XElement.Parse(content)),
        _ => "<resp><value>1</value></resp>"
    };

    private static string SuctionGroup(XElement request) =>
        $"""
        <resp rack_id="{request.Attribute("rack_id")!.Value}" suction_id="{request.Attribute("suction_id")!.Value}">
          <num_circuits>2</num_circuits>
        </resp>
        """;

    protected override void Dispose(bool disposing)
    {
        if (disposing && _handler is not null)
        {
            _handler.Stop();
            _handler.LoopTask.Wait(TimeSpan.FromSeconds(10));
            _handler = null;
            Database.Dispose();
        }

        base.Dispose(disposing);
    }
}
