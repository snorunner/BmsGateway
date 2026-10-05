using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;

namespace BmsGateway.App.Extensions;

public static class MetricsExtensions
{
    public static IHostApplicationBuilder AddAppOpenTelemetry(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                // 1. Listen to Polly metrics
                metrics.AddMeter("Polly");

                // // 2. Optional: Keep console exporter if you want text output too
                // metrics.AddConsoleExporter(static (_, metricReaderOptions) =>
                //     metricReaderOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 30_000);
            });

        // Register your in-memory MetricsTracker as a singleton service
        builder.Services.AddSingleton<MetricsTracker>();

        return builder;
    }
}