using BmsGateway.App.Options;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace BmsGateway.App.Extensions;

public static class TransportExtensions
{
    // Attempts within the sampling window before the breaker judges a controller.
    internal const int BreakerMinimumAttempts = 10;

    /// <summary>
    /// Registers a connection and a client for every controller in the settings. An IP that is listed more than
    /// once is only used the first time.
    /// </summary>
    public static void AddTransports(this IHostApplicationBuilder builder)
    {
        var commSettings = builder.Configuration
            .GetSection(CommunicationOptions.SectionName)
            .Get<CommunicationOptions>() ?? new CommunicationOptions();

        var endpoints = builder.Configuration
            .GetSection(BmsOptions.SectionName)
            .Get<BmsOptions>()?
            .Entries
            ?? [];

        var recording = builder.GetRecordingOptions();

        foreach (var ep in endpoints.DistinctBy(e => e.Ip))
        {
            builder.Services.AddDevice(ep, commSettings, recording);
        }
    }

    /// <summary>Registers an HTTP client named after the IP, with the protections against overload.</summary>
    internal static void AddHttpController(
        this IServiceCollection services, string ip, string url, CommunicationOptions commSettings)
    {
        var httpClient = services.AddHttpClient(ip, client =>
        {
            client.BaseAddress = new Uri(url);
            client.Timeout = TimeSpan.FromSeconds(commSettings.RequestTimeoutSeconds);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = commSettings.KeepAlive
                ? TimeSpan.FromMinutes(10)
                : TimeSpan.Zero,
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 1
        });

        httpClient.AddResilienceHandler("Pipeline", (builder, context) =>
        {
            var loggerFactory = context.ServiceProvider.GetRequiredService<ILoggerFactory>();
            var logger = loggerFactory.CreateLogger($"BmsGateway.Resilience.{ip}");

            builder.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = commSettings.RequestRetryCount,

                // Replaces Polly's built-in delay, whose jitter can shorten the wait as well as lengthen it.
                DelayGenerator = args => ValueTask.FromResult<TimeSpan?>(GetRetryDelay(
                    commSettings,
                    args.AttemptNumber,
                    jitter: Random.Shared.NextDouble(),
                    retryAfter: args.Outcome.Result?.Headers.RetryAfter)),

                ShouldHandle = args =>
                {
                    if (args.Outcome.Result is HttpResponseMessage response)
                    {
                        return ValueTask.FromResult(
                            (int)response.StatusCode >= 400 && (int)response.StatusCode < 500
                        );
                    }

                    return ValueTask.FromResult(args.Outcome.Exception is HttpRequestException);
                },

                OnRetry = args =>
                {
                    logger.LogWarning(
                        "[{Ip}] Transient failure. Attempt {Attempt} in {Delay}ms. Reason: {Exception}",
                        ip, args.AttemptNumber + 1, args.RetryDelay.TotalMilliseconds, args.Outcome.Exception?.Message ?? "Non-success status code");
                    return ValueTask.CompletedTask;
                }
            });

            // Overloaded controllers usually stop answering, which arrives here as a cancellation caused by
            // HttpClient.Timeout.
            builder.AddCircuitBreaker(CreateBreaker<HttpResponseMessage>(
                ip, commSettings, logger, isFailure: response => response.StatusCode >= HttpStatusCode.BadRequest));
        });

        // Added last, so it runs inside the breaker.
        httpClient.AddHttpMessageHandler(() => new ResponseBufferingHandler());
    }

    /// <summary>
    /// The name of the pipeline of a TCP controller. <see cref="MetricsTracker"/> takes the IP from it for the
    /// last exception, so it has the same form as the names that HttpClient gives to its pipelines.
    /// </summary>
    internal static string GetTcpPipelineName(string ip) => $"{ip}-Pipeline";

    /// <summary>
    /// Registers the protections against overload for a controller that is reached through a raw TCP connection.
    /// </summary>
    internal static void AddTcpController(this IServiceCollection services, string ip, CommunicationOptions commSettings)
    {
        services.AddResiliencePipeline<string, byte[]>(GetTcpPipelineName(ip), (builder, context) =>
        {
            var loggerFactory = context.ServiceProvider.GetRequiredService<ILoggerFactory>();
            var logger = loggerFactory.CreateLogger($"BmsGateway.Resilience.{ip}");

            builder.AddRetry(new RetryStrategyOptions<byte[]>
            {
                MaxRetryAttempts = commSettings.RequestRetryCount,
                DelayGenerator = args => ValueTask.FromResult<TimeSpan?>(GetRetryDelay(
                    commSettings,
                    args.AttemptNumber,
                    jitter: Random.Shared.NextDouble())),

                // Only if there was no connection. After that, the controller may already be working on the command.
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is SocketException),

                OnRetry = args =>
                {
                    logger.LogWarning(
                        "[{Ip}] Could not connect. Attempt {Attempt} in {Delay}ms. Reason: {Exception}",
                        ip, args.AttemptNumber + 1, args.RetryDelay.TotalMilliseconds, args.Outcome.Exception?.Message);
                    return ValueTask.CompletedTask;
                }
            });

            // The transport only returns complete answers, so there are no failed results, only exceptions.
            builder.AddCircuitBreaker(CreateBreaker<byte[]>(ip, commSettings, logger, isFailure: _ => false));
        });
    }

    /// <summary>
    /// Stops all traffic to a controller after too many failures. Anything but a complete, successful response
    /// counts. A shutdown looks like a timeout, but counting it is harmless because the process is ending.
    /// </summary>
    private static CircuitBreakerStrategyOptions<T> CreateBreaker<T>(
        string ip, CommunicationOptions commSettings, ILogger logger, Func<T, bool> isFailure) => new()
    {
        FailureRatio = commSettings.PauseFailureRatio,
        SamplingDuration = GetSamplingDuration(commSettings),
        MinimumThroughput = BreakerMinimumAttempts,
        BreakDuration = TimeSpan.FromSeconds(commSettings.CircuitBreakDurationSeconds),

        ShouldHandle = args => ValueTask.FromResult(
            args.Outcome.Exception is not null ||
            args.Outcome.Result is { } result && isFailure(result)),

        OnOpened = args =>
        {
            logger.LogError(
                "[{Ip}] CIRCUIT BREAKER OPENED! Halting traffic for {BreakDuration} seconds.",
                ip, args.BreakDuration.TotalSeconds);
            return ValueTask.CompletedTask;
        },
        OnClosed = _ =>
        {
            logger.LogInformation("[{Ip}] Circuit breaker closed. Normal operation resumed.", ip);
            return ValueTask.CompletedTask;
        },
        OnHalfOpened = _ =>
        {
            logger.LogInformation("[{Ip}] Circuit breaker half-opened. Testing next request.", ip);
            return ValueTask.CompletedTask;
        }
    };

    /// <summary>
    /// Doubles the configured request delay for each retry, plus up to 25% so that controllers are not retried in step.
    /// Never returns less than the configured delay. A controller may ask for a longer wait, but not a shorter one.
    /// </summary>
    /// <param name="settings">The communication settings.</param>
    /// <param name="attemptNumber">0 for the first retry.</param>
    /// <param name="jitter">A random number from 0 to 1.</param>
    /// <param name="retryAfter">The Retry-After header of the failed response, if any.</param>
    internal static TimeSpan GetRetryDelay(
        CommunicationOptions settings,
        int attemptNumber,
        double jitter,
        RetryConditionHeaderValue? retryAfter = null)
    {
        var backoff = settings.RequestDelaySeconds * Math.Pow(2, attemptNumber) * (1 + 0.25 * jitter);
        var requested = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.Zero;

        return TimeSpan.FromSeconds(Math.Min(
            Math.Max(backoff, requested.TotalSeconds),
            TimeSpan.FromDays(1).TotalSeconds)); // Keeps the value within what timers support.
    }

    /// <summary>
    /// The breaker can only open if enough attempts fit in its window. A controller that never answers uses the
    /// full timeout every time, so long timeouts need a longer window than the usual 5 minutes.
    /// </summary>
    internal static TimeSpan GetSamplingDuration(CommunicationOptions settings)
    {
        const double pauseBetweenPollingCycles = 5;
        const double margin = 1.2;

        var secondsPerAttempt =
            (double)settings.RequestTimeoutSeconds + settings.RequestDelaySeconds + pauseBetweenPollingCycles;

        return TimeSpan.FromSeconds(Math.Clamp(
            secondsPerAttempt * BreakerMinimumAttempts * margin,
            min: TimeSpan.FromMinutes(5).TotalSeconds,
            max: TimeSpan.FromDays(1).TotalSeconds)); // The longest window that Polly allows.
    }
}