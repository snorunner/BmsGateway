using BmsGateway.App.Options;
using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Http;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Recording;
using BmsGateway.Transport.Tcp;
using Polly.Registry;
using System.Net;

namespace BmsGateway.App.Extensions;

/// <summary>
/// Everything that differs per device type. To add one, add it to <see cref="BmsType"/> and register its
/// connection and its <see cref="IBmsClient"/> here, with the IP as the key.
/// </summary>
internal static class DeviceTypeExtensions
{
    private const int VeederRootDefaultPort = 10001;

    /// <summary>The shortest pause that was tried on real 255s and 355s. They are older and slower than the 800.</summary>
    internal const int DanfossLegacyMinimumDelaySeconds = 4;

    public static void AddDevice(this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        switch (entry.BmsType)
        {
            case BmsType.Danfoss:
                services.AddDanfoss(entry, settings, recording);
                break;
            case BmsType.DanfossLegacy:
                services.AddDanfossLegacy(entry, settings, recording);
                break;
            case BmsType.EmersonE2:
                services.AddEmersonE2(entry, settings, recording);
                break;
            case BmsType.EmersonE3:
                services.AddEmersonE3(entry, settings, recording);
                break;
            case BmsType.VeederRootTls350:
                services.AddVeederRootTls350(entry, settings, recording);
                break;
            default:
                throw new NotSupportedException($"Unsupported BMS type: {entry.BmsType}");
        }
    }

    private static void AddDanfoss(
        this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        var ip = entry.Ip;
        services.AddHttpController(ip, $"http://{ip}/http/xml.cgi", settings);
        services.AddKeyedSingleton<IBmsClient>(ip, (sp, _) => new DanfossDeviceClient(
            transport: sp.CreateRecorded(entry, recording, new DanfossExchangeFormat(), () => CreateHttpTransport(sp, ip, settings)),
            deviceIp: ip,
            dbReader: sp.GetRequiredService<DbReader>(),
            logger: sp.GetRequiredService<ILogger<DanfossDeviceClient>>(),
            failures: sp.GetRequiredService<MetricsTracker>()));
    }

    private static void AddDanfossLegacy(
        this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        var ip = entry.Ip;
        settings = settings.WithMinimumDelay(DanfossLegacyMinimumDelaySeconds);

        services.AddHttpController(ip, $"http://{ip}{DanfossLegacyProtocol.Path}", settings);
        services.AddKeyedSingleton<IBmsClient>(ip, (sp, _) => new DanfossLegacyDeviceClient(
            transport: sp.CreateRecorded(entry, recording, new DanfossExchangeFormat(), () => CreateHttpTransport(sp, ip, settings)),
            deviceIp: ip,
            dbReader: sp.GetRequiredService<DbReader>(),
            logger: sp.GetRequiredService<ILogger<DanfossLegacyDeviceClient>>(),
            failures: sp.GetRequiredService<MetricsTracker>()));
    }

    private static void AddEmersonE2(
        this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        var ip = entry.Ip;
        services.AddHttpController(ip, $"http://{ip}:14106/JSON-RPC", settings);
        services.AddKeyedSingleton<IBmsClient>(ip, (sp, _) => new E2DeviceClient(
            transport: sp.CreateRecorded(entry, recording, new EmersonE2ExchangeFormat(), () => CreateHttpTransport(sp, ip, settings)),
            deviceIp: ip,
            dbReader: sp.GetRequiredService<DbReader>(),
            logger: sp.GetRequiredService<ILogger<E2DeviceClient>>(),
            failures: sp.GetRequiredService<MetricsTracker>()));
    }

    private static void AddEmersonE3(
        this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        var ip = entry.Ip;
        var url = $"http://{ip}/cgi-bin/mgw.cgi";

        services.AddHttpController(ip, url, settings);
        services.AddKeyedSingleton<IBmsClient>(ip, (sp, _) => new E3DeviceClient(
            transport: sp.CreateRecorded(entry, recording, new EmersonE3ExchangeFormat(), () => CreateHttpTransport(sp, ip, settings)),
            deviceIp: ip,
            dbReader: sp.GetRequiredService<DbReader>(),
            transportEndpoint: url,
            logger: sp.GetRequiredService<ILogger<E3DeviceClient>>(),
            failures: sp.GetRequiredService<MetricsTracker>()));
    }

    private static void AddVeederRootTls350(
        this IServiceCollection services, BmsRecord entry, CommunicationOptions settings, RecordingOptions recording)
    {
        var ip = entry.Ip;

        services.AddTcpController(ip, settings);
        services.AddKeyedSingleton<IBmsClient>(ip, (sp, _) => new VeederRootDeviceClient(
            transport: sp.CreateRecorded(entry, recording, new TcpExchangeFormat(), () => new TcpTransport(
                endpoint: new IPEndPoint(IPAddress.Parse(ip), entry.Port ?? VeederRootDefaultPort),
                timeout: TimeSpan.FromSeconds(settings.RequestTimeoutSeconds),
                requestDelay: settings.RequestDelaySeconds,
                breakDelay: settings.CircuitBreakDurationSeconds,
                pipeline: sp.GetRequiredService<ResiliencePipelineProvider<string>>()
                    .GetPipeline<byte[]>(TransportExtensions.GetTcpPipelineName(ip)),
                logger: sp.GetRequiredService<ILogger<TcpTransport>>())),
            protocol: new VeederRootProtocol(entry.SecurityCode),
            deviceIp: ip,
            failures: sp.GetRequiredService<MetricsTracker>(),
            logger: sp.GetRequiredService<ILogger<VeederRootDeviceClient>>()));
    }

    // Not a service of its own: the container would then dispose it at shutdown, while the polling loop that
    // uses it may still be finishing.
    private static HttpTransport CreateHttpTransport(IServiceProvider services, string ip, CommunicationOptions settings) =>
        new(
            clientFactory: services.GetRequiredService<IHttpClientFactory>(),
            httpClientName: ip,
            requestDelay: settings.RequestDelaySeconds,
            breakDelay: settings.CircuitBreakDurationSeconds,
            logger: services.GetRequiredService<ILogger<HttpTransport>>());
}
