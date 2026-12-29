using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using BmsGateway.App.Extensions;
using BmsGateway.App.Factories;
using BmsGateway.App.Options;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BmsGateway.App.Tests;

/// <summary>From an entry in the settings to a client that sends its requests to the right address.</summary>
public sealed class DeviceRegistrationTests : IDisposable
{
    private const string Ip = "192.0.2.1"; // Reserved for documentation, never a real device.

    private readonly TempDatabase _database = new(TimeProvider.System);
    private readonly AddressRecorder _network = new();

    public void Dispose() => _database.Dispose();

    private HostApplicationBuilder CreateBuilder(params (string Ip, string Type)[] entries)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Communication:RequestDelaySeconds"] = "1",
            ["Communication:RequestRetryCount"] = "1"
        };

        for (var i = 0; i < entries.Length; i++)
        {
            settings[$"Bms:Entries:{i}:Ip"] = entries[i].Ip;
            settings[$"Bms:Entries:{i}:BmsType"] = entries[i].Type;
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton(_database.Reader);
        builder.Services.AddSingleton<MetricsTracker>();
        builder.Services.Configure<BmsOptions>(builder.Configuration.GetSection(BmsOptions.SectionName));

        // Added before anything else, so that no client can reach the network.
        builder.Services.ConfigureHttpClientDefaults(c => c.ConfigurePrimaryHttpMessageHandler(() => _network));

        return builder;
    }

    private IHost CreateHost(params (string Ip, string Type)[] entries)
    {
        var builder = CreateBuilder(entries);
        builder.AddTransports();

        // The registration of a type sets its own primary handler, so it has to be replaced again.
        foreach (var ip in entries.Select(e => e.Ip).Distinct())
            builder.Services.AddHttpClient(ip).ConfigurePrimaryHttpMessageHandler(() => _network);

        return builder.Build();
    }

    [Theory]
    [InlineData("Danfoss", typeof(DanfossDeviceClient), "http://192.0.2.1/http/xml.cgi")]
    [InlineData("DanfossLegacy", typeof(DanfossLegacyDeviceClient), "http://192.0.2.1/html/xml.cgi")]
    [InlineData("EmersonE2", typeof(E2DeviceClient), "http://192.0.2.1:14106/JSON-RPC")]
    [InlineData("EmersonE3", typeof(E3DeviceClient), "http://192.0.2.1/cgi-bin/mgw.cgi")]
    public async Task Each_type_gets_its_own_client_and_address(string type, Type expectedClient, string expectedAddress)
    {
        using var host = CreateHost((Ip, type));

        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);
        await foreach (var command in client.GetPollingSequenceAsync(CancellationToken.None))
        {
            await command.Action(CancellationToken.None);
            break;
        }

        Assert.IsType(expectedClient, client);
        Assert.NotEmpty(_network.Addresses);
        Assert.All(_network.Addresses, address => Assert.Equal(expectedAddress, address.Split('?')[0]));
    }

    /// <summary>The setting is 1 second here. Covers a retry, a new command after a failure, and one after an answer.</summary>
    [Fact]
    public async Task A_DanfossLegacy_controller_always_gets_a_pause_of_at_least_4_seconds()
    {
        using var host = CreateHost((Ip, "DanfossLegacy"));
        _network.Refuse = count => count <= 2;

        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);
        await foreach (var command in client.GetPollingSequenceAsync(CancellationToken.None))
        {
            await command.Action(CancellationToken.None);
            if (_network.Addresses.Count >= 4)
                break;
        }

        // Timers may fire a few milliseconds early.
        Assert.Equal(4, _network.Times.Count);
        Assert.All(
            _network.Times.Zip(_network.Times.Skip(1), Stopwatch.GetElapsedTime),
            gap => Assert.True(gap >= TimeSpan.FromMilliseconds(3950), $"Only {gap.TotalMilliseconds:F0} ms between requests."));
    }

    [Theory]
    [InlineData("Danfoss")]
    [InlineData("DanfossLegacy")]
    [InlineData("EmersonE2")]
    [InlineData("EmersonE3")]
    public void A_controller_never_gets_more_than_one_connection(string type)
    {
        // Keeps the real handler at the bottom, unlike CreateHost. Nothing is sent.
        var builder = CreateBuilder((Ip, type));
        builder.AddTransports();
        using var host = builder.Build();

        var handler = host.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(Ip);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
            handler = inner;

        Assert.Equal(1, Assert.IsType<SocketsHttpHandler>(handler).MaxConnectionsPerServer);
    }

    [Fact]
    public async Task A_registered_client_rests_for_the_configured_time_when_the_breaker_opens()
    {
        using var host = CreateHost((Ip, "Danfoss")); // The rest is 30 minutes by default, and the pause 1 second.
        _network.Answer = HttpStatusCode.InternalServerError;

        // Without the client, because it would pause after each of these.
        var http = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(Ip);
        for (var i = 0; i < TransportExtensions.BreakerMinimumAttempts; i++)
            (await http.GetAsync("")).Dispose();

        using var cts = new CancellationTokenSource();
        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);
        await using var commands = client.GetPollingSequenceAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await commands.MoveNextAsync());
        var resting = commands.Current.Action(cts.Token);

        // Longer than the pause that follows every request.
        Assert.NotSame(resting, await Task.WhenAny(resting, Task.Delay(TimeSpan.FromSeconds(2.5))));
        Assert.Equal(TransportExtensions.BreakerMinimumAttempts, _network.Addresses.Count);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resting);
    }

    [Theory]
    [InlineData("Danfoss", "read_sensors")]
    [InlineData("DanfossLegacy", "read_sensors")]
    [InlineData("EmersonE2", "E2.GetControllerList")]
    [InlineData("EmersonE3", "GetSessionID")]
    public async Task The_health_status_says_which_request_failed_and_why(string type, string expectedCommand)
    {
        using var host = CreateHost((Ip, type));
        var metrics = host.Services.GetRequiredService<MetricsTracker>();
        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);
        await using var commands = client.GetPollingSequenceAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await commands.MoveNextAsync());

        _network.Answer = HttpStatusCode.InternalServerError;
        await commands.Current.Action(CancellationToken.None);

        Assert.StartsWith($"{expectedCommand}: ", metrics.GetHealthForIp(Ip).LastFailureReason);
        Assert.Contains("500", metrics.GetHealthForIp(Ip).LastFailureReason);

        // An empty page, which is a success for everything below the client.
        _network.Answer = HttpStatusCode.OK;
        await commands.Current.Action(CancellationToken.None);

        Assert.Contains("could not be read", metrics.GetHealthForIp(Ip).LastFailureReason);
    }

    [Fact]
    public void The_longer_pause_does_not_change_the_settings_of_other_types()
    {
        var settings = new CommunicationOptions { RequestDelaySeconds = 2, RequestTimeoutSeconds = 9 };

        var longer = settings.WithMinimumDelay(4);

        Assert.Equal((4, 9), (longer.RequestDelaySeconds, longer.RequestTimeoutSeconds));
        Assert.Equal(2, settings.RequestDelaySeconds);
        Assert.Equal(7, new CommunicationOptions { RequestDelaySeconds = 7 }.WithMinimumDelay(4).RequestDelaySeconds);
    }

    [Fact]
    public void A_repeated_ip_keeps_its_first_type()
    {
        using var host = CreateHost((Ip, "EmersonE3"), ("192.0.2.2", "EmersonE2"), (Ip, "Danfoss"));

        Assert.IsType<E3DeviceClient>(Assert.Single(host.Services.GetKeyedServices<IBmsClient>(Ip)));
        Assert.IsType<E2DeviceClient>(host.Services.GetRequiredKeyedService<IBmsClient>("192.0.2.2"));
    }

    [Fact]
    public void A_type_without_a_client_is_refused_at_startup()
    {
        var error = Assert.Throws<NotSupportedException>(() => CreateBuilder((Ip, "Mock")).AddTransports());

        Assert.Contains("Mock", error.Message);
    }

    [Fact]
    public async Task There_is_one_handler_per_ip()
    {
        // The handlers start polling at once, so they get clients that do nothing.
        var builder = CreateBuilder((Ip, "EmersonE3"), ("192.0.2.2", "EmersonE2"), (Ip, "Danfoss"));
        builder.Services.AddKeyedSingleton<IBmsClient, IdleClient>(Ip);
        builder.Services.AddKeyedSingleton<IBmsClient, IdleClient>("192.0.2.2");
        builder.Services.AddSingleton<BmsHandlerFactory>();
        using var host = builder.Build();

        var handlers = host.Services.GetRequiredService<BmsHandlerFactory>().CreateHandlers();
        handlers.ForEach(h => h.Stop());
        await Task.WhenAll(handlers.Select(h => h.LoopTask));

        Assert.Equal([(Ip, "EmersonE3"), ("192.0.2.2", "EmersonE2")], handlers.Select(h => (h.DeviceIp, h.DeviceType)));
    }

    private sealed class IdleClient : IBmsClient
    {
        public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    /// <summary>Notes where each request would have gone, and answers with an empty page.</summary>
    private sealed class AddressRecorder : HttpMessageHandler
    {
        public ConcurrentQueue<string> Addresses { get; } = new();

        public ConcurrentQueue<long> Times { get; } = new();

        /// <summary>Which requests to answer with 404, by their number starting at 1.</summary>
        public Func<int, bool> Refuse { get; set; } = _ => false;

        /// <summary>The status of every other answer.</summary>
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Addresses.Enqueue(request.RequestUri!.AbsoluteUri);
            Times.Enqueue(Stopwatch.GetTimestamp());
            return Task.FromResult(new HttpResponseMessage(
                Refuse(Times.Count) ? HttpStatusCode.NotFound : Answer));
        }
    }
}
