using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;

namespace BmsGateway.App.Extensions;

public static class MetricsExtensions
{
    public static IHostApplicationBuilder AddAppOpenTelemetry(this IHostApplicationBuilder builder)
    {
        _ = builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                // 1. Listen to HttpClient metrics
                metrics.AddMeter("Polly");

                // 2. Add console exporter with customized export interval
                _ = metrics.AddConsoleExporter(static (_, metricReaderOptions) => metricReaderOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5000);
            });

        return builder;
    }
}