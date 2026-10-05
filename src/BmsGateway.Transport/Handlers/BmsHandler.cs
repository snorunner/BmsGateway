using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static System.Runtime.InteropServices.JavaScript.JSType;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using EFCore.BulkExtensions;

namespace BmsGateway.Transport.Handlers;

public sealed class BmsHandler
{
    private readonly IBmsClient _bmsClient;
    private readonly Channel<HandlerCommand> _cmdQueue = Channel.CreateUnbounded<HandlerCommand>();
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
        _bmsClient = bmsClient;
        _scopeFactory = scopeFactory;
        _logger = logger;

        LoopTask = Task.Run(() => RunAsync(_cts.Token));
        DeviceIp = deviceIp;
        DeviceType = deviceType;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await foreach (var cmd in _bmsClient.GetPollingSequenceAsync(cancellationToken))
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    await ExecutePollStepAsync(cmd, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "An unexpected error occured while polling.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task ExecutePollStepAsync(ClientCommand cmd, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Executing poll step {Step}", cmd.Name);

        JsonNode? json = null;
        try
        {
            json = await cmd.Action(cancellationToken);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "An error occurred while executing a step {Step}.", cmd.Name);
            return;
        }

        if (json is null)
        {
            _logger.LogWarning("Poll step {Step} returned null.");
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
            _logger.LogWarning("There was no data to insert for step {Step}", cmd.Name);
        }
    }

    public void Stop()
    {
        _cts.Cancel();
    }
}
