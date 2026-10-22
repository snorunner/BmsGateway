using Serilog;
using BmsGateway.App.Options;

namespace BmsGateway.App.Extensions;

public static class LoggingExtensions
{
    public static void AddAppLogging(this IHostApplicationBuilder builder)
    {
        var loggingOptions = builder.Configuration
            .GetSection(LoggingOptions.SectionName)
            .Get<LoggingOptions>()
            ?? throw new InvalidOperationException("Logging configuration is missing.");

        builder.Logging.ClearProviders();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(
                Enum.TryParse<Serilog.Events.LogEventLevel>(
                    loggingOptions.MinimumLevel,
                    true,
                    out var parsed
                )
                ? parsed
                : Serilog.Events.LogEventLevel.Information
            )

            .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Error)

            .Enrich.FromLogContext()
            .WriteTo.Console(
                outputTemplate: "{Timestamp:yyy-MM-dd HH:mm:ss.fff zzz} " +
                    "[{Level:u3}] [{SourceContext}] " +
                    "{Message:lj}{NewLine}{Exception}"
            )
            .WriteTo.File(
                path: loggingOptions.FilePath,
                outputTemplate: "{Timestamp:yyy-MM-dd HH:mm:ss.fff zzz} " +
                    "[{Level:u3}] [{SourceContext}] " +
                    "{Message:lj}{NewLine}{Exception}",
                fileSizeLimitBytes: loggingOptions.FileSizeLimitBytes,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: loggingOptions.RetainedFileCountLimit)
            .CreateLogger();

        builder.Logging.AddSerilog(Log.Logger);

        String version = AppInfo.GetAppVersion();

        Log.Information("Starting version {Version}", version);
    }
}