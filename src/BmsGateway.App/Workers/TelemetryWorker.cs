using System.Text.Json;
using System.Text.Json.Nodes;
using BmsGateway.App.Options;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Storage.Telemetry;
using Microsoft.Extensions.Options;

namespace BmsGateway.App.Workers;

public sealed class TelemetryWorker(
    ICloudEdgeDevice iotDevice,
    DbReader dbReader,
    ILogger<TelemetryWorker> logger,
    MetricsTracker metricsTracker,
    IOptions<BmsOptions> bmsOptions,
    TimeProvider? timeProvider = null) : BackgroundService
{
    // Longer than any pause or gap between list requests, so that only what is really gone expires.
    private static readonly TimeSpan MaxTelemetryAge = TimeSpan.FromDays(3);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ICloudEdgeDevice _iotDevice = iotDevice;
    private readonly DbReader _dbReader = dbReader;
    private readonly ILogger<TelemetryWorker> _logger = logger;

    private DateTime _lastFullFrameTime = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    private bool _hasCleanedDb;
    private string _restartTime = DateTime.UtcNow.ToString();

    private readonly MetricsTracker _metricsTracker = metricsTracker;
    private readonly BmsOptions _bmsOptions = bmsOptions.Value;
    private HashSet<string> _healthIps = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Optional initial delay to disjoint and let BMS handlers boot up and populate some data first
        try
        {
            ErrorDumpUtility.RemoveHealth();
            await Task.Delay(TimeSpan.FromSeconds(15), _timeProvider, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        foreach (var entry in _bmsOptions.Entries)
        {
            if (_healthIps.Contains(entry.Ip))
                continue;

            _healthIps.Add(entry.Ip);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(2), _timeProvider, stoppingToken);

                _logger.LogInformation("Evaluating telemetry for sync...");

                JsonArray dataToSend;
                bool isFullFrame = _timeProvider.GetUtcNow().UtcDateTime - _lastFullFrameTime >= TimeSpan.FromMinutes(60);

                // Before a full frame, so that it does not contain expired data
                if (isFullFrame || !_hasCleanedDb)
                {
                    await CleanDbAsync(stoppingToken);
                }

                if (isFullFrame)
                {
                    _logger.LogInformation("Sending full frame of telemetry data.");
                    dataToSend = await _dbReader.GetHotRowsAsJsonAsync(stoppingToken);
                }
                else
                {
                    _logger.LogInformation("Sending delta frame of telemetry data.");
                    dataToSend = await _dbReader.GetDeltaAsync(stoppingToken);

                    if (dataToSend.Count == 0)
                    {
                        _logger.LogInformation("No changes detected in delta. Health telemetry only will be sent.");
                        dataToSend = [];
                    }
                }

                // Gather dump data
                int total = _healthIps.Count;
                int down = 0;
                JsonArray downList = [];

                foreach (var ip in _healthIps)
                {
                    JsonObject healthEntry = new()
                    {
                        ["Ip"] = ip,
                        ["DeviceKey"] = "HealthTelemetry",
                        ["Data"] = JsonSerializer.SerializeToNode(_metricsTracker.GetHealthForIp(ip))
                    };

                    if (healthEntry["Data"] is JsonObject data)
                    {
                        data["Version"] = AppInfo.GetAppVersion();
                        data["RestartTime"] = _restartTime;

                        // Count dump data
                        if (data["Status"]?.GetValue<string>() != "Healthy")
                        {
                            down++;
                            downList.Add(ip);
                        }
                    }

                    dataToSend.Add(healthEntry);
                }

                if (down == total)
                {
                    // Dump information
                    int working = total - down;
                    JsonObject healthContext = new()
                    {
                        ["Working"] = working,
                        ["Configured"] = total,
                        ["Down"] = down,
                        ["DownList"] = downList
                    };
                    ErrorDumpUtility.DumpHealthContext(healthContext);
                }
                else
                {
                    ErrorDumpUtility.RemoveHealth();
                }

                await _iotDevice.SendAsync(dataToSend, stoppingToken);

                if (isFullFrame)
                {
                    await _dbReader.ReplaceSnapshotAsync(stoppingToken);
                    _lastFullFrameTime = _timeProvider.GetUtcNow().UtcDateTime;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Telemetry worker encountered an error during dispatch cycle. " +
                    "The worker will continue and retry on the next cycle.");
            }
        }
    }

    private async Task CleanDbAsync(CancellationToken stoppingToken)
    {
        try
        {
            var deleted = await _dbReader.CleanDbAsync(MaxTelemetryAge, stoppingToken);
            _hasCleanedDb = true;

            if (deleted > 0)
                _logger.LogInformation(
                    "Deleted {Count} values that were not reported for {Days} days.", deleted, MaxTelemetryAge.TotalDays);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            // Sending old data is better than sending nothing.
            _logger.LogError(ex, "Could not delete old telemetry. Trying again before the next full frame.");
        }
    }
}