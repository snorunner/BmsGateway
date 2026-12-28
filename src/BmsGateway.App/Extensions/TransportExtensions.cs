using BmsGateway.App.Options;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using System.Net;

namespace BmsGateway.App.Extensions;

public static class TransportExtensions
{
    // Attempts within the sampling window before the breaker judges a controller.
    internal const int BreakerMinimumAttempts = 10;

    public static void AddTransports(this IHostApplicationBuilder builder)
    {
        var commSettings = builder.Configuration
            .GetSection(CommunicationOptions.SectionName)
            .Get<CommunicationOptions>() ?? new CommunicationOptions();

        AddVendorTransports(builder, commSettings);
    }

    private static void AddVendorTransports(IHostApplicationBuilder builder, CommunicationOptions commSettings)
    {
        var endpoints = builder.Configuration
            .GetSection(BmsOptions.SectionName)
            .Get<BmsOptions>()?
            .Entries
            ?? [];

        HashSet<string> seen = [];

        foreach (var ep in endpoints)
        {
            if (seen.Contains(ep.Ip))
            {
                continue;
            }
            else
            {
                seen.Add(ep.Ip);
            }

            string uriString = ep.BmsType switch
            {
                BmsType.Danfoss => $"http://{ep.Ip}/http/xml.cgi",
                BmsType.EmersonE2 => $"http://{ep.Ip}:14106/JSON-RPC",
                BmsType.EmersonE3 => $"http://{ep.Ip}/cgi-bin/mgw.cgi",
                BmsType.Mock => "https://httpbin.org/",
                _ => throw new NotSupportedException($"Unsupported BMS type: {ep.BmsType}")
            };

            var httpClient = builder.Services.AddHttpClient(ep.Ip, client =>
            {
                client.BaseAddress = new Uri(uriString);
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
                var logger = loggerFactory.CreateLogger($"BmsGateway.Resilience.{ep.Ip}");

                builder.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = commSettings.RequestRetryCount,
                    Delay = TimeSpan.FromSeconds(commSettings.RequestDelaySeconds),
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,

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
                            ep.Ip, args.AttemptNumber + 1, args.RetryDelay.TotalMilliseconds, args.Outcome.Exception?.Message ?? "Non-success status code");
                        return ValueTask.CompletedTask;
                    }
                });

                builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = commSettings.PauseFailureRatio,
                    SamplingDuration = GetSamplingDuration(commSettings),
                    MinimumThroughput = BreakerMinimumAttempts,
                    BreakDuration = TimeSpan.FromSeconds(commSettings.CircuitBreakDurationSeconds),

                    // Anything but a complete, successful response counts. Overloaded controllers usually stop
                    // answering, which arrives here as a cancellation caused by HttpClient.Timeout. A shutdown
                    // looks the same, but counting it is harmless because the process is ending.
                    ShouldHandle = args => ValueTask.FromResult(
                        args.Outcome.Exception is not null ||
                        args.Outcome.Result is { StatusCode: >= HttpStatusCode.BadRequest }),

                    OnOpened = args =>
                    {
                        logger.LogError(
                            "[{Ip}] CIRCUIT BREAKER OPENED! Halting traffic for {BreakDuration} seconds.",
                            ep.Ip, args.BreakDuration.TotalSeconds);
                        return ValueTask.CompletedTask;
                    },
                    OnClosed = _ =>
                    {
                        logger.LogInformation("[{Ip}] Circuit breaker closed. Normal operation resumed.", ep.Ip);
                        return ValueTask.CompletedTask;
                    },
                    OnHalfOpened = _ =>
                    {
                        logger.LogInformation("[{Ip}] Circuit breaker half-opened. Testing next request.", ep.Ip);
                        return ValueTask.CompletedTask;
                    }
                });
            });

            // Added last, so it runs inside the breaker.
            httpClient.AddHttpMessageHandler(() => new ResponseBufferingHandler());
        }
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