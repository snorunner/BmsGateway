// using Microsoft.Extensions.Options;
// using BmsGateway.App.Options;

// namespace BmsGateway.App.Workers;

// public sealed class MaximumLifetimeWorker(
//     IHostApplicationLifetime hostLifetime,
//     IOptions<RuntimeOptions> options,
//     ILogger<MaximumLifetimeWorker> logger) : BackgroundService
// {
//     private readonly IHostApplicationLifetime _hostLifetime = hostLifetime;
//     private readonly RuntimeOptions _options = options.Value;
//     private readonly ILogger<MaximumLifetimeWorker> _logger = logger;

//     protected override async Task ExecuteAsync(CancellationToken stoppingToken)
//     {
//         bool useMaxRuntime = _options.UseMaximumRuntime;
//         int maxRuntimeHours = _options.MaxRuntimeHours;

//         if (useMaxRuntime && maxRuntimeHours > 0)
//         {
//             _logger.LogWarning(
//             "Maximum runtime safety net enabled. Program is scheduled to shutdown gracefully in {Hours} hours.",
//             maxRuntimeHours);

//             try
//             {
//                 await Task.Delay(TimeSpan.FromHours(maxRuntimeHours), stoppingToken);
//             }
//             catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
//             {
//                 return;
//             }

//             _logger.LogWarning(
//                 "Maximum runtime threshold of {Hours} hours reached. Triggering graceful application shutdown.",
//                 maxRuntimeHours);

//             _hostLifetime.StopApplication();
//         }
//     }
// }


using Microsoft.Extensions.Options;
using BmsGateway.App.Options;

namespace BmsGateway.App.Workers;

public sealed class MaximumLifetimeWorker(
    IHostApplicationLifetime hostLifetime,
    IOptions<RuntimeOptions> options,
    ILogger<MaximumLifetimeWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly IHostApplicationLifetime _hostLifetime = hostLifetime;
    private readonly RuntimeOptions _options = options.Value;
    private readonly ILogger<MaximumLifetimeWorker> _logger = logger;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.UseMaximumRuntime)
        {
            return;
        }

        // 1. Validate list and find the next target shutdown date/time (UTC 00:00:00.100)
        var shutdownDays = _options.NextShutdownDay ?? [];
        if (shutdownDays.Count == 0)
        {
            _logger.LogInformation("Maximum runtime is enabled, but NextShutdownDay list is empty. Skipping scheduled shutdown.");
            if (_options.MaxRuntimeHours > 0)
            {
                _logger.LogWarning("Maximum hours is enabled. Scheduled shutdown in {Hours} hours.", _options.MaxRuntimeHours);
                await Task.Delay(TimeSpan.FromHours(_options.MaxRuntimeHours), stoppingToken);
                _hostLifetime.StopApplication();
            }
            return;
        }

        // Enforce max 28 constraint dynamically just in case validation wasn't triggered
        if (shutdownDays.Any(d => d < 1 || d > 28))
        {
            _logger.LogError("NextShutdownDay contains values outside the valid range of 1 to 28.");
            return;
        }

        // var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var nowUtc = _timeProvider.GetLocalNow().LocalDateTime;
        var targetDateTime = CalculateNextShutdownDateTime(nowUtc, shutdownDays);

        var delay = targetDateTime - nowUtc;
        if (delay <= TimeSpan.Zero)
        {
            _logger.LogWarning("Calculated shutdown time is in the past or invalid. Skipping shutdown.");
            return;
        }

        _logger.LogWarning(
            "Maximum runtime safety net enabled. Program is scheduled to shutdown gracefully at {TargetTime} local.",
            targetDateTime);

        try
        {
            // Use the TimeProvider-aware delay or Task.Delay with the calculated timespan
            await Task.Delay(delay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        _logger.LogWarning(
            "Maximum runtime threshold reached at {TargetTime} local. Triggering graceful application shutdown.",
            targetDateTime);

        _hostLifetime.StopApplication();
    }

    internal static DateTime CalculateNextShutdownDateTime(DateTime currentUtc, List<int> shutdownDays)
{
    var sortedDays = shutdownDays.Where(d => d >= 1 && d <= 28).Distinct().OrderBy(d => d).ToList();
    if (sortedDays.Count == 0)
    {
        throw new InvalidOperationException("No valid shutdown days between 1 and 28 provided.");
    }

    int targetYear = currentUtc.Year;
    int targetMonth = currentUtc.Month;

    // Search forward month by month for the next valid future shutdown timestamp
    for (int i = 0; i < 24; i++)
    {
        foreach (var day in sortedDays)
        {
            var candidate = new DateTime(targetYear, targetMonth, day, 0, 0, 0, 100, DateTimeKind.Local);
            if (candidate > currentUtc)
            {
                return candidate;
            }
        }

        // Move to the next month
        targetMonth++;
        if (targetMonth > 12)
        {
            targetMonth = 1;
            targetYear++;
        }
    }

    throw new InvalidOperationException("Could not find a valid future shutdown date within the search window.");
}
}