using System.Net;
using BmsGateway.App.Extensions;
using BmsGateway.App.Options;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Polly.CircuitBreaker;

namespace BmsGateway.App.Tests;

/// <summary>
/// Runs the pipeline that <see cref="TransportExtensions.AddTransports"/> builds for real controllers,
/// with a <see cref="FakeController"/> in place of the network.
/// </summary>
public sealed class CircuitBreakerTests
{
    private const string Ip = "192.0.2.1"; // Reserved for documentation, never a real device.
    private const string OtherIp = "192.0.2.2";

    private const int AttemptsToOpen = TransportExtensions.BreakerMinimumAttempts;

    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(100);

    private static IHost CreateHost(TimeSpan? timeout, params (string Ip, FakeController Controller)[] controllers)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Communication:RequestDelaySeconds"] = "1",
            ["Communication:RequestTimeoutSeconds"] = "15",
            ["Communication:RequestRetryCount"] = "1",
            ["Communication:PauseFailureRatio"] = "0.8",
            ["Communication:CircuitBreakDurationSeconds"] = "1800"
        };

        for (var i = 0; i < controllers.Length; i++)
        {
            settings[$"Bms:Entries:{i}:Ip"] = controllers[i].Ip;
            settings[$"Bms:Entries:{i}:BmsType"] = "EmersonE2";
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddTransports();

        foreach (var (ip, controller) in controllers)
        {
            var client = builder.Services.AddHttpClient(ip).ConfigurePrimaryHttpMessageHandler(() => controller);

            // Settings are in whole seconds. This only shortens the wait; the timeout works the same way.
            if (timeout is { } value)
                client.ConfigureHttpClient(c => c.Timeout = value);
        }

        return builder.Build();
    }

    private static async Task<Exception?> SendAsync(IHost host, string ip = Ip, CancellationToken ct = default)
    {
        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ip);

        return await Record.ExceptionAsync(async () =>
        {
            using var response = await client.PostAsync("", new StringContent("test"), ct);
        });
    }

    [Theory]
    [InlineData(Failure.NotFound)]
    [InlineData(Failure.InternalServerError)]
    [InlineData(Failure.ServiceUnavailable)]
    [InlineData(Failure.RefusesConnection)]
    [InlineData(Failure.ThrowsUnexpectedly)]
    [InlineData(Failure.NeverAnswers)]
    [InlineData(Failure.StallsDuringBody)]
    [InlineData(Failure.DropsDuringBody)]
    public async Task A_failing_controller_is_left_alone(Failure failure)
    {
        var controller = FakeController.That(failure);
        using var host = CreateHost(ShortTimeout, (Ip, controller));

        // Some failures are retried, so the number of sends varies. The number of requests must not.
        for (var i = 0; i < AttemptsToOpen; i++)
            await SendAsync(host);

        for (var i = 0; i < 5; i++)
            Assert.IsType<BrokenCircuitException>(await SendAsync(host));

        Assert.Equal(AttemptsToOpen, controller.RequestCount);
    }

    [Fact]
    public async Task A_healthy_controller_keeps_being_polled()
    {
        var controller = FakeController.Returning(HttpStatusCode.OK);
        using var host = CreateHost(null, (Ip, controller));

        for (var i = 0; i < 30; i++)
            Assert.Null(await SendAsync(host));

        Assert.Equal(30, controller.RequestCount);
    }

    [Fact]
    public async Task Failures_below_the_configured_ratio_do_not_stop_polling()
    {
        var controller = new FakeController((n, _) => Task.FromResult(
            new HttpResponseMessage(n % 2 == 0 ? HttpStatusCode.OK : HttpStatusCode.InternalServerError)));
        using var host = CreateHost(null, (Ip, controller));

        for (var i = 0; i < 30; i++)
            Assert.Null(await SendAsync(host));

        Assert.Equal(30, controller.RequestCount);
    }

    [Fact]
    public async Task A_failing_controller_does_not_stop_polling_of_another()
    {
        var healthy = FakeController.Returning(HttpStatusCode.OK);
        using var host = CreateHost(ShortTimeout, (Ip, FakeController.That(Failure.NeverAnswers)), (OtherIp, healthy));

        for (var i = 0; i <= AttemptsToOpen; i++)
            await SendAsync(host);

        Assert.IsType<BrokenCircuitException>(await SendAsync(host));
        Assert.Null(await SendAsync(host, OtherIp));
        Assert.Equal(1, healthy.RequestCount);
    }

    // Retrying these would add load exactly when the controller is struggling.
    [Theory]
    [InlineData(Failure.InternalServerError, false)]
    [InlineData(Failure.ServiceUnavailable, false)]
    [InlineData(Failure.DropsDuringBody, false)]
    [InlineData(Failure.NeverAnswers, true)]
    [InlineData(Failure.StallsDuringBody, true)]
    public async Task Signs_of_overload_are_not_retried(Failure failure, bool shortTimeout)
    {
        var controller = FakeController.That(failure);
        using var host = CreateHost(shortTimeout ? ShortTimeout : null, (Ip, controller));

        await SendAsync(host);

        Assert.Equal(1, controller.RequestCount);
    }

    [Theory]
    [InlineData(5, 2, 300)]
    [InlineData(15, 1, 300)]
    [InlineData(60, 1, 792)]
    [InlineData(int.MaxValue, int.MaxValue, 86400)]
    public void Window_is_long_enough_for_slow_timeouts(int timeout, int delay, int expectedSeconds)
    {
        var settings = new CommunicationOptions { RequestTimeoutSeconds = timeout, RequestDelaySeconds = delay };

        Assert.Equal(expectedSeconds, TransportExtensions.GetSamplingDuration(settings).TotalSeconds, precision: 3);
    }

    [Fact]
    public async Task Cancelling_stops_the_request()
    {
        using var host = CreateHost(null, (Ip, FakeController.That(Failure.NeverAnswers)));
        using var cts = new CancellationTokenSource(ShortTimeout);

        Assert.IsAssignableFrom<OperationCanceledException>(await SendAsync(host, ct: cts.Token));
    }

    [Fact]
    public async Task Transport_waits_out_the_break_without_contacting_the_controller()
    {
        var controller = FakeController.That(Failure.NeverAnswers);
        using var host = CreateHost(ShortTimeout, (Ip, controller));
        await using var transport = new HttpTransport(
            host.Services.GetRequiredService<IHttpClientFactory>(), Ip, requestDelay: 0, breakDelay: 1800);

        for (var i = 0; i < AttemptsToOpen; i++)
            Assert.False((await transport.SendAsync(new HttpRequestMessage(HttpMethod.Post, ""))).IsSuccess);

        using var cts = new CancellationTokenSource();
        var paused = transport.SendAsync(new HttpRequestMessage(HttpMethod.Post, ""), cts.Token);

        Assert.NotSame(paused, await Task.WhenAny(paused, Task.Delay(ShortTimeout * 5)));
        Assert.Equal(AttemptsToOpen, controller.RequestCount);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => paused);
    }
}
