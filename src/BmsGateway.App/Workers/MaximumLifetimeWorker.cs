using Microsoft.Extensions.Options;
using BmsGateway.App.Options;

namespace BmsGateway.App.Workers;

public sealed class MaximumLifetimeWorker(
    IHostApplicationLifetime hostLifetime,
    IOptions<RuntimeOptions> options,
    ILogger<MaximumLifetimeWorker> logger) : BackgroundService
{
    private readonly IHostApplicationLifetime _hostLifetime = hostLifetime;
    private readonly RuntimeOptions _options = options.Value;
    private readonly ILogger<MaximumLifetimeWorker> _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool useMaxRuntime = _options.UseMaximumRuntime;
        int maxRuntimeHours = _options.MaxRuntimeHours;

        if (!useMaxRuntime || maxRuntimeHours <= 0)
        {
            return;
        }

        _logger.LogWarning(
            "Maximum runtime safety net enabled. Program is scheduled to shutdown gracefully in {Hours} hours.",
            maxRuntimeHours);

        try
        {
            await Task.Delay(TimeSpan.FromHours(maxRuntimeHours), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        _logger.LogWarning(
            "Maximum runtime threshold of {Hours} hours reached. Triggering graceful application shutdown.", 
            maxRuntimeHours);

        // Signals the generic host to stop background services and exit cleanly
        _hostLifetime.StopApplication();
    }
}