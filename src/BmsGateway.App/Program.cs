using BmsGateway.App;
using BmsGateway.App.Extensions;

// builder
var builder = Host.CreateApplicationBuilder(args);

builder.AddSettings();
builder.AddAppLogging();

builder.Services.AddCloudServices();

builder.Services.AddHostedService<Worker>();

// Host
var host = builder.Build();

await host.RunAsync();