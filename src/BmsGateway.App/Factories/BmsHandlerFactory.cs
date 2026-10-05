using BmsGateway.App.Options;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Handlers;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Options;
namespace BmsGateway.App.Factories;

public sealed class BmsHandlerFactory
{
    private readonly CommunicationOptions _communicationOptions;
    private readonly BmsOptions _bmsOptions;
    private readonly IHttpClientFactory _clientFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DbReader _dbReader;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BmsHandlerFactory> _logger;

    public BmsHandlerFactory(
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
        _logger = _loggerFactory.CreateLogger<BmsHandlerFactory>();
    }

    public List<BmsHandler> CreateHandlers()
    {
        var handlers = new List<BmsHandler>();
        IBmsClient bmsClient;

        HashSet<string> seen = [];

        foreach (var entry in _bmsOptions.Entries)
        {
            if (seen.Contains(entry.Ip))
            {
                continue;
            }
            else
            {
                seen.Add(entry.Ip);
            }

            var transport = new HttpTransport(
                clientFactory: _clientFactory,
                httpClientName: entry.Ip,
                requestDelay: _communicationOptions.RequestDelaySeconds,
                breakDelay: _communicationOptions.CircuitBreakDurationSeconds,
                logger: _loggerFactory.CreateLogger<HttpTransport>());

            bmsClient = entry.BmsType switch
            {
                BmsType.Danfoss => new DanfossDeviceClient(
                                        transport: transport,
                                        deviceIp: entry.Ip,
                                        dbReader: _dbReader),
                BmsType.EmersonE2 => new E2DeviceClient(
                                        transport: transport,
                                        deviceIp: entry.Ip,
                                        dbReader: _dbReader),
                BmsType.EmersonE3 => new E3DeviceClient(
                                        transport: transport,
                                        deviceIp: entry.Ip,
                                        dbReader: _dbReader,
                                        transportEndpoint: $"http://{entry.Ip}/cgi-bin/mgw.cgi"
                ),
                BmsType.VeederRoot => throw new NotImplementedException($"Bms type {entry.BmsType} is not supported."),
                BmsType.Mock => throw new NotImplementedException($"Bms type {entry.BmsType} is not supported."),
                _ => throw new NotImplementedException($"Bms type {entry.BmsType} is not supported."),
            };

            handlers.Add(
                new BmsHandler(
                    deviceIp: entry.Ip,
                    deviceType: entry.BmsType.ToString(),
                    bmsClient: bmsClient,
                    scopeFactory: _scopeFactory,
                    logger: _loggerFactory.CreateLogger<BmsHandler>()
                    )
            );
        }
        _logger.LogInformation("Created {Count} handlers", handlers.Count);
        return handlers;
    }
}
