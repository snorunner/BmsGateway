using System.Diagnostics.Metrics;
using System.Collections.Concurrent;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;

namespace BmsGateway.App;

public sealed class MetricsTracker : IRequestFailureSink, IDisposable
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

    // Inside MetricsTracker.cs, update RecordMeasurement to maintain state:
    private readonly ConcurrentDictionary<string, EndpointHealthSummary> _endpointHealth = new();

    private void RecordMeasurement<T>(string instrumentName, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags) where T : struct
    {
        string ip = "unknown";
        string exceptionType = string.Empty;
        bool isHandledFailure = false;

        foreach (var tag in tags)
        {
            if (tag.Key == "pipeline.name")
                ip = tag.Value?.ToString()?.Split('-')[0] ?? "unknown"; // Extracts "127.0.0.1" from "127.0.0.1-Pipeline"

            if (tag.Key == "exception.type" && tag.Value != null)
                exceptionType = tag.Value.ToString()!;

            if (tag.Key == "attempt.handled" && tag.Value is bool handled)
                isHandledFailure = handled;
        }

        var summary = _endpointHealth.GetOrAdd(ip, _ => new EndpointHealthSummary());

        if (isHandledFailure || !string.IsNullOrEmpty(exceptionType))
        {
            summary.ConsecutiveFailures++;
            summary.LastFailure = DateTime.UtcNow;
            summary.LastException = exceptionType;
            summary.Status = "DegradedOrOpen";
        }
        else
        {
            summary.ConsecutiveFailures = 0;
            summary.LastSuccess = DateTime.UtcNow;
            summary.Status = "Healthy";
        }
    }

    public void RequestFailed(string ip, string command, string reason)
    {
        var summary = _endpointHealth.GetOrAdd(ip, _ => new EndpointHealthSummary());

        summary.LastFailure = DateTime.UtcNow;
        summary.LastFailureReason = $"{command}: {reason}";
    }

    public EndpointHealthSummary GetHealthForIp(string ip) =>
        _endpointHealth.TryGetValue(ip, out var summary) ? summary : new EndpointHealthSummary();


    public object? GetLatestMetric(string instrumentName)
    {
        return _capturedMetrics.TryGetValue(instrumentName, out var metric) ? metric : null;
    }

    public void Dispose() => _listener.Dispose();
}

public class EndpointHealthSummary
{
    public DateTime? LastSuccess { get; set; }
    public DateTime? LastFailure { get; set; }
    public int ConsecutiveFailures { get; set; }
    public string Status { get; set; } = "Unknown";
    public string LastException { get; set; } = string.Empty;

    /// <summary>The last request that failed, and why. Like the time, it stays after a success.</summary>
    public string LastFailureReason { get; set; } = string.Empty;
}