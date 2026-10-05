using System.Diagnostics.Metrics;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace BmsGateway.App;

public sealed class MetricsTracker : IDisposable
{
    private readonly MeterListener _listener;
    private readonly ILogger<MetricsTracker> _logger;
    private readonly ConcurrentDictionary<string, object?> _capturedMetrics = new();

    public MetricsTracker(ILogger<MetricsTracker> logger)
    {
        _logger = logger;
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                // Listen to metrics coming from Polly
                if (instrument.Meter.Name == "Polly" || instrument.Meter.Name.Contains("Polly", StringComparison.OrdinalIgnoreCase))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };

        // Capture integer/long measurements (counters, totals, etc.)
        _listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) => RecordMeasurement(instrument.Name, measurement, tags));

        // Capture floating-point/double measurements (durations, ratios, etc.)
        _listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) => RecordMeasurement(instrument.Name, measurement, tags));

        _listener.Start();
    }

    private void RecordMeasurement<T>(string instrumentName, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags) where T : struct
    {
        var tagDict = new Dictionary<string, object?>();
        foreach (var tag in tags)
        {
            tagDict[tag.Key] = tag.Value;
        }

        _logger.LogInformation(
            "🫀 [MetricsTracker] Metric -> Name: {Name} | Value: {Value} ({Type}) | Tags: {Tags}",
            instrumentName,
            value,
            typeof(T).Name,
            string.Join(", ", tagDict.Select(kv => $"{kv.Key} = {kv.Value}"))
        );

        // Store in-memory for your background service to inspect later
        _capturedMetrics[instrumentName] = new { Value = value, Tags = tagDict, Timestamp = DateTime.UtcNow };
    }

    public object? GetLatestMetric(string instrumentName)
    {
        return _capturedMetrics.TryGetValue(instrumentName, out var metric) ? metric : null;
    }

    public void Dispose() => _listener.Dispose();
}