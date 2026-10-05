using BmsGateway.App.Options;
using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Options;
using BmsGateway.Transport.Handlers;
using BmsGateway.Transport.Clients;

namespace BmsGateway.App.Workers;

public sealed class BmsSupervisor : BackgroundService
{
    private readonly CommunicationOptions _communicationOptions;
    private readonly BmsOptions _bmsOptions;
    private readonly IHttpClientFactory _clientFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DbReader _dbReader;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BmsSupervisor> _logger;

    public BmsSupervisor(
        IOptions<CommunicationOptions> communicationOptions,
        IOptions<BmsOptions> bmsOptions,
        IHttpClientFactory clientFactory,
        ILoggerFactory loggerFactory,
        DbReader dbReader,
        IServiceScopeFactory scopeFactory)
    {
        _communicationOptions = communicationOptions.Value;
        _bmsOptions = bmsOptions.Value;
        _clientFactory = clientFactory;
        _loggerFactory = loggerFactory;
        _dbReader = dbReader;
        _scopeFactory = scopeFactory;
        _logger = _loggerFactory.CreateLogger<BmsSupervisor>();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var handlers = new List<BmsHandler>();

        _logger.LogInformation("{Count} entries are configured", _bmsOptions.Entries.Count);

        foreach (var entry in _bmsOptions.Entries)
        {
            // TODO: create factory
            handlers.Add(
                new BmsHandler(
                    deviceIp: entry.Ip,
                    deviceType: entry.BmsType.ToString(),
                    bmsClient: new E2DeviceClient(
                            transport: new HttpTransport(
                                clientFactory: _clientFactory,
                                httpClientName: entry.Ip,
                                requestDelay: _communicationOptions.RequestDelaySeconds,
                                breakDelay: _communicationOptions.CircuitBreakDurationSeconds,
                                logger: _loggerFactory.CreateLogger<HttpTransport>()),
                                deviceIp: entry.Ip,
                                dbReader: _dbReader),
                    scopeFactory: _scopeFactory,
                    logger: _loggerFactory.CreateLogger<BmsHandler>()
                    )
            );
        }
        _logger.LogInformation("Created {Count} handlers.", handlers.Count);

        // TODO: add health telemetry
    }
}
