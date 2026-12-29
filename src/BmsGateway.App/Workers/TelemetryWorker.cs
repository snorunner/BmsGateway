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

    // Devices in the messages that failed and get one more try.
    private readonly HashSet<(string? Ip, string? DeviceKey)> _failedOnce = [];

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

                bool isFullFrame = _timeProvider.GetUtcNow().UtcDateTime - _lastFullFrameTime >= TimeSpan.FromMinutes(60);

                // Before a full frame, so that it does not contain expired data
                if (isFullFrame || !_hasCleanedDb)
                {
                    await CleanDbAsync(stoppingToken);
                }

                if (isFullFrame)
                {
                    // Everything is now unsent, so what does not arrive stays in the deltas that follow.
                    _logger.LogInformation("Sending full frame of telemetry data.");
                    await _dbReader.ForgetSentAsync(stoppingToken);
                    _lastFullFrameTime = _timeProvider.GetUtcNow().UtcDateTime;
                }
                else
                {
                    _logger.LogInformation("Sending delta frame of telemetry data.");
                }

                var frame = await _dbReader.GetDeltaAsync(stoppingToken);

                if (frame.Items.Count == 0)
                    _logger.LogInformation("No changes detected in delta. Health telemetry only will be sent.");

                JsonArray dataToSend = [.. frame.Items.Select(item => item.DeepClone())];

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

                var result = await _iotDevice.SendAsync(dataToSend, stoppingToken);
                var dropped = DropFailedTwice(result);

                await _dbReader.MarkAsSentAsync(frame, result.Done.Concat(dropped), stoppingToken);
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

    /// <summary>
    /// Returns the items to give up. A failed message gets one more try in the next frame, so that it cannot hold up
    /// the rest. Some data loss is acceptable: the values are sent again when they change and with the next full frame.
    /// </summary>
    private List<JsonObject> DropFailedTwice(SendResult result)
    {
        var dropped = result.Failed.Where(item => _failedOnce.Contains(DeviceOf(item))).ToList();

        _failedOnce.ExceptWith(result.Done.Select(DeviceOf));
        _failedOnce.UnionWith(result.Failed.Select(DeviceOf));
        _failedOnce.ExceptWith(dropped.Select(DeviceOf));

        if (dropped.Count > 0)
            _logger.LogWarning("Dropped the values of {Count} devices, because sending them failed twice.", dropped.Count);

        return dropped;
    }

    private static (string? Ip, string? DeviceKey) DeviceOf(JsonObject item) =>
        ((string?)item["Ip"], (string?)item["DeviceKey"]);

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