using BmsGateway.Transport.Protocols;
using BmsGateway.Storage.Telemetry;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Linq;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Transport.Clients;

public sealed class E2DeviceClient(
    ITransport<HttpRequestMessage, HttpResponseMessage> transport,
    string deviceIp,
    DbReader dbReader,
    ILogger<E2DeviceClient> logger,
    IRequestFailureSink failures,
    TimeProvider? timeProvider = null) : IBmsClient
{
    private readonly EmersonE2Protocol _protocol = new();
    private readonly ITransport<HttpRequestMessage, HttpResponseMessage> _transport = transport;
    private readonly string _ip = deviceIp;
    private readonly DbReader _dbReader = dbReader;
    private string _controllerName = "HVAC/LTS"; // Sensible default val
    private readonly RefreshSchedule _listSchedule =
        new(TimeSpan.FromHours(6), timeProvider ?? TimeProvider.System);
    private bool _controllerListStored;

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_listSchedule.IsDue)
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

    // Requested again together, because the cell list needs the name from the controller list.
    private IEnumerable<ClientCommand> GetInitCommands()
    {
        yield return new ClientCommand("E2.GetControllerListAsync", ct => GetControllerListAsync(ct),
            stored => _controllerListStored = stored);
        yield return new ClientCommand("E2.GetCellListAsync", ct => GetCellListAsync(ct),
            stored => _listSchedule.Record(stored && _controllerListStored));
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
        var response = await _protocol.ParseResponseAsync(transportResult, ct);
        return response.GetValueOrReport(logger, failures, _ip, method);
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

        // A controller always lists itself, so this is an error response.
        if (outArr.Count == 0) return null;

        return new JsonObject { ["data"] = outArr };
    }

    private async Task<JsonNode?> GetCellListAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("E2.GetCellList", [_controllerName], ct);
        if (response is null) return null;

        var cellArr = response["result"]?["data"]?.AsArray() ?? [];
        var outArr = new JsonArray();

        foreach (var cell in cellArr)
        {
            var name = cell?["cellname"]?.GetValue<string>();
            if (string.IsNullOrEmpty(name)) continue;

            outArr.Add(new JsonObject
            {
                ["device_key"] = $"controller{_controllerName}:cell{name}",
                ["data"] = cell?.DeepClone() ?? new JsonObject()
            });
        }

        // Without cells there is nothing to poll, so ask again soon.
        if (outArr.Count == 0) return null;

        return new JsonObject { ["data"] = outArr };
    }

    private async Task<JsonNode?> GetAlarmListAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("E2.GetAlarmList", [_controllerName], ct);
        if (response is null) return null;

        var alarmArr = response["result"]?["data"]?.AsArray() ?? [];
        var outArr = new JsonArray();

        foreach (var alarm in alarmArr)
        {
            if (alarm?["advid"]?.GetValue<int>() is not int advid) continue;

            outArr.Add(new JsonObject
            {
                ["device_key"] = $"controller{_controllerName}:alarm{advid}",
                ["data"] = alarm?.DeepClone() ?? new JsonObject()
            });
        }

        return new JsonObject { ["data"] = outArr };
    }

    private async Task<JsonNode?> GetMultiExpandedStatusAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "E2.GetCellListAsync", ct);
        var outArr = new JsonArray();
        bool anySuccess = false;
        const int chunkSize = 35;

        foreach (var entry in jsonRows)
        {
            var cellString = entry!["Data"]!["celltype"]?.GetValue<string>();
            var cellName = entry!["Data"]!["cellname"]?.GetValue<string>();

            if (string.IsNullOrEmpty(cellString) || string.IsNullOrEmpty(cellName)) continue;
            if (!int.TryParse(cellString, out var cellInt)) continue;
            if (!E2PointCatalog.ByCellType.TryGetValue(cellInt, out var points) || points.Count == 0) continue;

            var pointLookup = points.ToDictionary(p => p.Index, p => p.Name);

            foreach (E2PointDefinition[] pointsChunk in points.Chunk(chunkSize))
            {

                var paramArray = new JsonArray();
                foreach (var p in pointsChunk)
                {
                    paramArray.Add($"{_controllerName}:{cellName}:{p.Index}");
                }

                var response = await SendCommandAsync("E2.GetMultiExpandedStatus", [paramArray], ct);
                if (response is null) continue;

                anySuccess = true;
                if (response["result"]?["data"] is not JsonArray data) continue;

                foreach (var item in data)
                {
                    var prop = item?["prop"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(prop)) continue;

                    var lastColon = prop.LastIndexOf(':');
                    if (lastColon < 0 || lastColon >= prop.Length - 1) continue;

                    if (int.TryParse(prop[(lastColon + 1)..], out var index) && pointLookup.TryGetValue(index, out var name))
                    {
                        item!["prop"] = prop[..(lastColon + 1)] + name;
                    }
                }

                var flattened = new JsonObject();
                foreach (var item in data)
                {
                    var prop = item?["prop"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(prop)) continue;

                    var lastColon = prop.LastIndexOf(':');
                    if (lastColon < 0 || lastColon >= prop.Length - 1) continue;

                    var pointName = prop[(lastColon + 1)..];
                    foreach (var kvp in item!.AsObject())
                    {
                        if (kvp.Key == "prop") continue;
                        flattened[$"{pointName}__{kvp.Key}"] = kvp.Value?.ToString() ?? "?";
                    }
                }

                outArr.Add(new JsonObject
                {
                    ["device_key"] = $"controller{_controllerName}:cell{cellName}",
                    ["data"] = flattened
                });
            }
        }

        return anySuccess ? new JsonObject { ["data"] = outArr } : null;
    }
}
