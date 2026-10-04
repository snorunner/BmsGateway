using BmsGateway.Transport.Protocols;
using Microsoft.Extensions.Logging;
using BmsGateway.Transport.Http;
using static System.Runtime.InteropServices.JavaScript.JSType;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BmsGateway.Transport.Clients;

public sealed class E2DeviceClient(
    HttpTransport transport,
    string deviceIp,
    ILoggerFactory loggerFactory)
{
    private readonly EmersonE2Protocol _protocol = new EmersonE2Protocol();
    private readonly ILogger<E2DeviceClient> _logger = loggerFactory.CreateLogger<E2DeviceClient>();
    private readonly HttpTransport _transport = transport;
    private readonly string _ip = deviceIp;
    private string _controllerName = "HVAC/LTS"; // Sensible default val
    private DateTime _lastInitTime = DateTime.MinValue;

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (DateTime.UtcNow - _lastInitTime >= TimeSpan.FromHours(4))
        {
            foreach (var cmd in GetInitCommands())
            {
                yield return cmd;
            }
        }

        foreach (var cmd in GetContinuousCommands())
        {
            yield return cmd;
        }
    }

    private IEnumerable<ClientCommand> GetInitCommands()
    {
        yield return new ClientCommand("E2.GetControllerListAsync", ct => GetControllerListAsync(ct));
        yield return new ClientCommand("E2.GetCellListAsync", ct => GetCellListAsync(ct));
    }

    private IEnumerable<ClientCommand> GetContinuousCommands()
    {
        yield return new ClientCommand("E2.GetAlarmListAsync", ct => GetAlarmListAsync(ct));
        yield return new ClientCommand("E2.GetMultiExpandedStatusAsync", ct => GetMultiExpandedStatusAsync(ct));
    }

    private async Task<JsonNode?> SendCommandAsync(string method, JsonArray? parameters, CancellationToken ct)
    {
        var request = _protocol.CreateRequest(method, parameters);
        var transportResult = await _transport.SendAsync(request, ct);
        return await _protocol.ParseResponseAsync(transportResult, ct);
    }

    private async Task<JsonNode?> GetControllerListAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("E2.GetControllerList", null, ct);
        if (response is null) return null;

        var controllerArr = response["result"]?.AsArray() ?? [];
        var outArr = new JsonArray();
        int i = 0;

        foreach (var controller in controllerArr)
        {
            var name = controller?["name"]?.GetValue<string>();
            if (string.IsNullOrEmpty(name)) continue;

            outArr.Add(new JsonObject
            {
                ["device_key"] = $"controller{name}",
                ["data"] = controller?.DeepClone() ?? new JsonObject()
            });

            if (i == 0) _controllerName = name;
            i++;
        }

        return new JsonObject { ["data"] = outArr };
    }
}
