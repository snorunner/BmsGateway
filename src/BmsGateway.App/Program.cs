using BmsGateway.App;
using BmsGateway.App.Extensions;
using BmsGateway.App.Factories;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Telemetry;

// builder
var builder = Host.CreateApplicationBuilder(args);

builder.AddSettings();
builder.AddAppLogging();
builder.AddTransports();
builder.AddAppOpenTelemetry();
builder.Services.AddHttpClient();

builder.Services.AddCloudServices();
builder.Services.AddAppDatabase("Data/database.db");

builder.Services.AddSingleton<DbReader>();
builder.Services.AddSingleton<BmsHandlerFactory>();

builder.Services.AddHostedService<BmsSupervisor>();
builder.Services.AddHostedService<TelemetryWorker>();
builder.Services.AddHostedService<MaximumLifetimeWorker>();

builder.Services.Configure<HostOptions>(options =>
{
    options.BackgroundServiceExceptionBehavior =
        BackgroundServiceExceptionBehavior.StopHost;
});

// Host
var host = builder.Build();

try
{
    ErrorDumpUtility.RemoveError();
    host.Services.EnsureAppDatabaseCreated();
    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    string errorKey = ex.Message switch
    {
        var msg when msg.Contains("certificate", StringComparison.OrdinalIgnoreCase)
            => "E004 - Exception for unavailability of valid certificate",
        var msg when msg.Contains("appsettings", StringComparison.OrdinalIgnoreCase)
            => "E001 - Appsettings missing",
        var msg when msg.Contains("IoTHub", StringComparison.OrdinalIgnoreCase)
            => "E005 - Unable to connect to IoTHub from the start",
        _ => "E003 - Unavailability of driver components"
    };

    try
    {
        ErrorDumpUtility.DumpErrorContext(errorKey);
    }
    catch (Exception dumpEx)
    {
        Console.WriteLine($"Failed to write error dump: {dumpEx.Message}");
    }
    return 0;
}