using BmsGateway.App;
using BmsGateway.App.Extensions;

var builder = Host.CreateApplicationBuilder(args);

builder.AddSettings();
builder.AddAppLogging();

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();