using BmsGateway.App.Options;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Recording;
using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BmsGateway.App.Extensions;

/// <summary>What changes when raw responses are captured or replayed.</summary>
public static class RecordingExtensions
{
    private const string ReplayDatabaseName = "replay.db";

    public static string GetCapturesPath(string dataFolder) => Path.Combine(dataFolder, "Raw", "captures.db");

    internal static RecordingOptions GetRecordingOptions(this IHostApplicationBuilder builder) =>
        builder.Configuration.GetSection(RecordingOptions.SectionName).Get<RecordingOptions>() ?? new RecordingOptions();

    /// <summary>
    /// Registers the telemetry database, the captures if they are used, and the upload to Azure. A replay has its
    /// own database and no upload, because old values would otherwise be sent as if they were current.
    /// </summary>
    public static void AddTelemetry(this IHostApplicationBuilder builder, string dataFolder)
    {
        var recording = builder.GetRecordingOptions();

        if (recording.Capture || recording.Replay)
            builder.Services.AddRecordingStore(GetCapturesPath(dataFolder), recording.MaxResponsesPerCommand);

        if (recording.Replay)
        {
            builder.Services.AddAppDatabase(Path.Combine(dataFolder, "Raw", ReplayDatabaseName));
        }
        else
        {
            builder.Services.AddAppDatabase(Path.Combine(dataFolder, "database.db"));
            builder.Services.AddHostedService<TelemetryWorker>();
        }
    }

    internal static void AddRecordingStore(this IServiceCollection services, string path, int maxResponsesPerCommand)
    {
        services.AddDbContextFactory<RecordingDbContext>(options => options.UseSqlite($"Data Source={path}"));
        services.AddSingleton(sp => new RecordingStore(
            sp.GetRequiredService<IDbContextFactory<RecordingDbContext>>(), maxResponsesPerCommand));
    }

    /// <summary>Creates the databases that do not exist yet. A replay always starts with an empty one.</summary>
    /// <exception cref="InvalidOperationException">There is nothing to replay.</exception>
    public static void PrepareDatabases(this IServiceProvider services, string dataFolder)
    {
        var recording = services.GetRequiredService<IOptions<RecordingOptions>>().Value;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("BmsGateway.Recording");
        var capturesPath = GetCapturesPath(dataFolder);

        if (recording is { Replay: true, Capture: false } && !File.Exists(capturesPath))
        {
            var message = $"There is nothing to replay: {Path.GetFullPath(capturesPath)} does not exist.";
            logger.LogCritical("{Message}", message);
            throw new InvalidOperationException(message);
        }

        DeleteReplayDatabase(services);
        services.EnsureAppDatabaseCreated();

        if (!recording.Capture && !recording.Replay)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(capturesPath)!);
        services.GetRequiredService<RecordingStore>().EnsureCreated();

        if (recording.Replay)
        {
            logger.LogWarning(
                "Replaying saved responses. Nothing is sent to Azure. Commands without a saved response are {Action}.",
                recording.Capture ? "sent to the controller" : "not sent");
        }
        else
        {
            logger.LogInformation("Saving raw responses to {Path}", capturesPath);
        }
    }

    // Goes by the file that is really in use, so that this can never delete the live database.
    private static void DeleteReplayDatabase(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;

        if (Path.GetFileName(database.GetDbConnection().DataSource) == ReplayDatabaseName)
            database.EnsureDeleted();
    }

    /// <summary>
    /// Adds capture and replay to the connection of a controller. Without capture, a replay does not create the
    /// connection at all, so it cannot reach the controller.
    /// </summary>
    internal static ITransport<TRequest, TResponse> CreateRecorded<TRequest, TResponse>(
        this IServiceProvider services,
        BmsRecord entry,
        RecordingOptions recording,
        IExchangeFormat<TRequest, TResponse> format,
        Func<ITransport<TRequest, TResponse>> createLive)
    {
        if (!recording.Capture && !recording.Replay)
            return createLive();

        return new RecordingTransport<TRequest, TResponse>(
            live: recording.Capture ? createLive() : null,
            replay: recording.Replay,
            format: format,
            store: services.GetRequiredService<RecordingStore>(),
            deviceType: entry.BmsType.ToString(),
            ip: entry.Ip,
            logger: services.GetRequiredService<ILoggerFactory>().CreateLogger("BmsGateway.Recording"));
    }
}
