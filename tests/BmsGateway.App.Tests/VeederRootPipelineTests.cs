using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using BmsGateway.App.Extensions;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Tcp;
using BmsGateway.Transport.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly.Registry;

namespace BmsGateway.App.Tests;

/// <summary>
/// A Veeder-Root console gets the same protections as the HTTP controllers. The tests use the pipeline that the
/// app registers, and only connect to 127.0.0.1.
/// </summary>
public sealed class VeederRootPipelineTests
{
    private const string Ip = "127.0.0.1";
    private const int AttemptsToOpen = TransportExtensions.BreakerMinimumAttempts;

    private readonly RetryCounter _log = new();

    private IHost CreateHost(int port, string? securityCode = null, int retryCount = 1)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Communication:RequestDelaySeconds"] = "1",
            ["Communication:RequestTimeoutSeconds"] = "15",
            ["Communication:RequestRetryCount"] = retryCount.ToString(),
            ["Communication:PauseFailureRatio"] = "0.8",
            ["Bms:Entries:0:Ip"] = Ip,
            ["Bms:Entries:0:BmsType"] = "VeederRootTls350",
            ["Bms:Entries:0:Port"] = port.ToString(),
            ["Bms:Entries:0:SecurityCode"] = securityCode
        });
        builder.Logging.AddProvider(_log);
        builder.Services.AddSingleton<MetricsTracker>();
        builder.AddTransports();

        return builder.Build();
    }

    /// <summary>The registered pipeline without the pause after each request, which has its own tests.</summary>
    private static TcpTransport Connect(IHost host, IPEndPoint endpoint, TimeSpan timeout, int breakDelay = 0) =>
        new(endpoint, timeout, requestDelay: 0, breakDelay, host.Services
            .GetRequiredService<ResiliencePipelineProvider<string>>()
            .GetPipeline<byte[]>(TransportExtensions.GetTcpPipelineName(Ip)));

    private static TcpRequest Request => new VeederRootProtocol().CreateRequest(VeederRootReport.TankInventory);

    [Fact]
    public async Task The_registered_client_reads_a_console()
    {
        using var console = FakeConsole.Answering(_ => "11");
        using var host = CreateHost(console.Endpoint.Port, "SECRET");
        var client = Assert.IsType<VeederRootDeviceClient>(host.Services.GetRequiredKeyedService<IBmsClient>(Ip));

        await foreach (var command in client.GetPollingSequenceAsync(CancellationToken.None))
        {
            if (command.Name == nameof(VeederRootReport.Units))
                Assert.Contains("US", (await command.Action(CancellationToken.None))!.ToJsonString());
        }

        Assert.Equal(["SECRETi50500"], console.Commands);
        Assert.DoesNotContain("SECRET", _log.Text);
    }

    [Fact]
    public async Task The_registered_client_pauses_between_commands()
    {
        using var console = FakeConsole.Answering(_ => "11");
        using var host = CreateHost(console.Endpoint.Port);
        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);

        await foreach (var command in client.GetPollingSequenceAsync(CancellationToken.None))
        {
            await command.Action(CancellationToken.None);
            if (console.Commands.Count == 2)
                break;
        }

        // The setting is 1 second. Timers may fire a few milliseconds early.
        var gap = Assert.Single(console.GetGaps());
        Assert.True(gap >= TimeSpan.FromMilliseconds(950), $"Only {gap.TotalMilliseconds:F0} ms between commands.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failing_console_is_left_alone(bool hangsUp)
    {
        using var console = hangsUp ? FakeConsole.HangingUp() : FakeConsole.Silent();
        using var host = CreateHost(console.Endpoint.Port);
        await using var transport = Connect(host, console.Endpoint, TimeSpan.FromMilliseconds(200), breakDelay: 1800);

        // Exactly one command each, so these failures are not retried either.
        for (var i = 1; i <= AttemptsToOpen; i++)
        {
            Assert.False((await transport.SendAsync(Request)).IsSuccess);
            Assert.Equal(i, console.Commands.Count);
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendAsync(Request, cts.Token));

        Assert.Equal(AttemptsToOpen, console.Commands.Count);
    }

    /// <summary>A console with old software answers like this. It is healthy, so polling must not stop.</summary>
    [Fact]
    public async Task Unknown_commands_do_not_stop_polling()
    {
        using var console = new FakeConsole(async (_, stream, ct) => await stream.WriteAsync(FakeConsole.UnknownCommand, ct));
        using var host = CreateHost(console.Endpoint.Port);
        await using var transport = Connect(host, console.Endpoint, TimeSpan.FromSeconds(10));

        for (var i = 0; i < AttemptsToOpen * 2; i++)
            Assert.True((await transport.SendAsync(Request)).IsSuccess);

        Assert.Equal(AttemptsToOpen * 2, console.Commands.Count);
    }

    [Fact]
    public async Task Only_a_refused_connection_is_retried()
    {
        using var host = CreateHost(port: 1);
        await using var transport = Connect(host, GetClosedPort(), TimeSpan.FromSeconds(15));

        Assert.False((await transport.SendAsync(Request)).IsSuccess);

        Assert.Equal(1, _log.Retries);
    }

    [Fact]
    public async Task The_health_status_follows_the_console()
    {
        using var healthy = FakeConsole.Answering(_ => "11");
        using var old = new FakeConsole(async (_, stream, ct) => await stream.WriteAsync(FakeConsole.UnknownCommand, ct));
        using var failing = FakeConsole.HangingUp();
        using var unreadable = FakeConsole.Answering(_ => "");
        using var host = CreateHost(healthy.Endpoint.Port);
        var metrics = host.Services.GetRequiredService<MetricsTracker>();

        await ReadUnitsAsync(healthy);
        Assert.Equal("Healthy", metrics.GetHealthForIp(Ip).Status);

        await ReadUnitsAsync(failing);
        Assert.Equal("DegradedOrOpen", metrics.GetHealthForIp(Ip).Status);

        await ReadUnitsAsync(old); // Does not know the report, but works.
        Assert.Equal("Healthy", metrics.GetHealthForIp(Ip).Status);

        await Assert.ThrowsAsync<FormatException>(() => ReadUnitsAsync(unreadable));
        Assert.Equal("DegradedOrOpen", metrics.GetHealthForIp(Ip).Status);
        Assert.Contains("Units: The answer could not be read", metrics.GetHealthForIp(Ip).LastFailureReason);

        async Task ReadUnitsAsync(FakeConsole console)
        {
            await using var transport = Connect(host, console.Endpoint, TimeSpan.FromSeconds(10));
            var client = new VeederRootDeviceClient(transport, new VeederRootProtocol(), Ip, metrics);

            await foreach (var command in client.GetPollingSequenceAsync(CancellationToken.None))
            {
                if (command.Name == nameof(VeederRootReport.Units))
                    await command.Action(CancellationToken.None);
            }
        }
    }

    [Fact]
    public async Task The_health_status_says_which_report_failed_and_why()
    {
        using var console = FakeConsole.HangingUp();
        using var host = CreateHost(console.Endpoint.Port);
        var client = host.Services.GetRequiredKeyedService<IBmsClient>(Ip);
        await using var commands = client.GetPollingSequenceAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await commands.MoveNextAsync());

        await commands.Current.Action(CancellationToken.None);

        var reason = host.Services.GetRequiredService<MetricsTracker>().GetHealthForIp(Ip).LastFailureReason;
        Assert.Matches("^SoftwareVersion: .+", reason);
    }

    private static IPEndPoint GetClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (IPEndPoint)listener.LocalEndpoint;
    }

    private sealed class RetryCounter : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string Text => string.Join('\n', _lines);

        public int Retries => _lines.Count(l => l.Contains("Could not connect."));

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
