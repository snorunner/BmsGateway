using System.Text.Json;
using System.Text.Json.Nodes;
using BmsGateway.App.Options;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Storage.Telemetry;
using Microsoft.Azure.Amqp.Framing;
using Microsoft.Extensions.Options;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace BmsGateway.App.Workers;

public sealed class TelemetryWorker(
    ICloudEdgeDevice iotDevice,
    DbReader dbReader,
    ILogger<TelemetryWorker> logger,
    MetricsTracker metricsTracker,
    IOptions<BmsOptions> bmsOptions) : BackgroundService
{
    private readonly ICloudEdgeDevice _iotDevice = iotDevice;
    private readonly DbReader _dbReader = dbReader;
    private readonly ILogger<TelemetryWorker> _logger = logger;

    private DateTime _lastFullFrameTime = DateTime.UtcNow;
    private DateTime _lastDbCleanTime = DateTime.UtcNow;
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
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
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
                await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);

                _logger.LogInformation("Evaluating telemetry for sync...");

                JsonArray dataToSend;
                bool isFullFrame = false;

                // Check if it's time for a full frame sync
                if (DateTime.UtcNow - _lastFullFrameTime >= TimeSpan.FromMinutes(60))
                {
                    _logger.LogInformation("Sending full frame of telemetry data.");
                    dataToSend = await _dbReader.GetHotRowsAsJsonAsync(stoppingToken);
                    isFullFrame = true;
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
                    _lastFullFrameTime = DateTime.UtcNow;
                }

                // Periodic database cleanup - Disabled for now
                if (DateTime.UtcNow - _lastDbCleanTime >= TimeSpan.FromDays(3))
                {
                    _logger.LogInformation("Skipping scheduled database cleanup.");
                    // await _dbReader.CleanDbAsync(stoppingToken);
                    _lastDbCleanTime = DateTime.UtcNow;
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
}