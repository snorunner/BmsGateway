using System.Net;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.App.Tests;

/// <summary>The health status follows the result of each request, through the pipeline that the app registers.</summary>
public sealed class HealthStatusTests : IDisposable
{
    private const string Ip = "192.0.2.1"; // Reserved for documentation, never a real device.

    private readonly TempDatabase _database = new(TimeProvider.System);
    private readonly MetricsTracker _metrics = new(NullLogger<MetricsTracker>.Instance);

    private EndpointHealthSummary Health => _metrics.GetHealthForIp(Ip);

    public void Dispose()
    {
        _metrics.Dispose();
        _database.Dispose();
    }

    /// <summary>Sends the first command of an E2 a number of times, without the pauses between requests.</summary>
    private async Task SendAsync(IHost host, int requests)
    {
        await using var transport = new HttpTransport(
            host.Services.GetRequiredService<IHttpClientFactory>(), Ip, requestDelay: 0, breakDelay: 0);
        var client = new E2DeviceClient(
            transport, Ip, _database.Reader, NullLogger<E2DeviceClient>.Instance, _metrics);
        await using var commands = client.GetPollingSequenceAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await commands.MoveNextAsync());

        for (var i = 0; i < requests; i++)
            await commands.Current.Action(CancellationToken.None);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    /// <summary>14 are enough to open the breaker. The requests that it holds back failed too.</summary>
    [Theory]
    [InlineData(Failure.NotFound)]
    [InlineData(Failure.InternalServerError)]
    [InlineData(Failure.ServiceUnavailable)]
    [InlineData(Failure.RefusesConnection)]
    [InlineData(Failure.NeverAnswers)]
    [InlineData(Failure.DropsDuringBody)]
    public async Task Every_failed_request_counts_once(Failure failure)
    {
        using var host = PipelineHost.Create(
            TimeSpan.FromMilliseconds(100), retryCount: 1, (Ip, FakeController.That(failure)));

        await SendAsync(host, requests: 14);

        Assert.Equal(("DegradedOrOpen", 14), (Health.Status, Health.ConsecutiveFailures));
        Assert.NotNull(Health.LastFailure);
        Assert.Null(Health.LastSuccess);
    }

    /// <summary>The breaker does not open for these, so nothing else would show that there is a problem.</summary>
    [Fact]
    public async Task An_unreadable_answer_is_a_failure()
    {
        using var host = PipelineHost.Create(null, retryCount: 1, (Ip, FakeController.Returning(HttpStatusCode.OK)));

        await SendAsync(host, requests: 14);

        Assert.Equal(("DegradedOrOpen", 14), (Health.Status, Health.ConsecutiveFailures));
        Assert.Null(Health.LastSuccess);
    }

    [Fact]
    public async Task One_success_resets_the_count()
    {
        var controller = new FakeController((n, _) => Task.FromResult(n <= 3
            ? Answer(HttpStatusCode.InternalServerError, "")
            : Answer(HttpStatusCode.OK, """{ "result": [{ "name": "MAIN" }] }""")));
        using var host = PipelineHost.Create(null, retryCount: 1, (Ip, controller));

        await SendAsync(host, requests: 3);
        Assert.Equal(("DegradedOrOpen", 3), (Health.Status, Health.ConsecutiveFailures));

        await SendAsync(host, requests: 1);
        Assert.Equal(("Healthy", 0), (Health.Status, Health.ConsecutiveFailures));
        Assert.True(Health.LastSuccess >= Health.LastFailure);
        Assert.Contains("500", Health.LastFailureReason); // Stays, like the time.
    }

    [Fact]
    public async Task A_retry_that_works_is_a_success()
    {
        var controller = new FakeController((n, _) => Task.FromResult(n == 1
            ? Answer(HttpStatusCode.NotFound, "")
            : Answer(HttpStatusCode.OK, """{ "result": [{ "name": "MAIN" }] }""")));
        using var host = PipelineHost.Create(null, retryCount: 1, (Ip, controller));

        await SendAsync(host, requests: 1);

        Assert.Equal(2, controller.RequestCount);
        Assert.Equal(("Healthy", 0), (Health.Status, Health.ConsecutiveFailures));
        Assert.Null(Health.LastFailure);
    }
}
