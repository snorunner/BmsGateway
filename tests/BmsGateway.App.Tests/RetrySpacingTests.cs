using System.Net;
using System.Net.Http.Headers;
using BmsGateway.App.Extensions;
using BmsGateway.App.Options;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BmsGateway.App.Tests;

/// <summary>
/// RequestDelaySeconds is the minimum pause before any request to a controller, including retries.
/// The tests use a delay of 1 second.
/// </summary>
public sealed class RetrySpacingTests
{
    // Timers may fire a few milliseconds early.
    private static readonly TimeSpan MinimumGap = TimeSpan.FromMilliseconds(950);

    /// <summary>
    /// Retry delays are random, so this uses many controllers at once instead of relying on a single sample.
    /// </summary>
    private static async Task<List<TimeSpan>> MeasureGapsAsync(
        int retryCount,
        int sendsPerController,
        Func<FakeController> createController)
    {
        var controllers = Enumerable.Range(1, 25)
            .Select(i => (Ip: $"192.0.2.{i}", Controller: createController()))
            .ToArray();
        using var host = PipelineHost.Create(timeout: null, retryCount, controllers);
        var clientFactory = host.Services.GetRequiredService<IHttpClientFactory>();

        await Task.WhenAll(controllers.Select(async c =>
        {
            await using var transport = new HttpTransport(clientFactory, c.Ip, requestDelay: 1, breakDelay: 1);

            for (var i = 0; i < sendsPerController; i++)
                await transport.SendAsync(new HttpRequestMessage(HttpMethod.Post, ""));
        }));

        Assert.All(controllers, c => Assert.Equal(sendsPerController * (retryCount + 1), c.Controller.RequestCount));

        return [.. controllers.SelectMany(c => c.Controller.GetGaps())];
    }

    private static FakeController RetryAfter(TimeSpan delay) => new((_, _) =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
        return Task.FromResult(response);
    });

    [Theory]
    [InlineData(0, 0, 2)]
    [InlineData(0, 1, 2.5)]
    [InlineData(1, 0, 4)]
    [InlineData(2, 0, 8)]
    [InlineData(2, 1, 10)]
    [InlineData(5000, 1, 86400)]
    public void Delay_doubles_and_jitter_only_lengthens_it(int attemptNumber, double jitter, double expectedSeconds)
    {
        var settings = new CommunicationOptions { RequestDelaySeconds = 2 };

        var delay = TransportExtensions.GetRetryDelay(settings, attemptNumber, jitter);

        Assert.Equal(expectedSeconds, delay.TotalSeconds, precision: 3);
    }

    [Theory]
    [InlineData(-3600, 2)]
    [InlineData(3600, 3600)]
    public void Retry_after_date_is_respected_only_if_later(int secondsFromNow, double expectedSeconds)
    {
        var settings = new CommunicationOptions { RequestDelaySeconds = 2 };
        var retryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(secondsFromNow));

        var delay = TransportExtensions.GetRetryDelay(settings, attemptNumber: 0, jitter: 0, retryAfter);

        Assert.InRange(delay.TotalSeconds, expectedSeconds - (secondsFromNow > 0 ? 30 : 0), expectedSeconds);
    }

    [Theory]
    [InlineData(Failure.NotFound)]
    [InlineData(Failure.RefusesConnection)]
    public async Task Requests_are_never_closer_than_the_configured_delay(Failure failure)
    {
        var gaps = await MeasureGapsAsync(retryCount: 2, sendsPerController: 1, () => FakeController.That(failure));

        Assert.All(gaps, gap => Assert.True(gap >= MinimumGap, $"Only {gap.TotalMilliseconds:F0} ms between requests."));
    }

    [Fact]
    public async Task The_delay_also_applies_between_retries_and_the_next_command()
    {
        var gaps = await MeasureGapsAsync(
            retryCount: 1, sendsPerController: 2, () => FakeController.That(Failure.NotFound));

        Assert.All(gaps, gap => Assert.True(gap >= MinimumGap, $"Only {gap.TotalMilliseconds:F0} ms between requests."));
    }

    [Fact]
    public async Task A_controller_cannot_ask_for_a_shorter_delay()
    {
        var gaps = await MeasureGapsAsync(retryCount: 1, sendsPerController: 1, () => RetryAfter(TimeSpan.Zero));

        Assert.All(gaps, gap => Assert.True(gap >= MinimumGap, $"Only {gap.TotalMilliseconds:F0} ms between requests."));
    }

    [Fact]
    public async Task A_controller_can_ask_for_a_longer_delay()
    {
        var gaps = await MeasureGapsAsync(retryCount: 1, sendsPerController: 1, () => RetryAfter(TimeSpan.FromSeconds(3)));

        Assert.All(gaps, gap => Assert.True(gap >= TimeSpan.FromMilliseconds(2950), $"Only {gap.TotalMilliseconds:F0} ms between requests."));
    }
}
