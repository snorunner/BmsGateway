using System.Net;
using System.Text;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Recording;
using BmsGateway.Transport.Tcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Transport.Tests;

/// <summary>Capture and replay with the real clients, and the details of each device type.</summary>
public sealed class RecordingTransportTests : IDisposable
{
    private const string Ip = "192.0.2.1";
    private static readonly TimeSpan PollingTime = TimeSpan.FromMinutes(1);

    private readonly TempRecording _recording = new();

    public void Dispose() => _recording.Dispose();

    private static HttpExchangeFormat FormatOf(ControllerType type) => type switch
    {
        ControllerType.E2 => new EmersonE2ExchangeFormat(),
        ControllerType.E3 => new EmersonE3ExchangeFormat(),
        _ => new DanfossExchangeFormat()
    };

    private RecordingTransport<TRequest, TResponse> Record<TRequest, TResponse>(
        IExchangeFormat<TRequest, TResponse> format, ITransport<TRequest, TResponse>? live, bool replay) =>
        new(live, replay, format, _recording.Store, "Test", Ip, NullLogger.Instance);

    private FakeController CreateController(ControllerType type, bool capture, bool replay) => new(type)
    {
        Wrap = live => Record(FormatOf(type), capture ? live : null, replay)
    };

    /// <summary>Polls a new controller with an empty database, and returns what was stored.</summary>
    private static async Task<string> PollAsync(FakeController controller)
    {
        controller.StartPolling();
        await controller.PollAsync(PollingTime);
        return (await controller.Database.Reader.GetHotRowsAsJsonAsync()).ToJsonString();
    }

    [Theory]
    [InlineData(ControllerType.E2)]
    [InlineData(ControllerType.E3)]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task A_replay_gives_the_same_telemetry_without_the_controller(ControllerType type)
    {
        using var original = CreateController(type, capture: true, replay: false);
        var telemetry = await PollAsync(original);
        Assert.NotEqual("[]", telemetry);
        Assert.True(original.ListDependentCount > 0);

        using var replayed = CreateController(type, capture: false, replay: true);

        Assert.Equal(telemetry, await PollAsync(replayed));
        Assert.Equal(0, replayed.TotalCount);
    }

    [Theory]
    [InlineData(ControllerType.E2)]
    [InlineData(ControllerType.E3)]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task A_replay_without_captures_never_contacts_the_controller(ControllerType type)
    {
        using var controller = CreateController(type, capture: false, replay: true);

        Assert.Equal("[]", await PollAsync(controller));
        Assert.Equal(0, controller.TotalCount);
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetAlarmList")]
    [InlineData(ControllerType.Danfoss, "read_meters")]
    [InlineData(ControllerType.DanfossLegacy, "read_meters")]
    public async Task With_both_only_missing_commands_are_sent_and_then_saved(ControllerType type, string missing)
    {
        using var original = CreateController(type, capture: true, replay: false);
        original.Fails = command => command == missing;
        await PollAsync(original);

        using var both = CreateController(type, capture: true, replay: true);
        await PollAsync(both);

        // Polled several times, but sent once.
        Assert.Equal(1, both.Count(missing));
        Assert.Equal(1, both.TotalCount);
    }

    /// <summary>The controller would refuse a command with the session of the saved response.</summary>
    [Fact]
    public async Task With_both_an_E3_command_is_sent_with_a_new_session()
    {
        using var original = CreateController(ControllerType.E3, capture: true, replay: false);
        original.Answers["GetSessionID"] = """{ "result": { "sid": "old-session" } }""";
        original.Fails = command => command == "GetAlarms";
        await PollAsync(original);

        using var both = CreateController(ControllerType.E3, capture: true, replay: true);
        both.Answers["GetSessionID"] = """{ "result": { "sid": "new-session" } }""";
        await PollAsync(both);

        Assert.Contains("new-session", Assert.Single(both.Requests("GetAlarms")));
        Assert.Equal(1, both.Count("GetSessionID"));
        Assert.Equal(2, both.TotalCount);
    }

    /// <summary>An expired session is reported in a successful response.</summary>
    [Fact]
    public async Task An_expired_E3_session_does_not_hide_the_last_good_response()
    {
        using var controller = CreateController(ControllerType.E3, capture: true, replay: false);
        var telemetry = await PollAsync(controller);
        controller.Answers["GetAppDescription"] = """{ "result": { "message": "expired" } }""";
        await controller.PollAsync(PollingTime);
        Assert.Contains(_recording.GetAll(), e => e.GetResponseText().Contains("expired"));

        using var replayed = CreateController(ControllerType.E3, capture: false, replay: true);

        Assert.Equal(telemetry, await PollAsync(replayed));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "text/xml; charset=iso-8859-1", true)]
    [InlineData(HttpStatusCode.OK, "not a content type", true)]
    [InlineData(HttpStatusCode.OK, null, true)]
    [InlineData(HttpStatusCode.InternalServerError, "text/html", false)]
    public async Task A_response_is_replayed_exactly(HttpStatusCode status, string? contentType, bool isSuccess)
    {
        byte[] body = [.. "<resp>"u8, 0xB0, .. "F</resp>"u8]; // A degree sign that is not valid UTF-8.
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
        if (contentType is not null)
            response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        var live = new StubTransport<HttpRequestMessage, HttpResponseMessage>(isSuccess
            ? TransportResult<HttpResponseMessage>.Success(response)
            : TransportResult<HttpResponseMessage>.Failure(response, "Failed."));

        await Record(new DanfossExchangeFormat(), live, replay: false).SendAsync(Danfoss("<cmd/>"));
        var result = await Record(new DanfossExchangeFormat(), live: null, replay: true).SendAsync(Danfoss("<cmd/>"));

        Assert.Equal(isSuccess, result.IsSuccess);
        Assert.Equal(status, result.Value!.StatusCode);
        Assert.Equal(body, await result.Value.Content.ReadAsByteArrayAsync());
        Assert.Equal(contentType, result.Value.Content.Headers.NonValidated.TryGetValues("Content-Type", out var values)
            ? values.ToString()
            : null);
    }

    [Fact]
    public async Task With_both_a_saved_error_is_requested_again()
    {
        var error = new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("busy") };
        var live = new StubTransport<HttpRequestMessage, HttpResponseMessage>(
            TransportResult<HttpResponseMessage>.Failure(error, "Failed."));
        var transport = Record(new DanfossExchangeFormat(), live, replay: true);

        await transport.SendAsync(Danfoss("<cmd/>"));
        await transport.SendAsync(Danfoss("<cmd/>"));

        Assert.Equal(2, live.Count);
        Assert.False(Assert.Single(_recording.GetAll()).IsUsable);
    }

    /// <summary>A Danfoss reports its own errors in a successful response.</summary>
    [Theory]
    [InlineData("""<resp error="0"><total>0</total></resp>""", true)]
    [InlineData("<resp><total>0</total></resp>", true)]
    [InlineData("""<resp error="39">Error: INV ID</resp>""", false)]
    [InlineData("<resp>", false)]
    public async Task A_Danfoss_error_is_not_usable(string content, bool isUsable)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        var live = new StubTransport<HttpRequestMessage, HttpResponseMessage>(
            TransportResult<HttpResponseMessage>.Success(response));

        await Record(new DanfossExchangeFormat(), live, replay: false).SendAsync(Danfoss("<cmd/>"));

        Assert.Equal(isUsable, Assert.Single(_recording.GetAll()).IsUsable);
    }

    [Fact]
    public async Task A_command_without_a_response_saves_nothing()
    {
        var live = new StubTransport<HttpRequestMessage, HttpResponseMessage>(
            TransportResult<HttpResponseMessage>.Failure("Timed out."));

        var result = await Record(new DanfossExchangeFormat(), live, replay: false).SendAsync(Danfoss("<cmd/>"));

        Assert.Equal("Timed out.", result.ErrorMessage);
        Assert.Empty(_recording.GetAll());
    }

    [Fact]
    public async Task A_failure_to_save_does_not_affect_polling()
    {
        var response = TransportResult<HttpResponseMessage>.Success(new HttpResponseMessage(HttpStatusCode.OK));
        var live = new StubTransport<HttpRequestMessage, HttpResponseMessage>(response);
        using (var db = _recording.CreateDbContext())
            db.Database.EnsureDeleted();

        Assert.Same(response, await Record(new DanfossExchangeFormat(), live, replay: false).SendAsync(Danfoss("<cmd/>")));
    }

    [Fact]
    public async Task The_order_of_Danfoss_addresses_does_not_matter()
    {
        var format = new DanfossExchangeFormat();

        var ab = await format.DescribeAsync(Danfoss("""<cmd action="x"><s node="1"/><s node="2"/></cmd>"""), default);
        var ba = await format.DescribeAsync(Danfoss("""<cmd action="x"><s node="2"/><s node="1"/></cmd>"""), default);
        var a = await format.DescribeAsync(Danfoss("""<cmd action="x"><s node="1"/></cmd>"""), default);

        Assert.Equal(ab.Identity, ba.Identity);
        Assert.NotEqual(ab.Identity, a.Identity);
        Assert.NotEqual(ab.Text, ba.Text); // Saved as it was sent.
    }

    [Fact]
    public async Task A_Veeder_Root_response_is_replayed_and_the_security_code_is_never_saved()
    {
        byte[] answer = [1, 2, 3];
        var live = new StubTransport<TcpRequest, byte[]>(TransportResult<byte[]>.Success(answer));
        var request = new VeederRootProtocol("S3CRET").CreateRequest(VeederRootReport.TankInventory);
        Assert.Contains("S3CRET", Encoding.ASCII.GetString(request.Payload.Span));

        await Record(new TcpExchangeFormat(), live, replay: false).SendAsync(request);

        // Another code, because the captures may come from another machine.
        var result = await Record(new TcpExchangeFormat(), live: null, replay: true)
            .SendAsync(new VeederRootProtocol().CreateRequest(VeederRootReport.TankInventory));
        Assert.Equal(answer, result.Value);
        Assert.Equal("i20100", Assert.Single(_recording.GetAll()).RawCommand);
    }

    private static HttpRequestMessage Danfoss(string xml) =>
        new(HttpMethod.Post, "http://192.0.2.1/") { Content = new StringContent(xml) };

    private sealed class StubTransport<TRequest, TResponse>(TransportResult<TResponse> result) : ITransport<TRequest, TResponse>
    {
        public int Count { get; private set; }

        public Task<TransportResult<TResponse>> SendAsync(TRequest request, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult(result);
        }
    }
}
