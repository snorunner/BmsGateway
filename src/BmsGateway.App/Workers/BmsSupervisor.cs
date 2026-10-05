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

        try
        {
            // This yields control and waits indefinitely using 0 CPU cycles 
            // until the host triggers shutdown (Ctrl+C).
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Shutting down handlers...");
            // Expected on shutdown; safely swallows the exception.
        }
        finally
        {
            // Clean up all handlers immediately upon cancellation
            foreach (var handler in handlers)
            {
                handler.Stop();
            }
        }
    }
}