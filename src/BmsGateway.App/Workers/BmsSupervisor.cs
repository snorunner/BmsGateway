using BmsGateway.App.Factories;

namespace BmsGateway.App.Workers;

public sealed class BmsSupervisor(
    ILogger<BmsSupervisor> logger,
    BmsHandlerFactory handlerFactory) : BackgroundService
{
    private readonly ILogger<BmsSupervisor> _logger = logger;
    private readonly BmsHandlerFactory _handlerFactory = handlerFactory;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var handlers = _handlerFactory.CreateHandlers();

        // TODO: add health telemetry
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMinutes(5));
            _logger.LogDebug("Health telemetry debug placeholder");
        }
    }
}