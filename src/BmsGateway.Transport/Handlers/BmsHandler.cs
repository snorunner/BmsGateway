using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using EFCore.BulkExtensions;

namespace BmsGateway.Transport.Handlers;

public sealed class BmsHandler
{
    private readonly IBmsClient _bmsClient;
    private readonly Channel<ClientCommand> _cmdQueue = Channel.CreateUnbounded<ClientCommand>(new UnboundedChannelOptions
    {
        SingleReader = true
    });

    private int _queuedCount = 0;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BmsHandler> _logger;
    private readonly CancellationTokenSource _cts = new();

    public Task LoopTask { get; }
    public string DeviceIp { get; }
    public string DeviceType { get; }

    public BmsHandler(
        string deviceIp,
        string deviceType,
        IBmsClient bmsClient,
        IServiceScopeFactory scopeFactory,
        ILogger<BmsHandler> logger
    )
    {
        DeviceIp = deviceIp ?? throw new ArgumentNullException(nameof(deviceIp));
        DeviceType = deviceType ?? throw new ArgumentNullException(nameof(deviceType));
        _bmsClient = bmsClient ?? throw new ArgumentNullException(nameof(bmsClient));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        LoopTask = Task.WhenAll(
            RunConsumerAsync(_cts.Token),
            RunPollerProducerAsync(_cts.Token)
        );
    }

    /// <summary>
    /// Consumer loop: processes commands sequentially from the channel.
    /// </summary>
   private async Task RunConsumerAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var cmd in _cmdQueue.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    // Check before each item
                    cancellationToken.ThrowIfCancellationRequested();
                    await ExecutePollStepAsync(cmd, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Unhandled exception while processing command {Step} for IP {IP}.", cmd.Name, DeviceIp);
                }
                finally
                {
                    Interlocked.Decrement(ref _queuedCount);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during shutdown
        }
    }

    /// <summary>
    /// Producer loop: generates polling sequence commands only if the queue is empty.
    /// </summary>
    private async Task RunPollerProducerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (Volatile.Read(ref _queuedCount) == 0)
                {
                    await foreach (var cmd in _bmsClient.GetPollingSequenceAsync(cancellationToken))
                    {
                        if (cancellationToken.IsCancellationRequested) break;

                        Interlocked.Increment(ref _queuedCount);
                        if (!_cmdQueue.Writer.TryWrite(cmd))
                        {
                            Interlocked.Decrement(ref _queuedCount);
                        }
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break; // Instantly drop out of the loop on Ctrl+C
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Error occurred in polling sequence producer for IP {IP}.", DeviceIp);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Allows external components or user inputs to safely queue custom/manual commands.
    /// </summary>
    public bool TryEnqueueCommand(ClientCommand command)
    {
        Interlocked.Increment(ref _queuedCount);
        if (_cmdQueue.Writer.TryWrite(command))
        {
            return true;
        }

        Interlocked.Decrement(ref _queuedCount);
        return false;
    }

    private async Task ExecutePollStepAsync(ClientCommand cmd, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Executing poll step {Step} for IP {IP}.", cmd.Name, DeviceIp);

        JsonNode? json;
        try
        {
            json = await cmd.Action(cancellationToken);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "An error occurred while executing step {Step} for IP {IP}.", cmd.Name, DeviceIp);
            return;
        }

        if (json is null)
        {
            _logger.LogWarning("Poll step {Step} for IP {IP} returned null.", cmd.Name, DeviceIp);
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (json["data"] is not JsonArray dataArray)
            return;

        var incomingItems = new List<TelemetryRecord>();
        foreach (var item in dataArray)
        {
            var obj = item!.AsObject();
            var deviceKey = obj["device_key"]?.ToString() ?? "?";
            var dataObj = obj["data"]!.AsObject();

            foreach (var kvp in dataObj)
            {
                incomingItems.Add(new TelemetryRecord
                {
                    Ip = DeviceIp,
                    DeviceKey = $"{DeviceType}:{deviceKey}",
                    DataKey = kvp.Key,
                    DataValue = kvp.Value?.ToString() ?? "?",
                    Timestamp = DateTime.UtcNow,
                    Source = cmd.Name
                });
            }
        }

        if (incomingItems.Count > 0)
        {
            await db.BulkInsertOrUpdateAsync(incomingItems, cancellationToken: cancellationToken);
        }
        else
        {
            _logger.LogWarning("There was no data to insert for step {Step} for IP {IP}.", cmd.Name, DeviceIp);
        }
    }

    public void Stop()
    {
        _cts.Cancel();
        _cmdQueue.Writer.TryComplete();
    }
}