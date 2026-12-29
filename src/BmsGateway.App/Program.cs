using BmsGateway.App;
using BmsGateway.App.Extensions;
using BmsGateway.App.Factories;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Telemetry;

const string dataFolder = "Data";

if (args is [CapturesCommand.Name, .. var searchOptions])
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    return await CapturesCommand.RunAsync(searchOptions, dataFolder, Console.Out, Console.Error);
}

// Settings can be given as arguments, but a mistyped command must not start polling.
if (args.Length > 0 && !args[0].StartsWith('-') && !args[0].StartsWith('/') && !args[0].Contains('='))
{
    Console.Error.WriteLine($"Unknown command: {args[0]}");
    return 1;
}

// builder
var builder = Host.CreateApplicationBuilder(args);

builder.AddSettings();
builder.AddAppLogging();
builder.AddTransports();
builder.AddAppOpenTelemetry();
builder.Services.AddHttpClient();

builder.Services.AddCloudServices();
builder.AddTelemetry(dataFolder);

builder.Services.AddSingleton<DbReader>();
builder.Services.AddSingleton<BmsHandlerFactory>();

builder.Services.AddHostedService<BmsSupervisor>();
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
    host.Services.PrepareDatabases(dataFolder);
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