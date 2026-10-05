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

builder.Services.AddCloudServices();
builder.Services.AddAppDatabase("Data/database.db");

builder.Services.AddSingleton<DbReader>();
builder.Services.AddSingleton<BmsHandlerFactory>();

// builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<BmsSupervisor>();
builder.Services.AddHostedService<TelemetryWorker>();
builder.Services.AddHostedService<MaximumLifetimeWorker>();

// Host
var host = builder.Build();

host.Services.EnsureAppDatabaseCreated();

await host.RunAsync();