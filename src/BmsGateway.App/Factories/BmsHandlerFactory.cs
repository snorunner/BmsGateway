using BmsGateway.App.Options;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Handlers;
using Microsoft.Extensions.Options;
namespace BmsGateway.App.Factories;

public sealed class BmsHandlerFactory
{
    private readonly BmsOptions _bmsOptions;
    private readonly IServiceProvider _services;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BmsHandlerFactory> _logger;

    /// <param name="bmsOptions">The controllers.</param>
    /// <param name="services">Provides the client of each controller, registered with its IP as the key.</param>
    /// <param name="loggerFactory">Creates the logger of each handler.</param>
    /// <param name="scopeFactory">Gives the handlers access to the database.</param>
    public BmsHandlerFactory(
        IOptions<BmsOptions> bmsOptions,
        IServiceProvider services,
        ILoggerFactory loggerFactory,
        IServiceScopeFactory scopeFactory)
    {
        _bmsOptions = bmsOptions.Value;
        _services = services;
        _loggerFactory = loggerFactory;
        _scopeFactory = scopeFactory;
        _logger = _loggerFactory.CreateLogger<BmsHandlerFactory>();
    }

    public List<BmsHandler> CreateHandlers()
    {
        var handlers = new List<BmsHandler>();

        foreach (var entry in _bmsOptions.Entries.DistinctBy(e => e.Ip))
        {
            handlers.Add(
                new BmsHandler(
                    deviceIp: entry.Ip,
                    deviceType: entry.BmsType.ToString(),
                    bmsClient: _services.GetRequiredKeyedService<IBmsClient>(entry.Ip),
                    scopeFactory: _scopeFactory,
                    logger: _loggerFactory.CreateLogger<BmsHandler>()
                    )
            );
        }
        _logger.LogInformation("Created {Count} handlers", handlers.Count);
        return handlers;
    }
}
