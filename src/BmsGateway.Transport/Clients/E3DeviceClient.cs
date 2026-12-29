using System.Runtime.CompilerServices;
using BmsGateway.Transport.Protocols;
using BmsGateway.Storage.Telemetry;
using System.Text.Json.Nodes;
using BmsGateway.Transport.Utils;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;
namespace BmsGateway.Transport.Clients;

public sealed class E3DeviceClient(
    ITransport<HttpRequestMessage, HttpResponseMessage> transport,
    string deviceIp,
    DbReader dbReader,
    string transportEndpoint,
    ILogger<E3DeviceClient> logger,
    IRequestFailureSink failures,
    TimeProvider? timeProvider = null) : IBmsClient
{
    private readonly EmersonE3Protocol _protocol = new(transportEndpoint);
    private readonly ITransport<HttpRequestMessage, HttpResponseMessage> _transport = transport;
    private readonly string _ip = deviceIp;
    private readonly DbReader _dbReader = dbReader;
    private readonly RefreshSchedule _inventorySchedule =
        new(TimeSpan.FromHours(6), timeProvider ?? TimeProvider.System);
    private string _sessionId = string.Empty;

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_inventorySchedule.IsDue)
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
        yield return new ClientCommand("GetSystemInventoryAsync", ct => GetSystemInventoryAsync(ct), _inventorySchedule.Record);
    }

    private IEnumerable<ClientCommand> GetContinuousCommands()
    {
        yield return new ClientCommand("GetAppDescriptionAsync", ct => GetAppDescriptionAsync(ct));
        yield return new ClientCommand("GetAlarmsAsync", ct => GetAlarmsAsync(ct));
    }

    private async Task<JsonNode?> SendCommandAsync(string method, HttpMethod httpMethod, CancellationToken ct, JsonObject? parameters = null)
    {
        var request = _protocol.CreateRequest(method, httpMethod, parameters);
        var transportResult = await _transport.SendAsync(request, ct);
        var response = await _protocol.ParseResponseAsync(transportResult, ct);
        return response.GetValueOrReport(logger, failures, _ip, method);
    }

    private async Task<bool> EnsureSessionIdAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_sessionId))
        {
            await GetSessionIdAsync(ct);

            if (string.IsNullOrEmpty(_sessionId))
                return false;
        }
        return true;
    }

    private async Task GetSessionIdAsync(CancellationToken ct)
    {
        // _logger.LogInformation("Fetching new SID for {_endpoint}", _transport._endpoint);
        var response = await SendCommandAsync("GetSessionID", HttpMethod.Get, ct);
        if (response is null)
        {
            _sessionId = string.Empty;
            return;
        }

        _sessionId = response["result"]?["sid"]?.GetValue<string>() ?? string.Empty;

        return;
    }

    private async Task<JsonNode?> GetSystemInventoryAsync(CancellationToken ct)
    {
        var sidOk = await EnsureSessionIdAsync(ct);
        if (!sidOk)
            return null;

        var response = await SendCommandAsync(
            "GetSystemInventory",
            HttpMethod.Post,
            ct,
            new JsonObject { ["sid"] = _sessionId }
        );

        if (response is null)
        {
            _sessionId = string.Empty;
            return null;
        }

        // Validate JSON structure
        if (response["result"] is not JsonObject result)
        {
            _sessionId = string.Empty;
            return null;
        }

        if (result["aps"] is not JsonArray aps)
        {
            _sessionId = string.Empty;
            return null;
        }

        // Build output
        var outArr = new JsonArray();

        foreach (var entry in aps)
        {
            if (entry is not JsonObject obj)
                continue;

            var appName = obj["appname"]?.GetValue<string>();
            if (string.IsNullOrEmpty(appName))
                continue;

            outArr.Add(new JsonObject
            {
                ["device_key"] = $"app{appName}",
                ["data"] = obj.DeepClone()
            });
        }

        var outObj = new JsonObject
        {
            ["data"] = outArr
        };

        return outObj;
    }

    private async Task<JsonNode?> GetAppDescriptionAsync(CancellationToken ct)
    {
        var sidOk = await EnsureSessionIdAsync(ct);
        if (!sidOk)
            return null;

        // Load cached system inventory rows
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(
            ip: _ip,
            source: "GetSystemInventoryAsync",
            ct
        );

        var dataArr = new JsonArray();

        int i = 1;
        // string methodName = "GetAppDescriptionAsync";
        foreach (var entry in jsonRows)
        {
            // _logger.LogInformation("Executing {methodName} step {i} of {Count}", methodName, i, jsonRows.Count);

            var iid = entry?["Data"]?["iid"]?.GetValue<string>() ?? string.Empty;
            var appname = entry?["Data"]?["appname"]?.GetValue<string>() ?? string.Empty;

            if (string.IsNullOrEmpty(iid) || string.IsNullOrEmpty(appname))
                continue;

            // Call GetAppDescription
            var response = await SendCommandAsync(
                "GetAppDescription",
                HttpMethod.Post,
                ct,
                new JsonObject { ["sid"] = _sessionId, ["iid"] = iid });

            if (response is null)
            {
                _sessionId = string.Empty;
                return null;
            }

            // Extract points array
            if (response["result"]?["points"] is not JsonArray points)
            {
                _sessionId = string.Empty;
                return null;
            }

            var thisEntry = new JsonObject { ["device_key"] = $"app{appname}", ["data"] = new JsonObject() };

            foreach (var point in points)
            {
                if (point is not JsonObject pointObj)
                    continue;

                // Extract name + val
                var name = pointObj["name"]?.GetValue<string>();
                string val;

                try
                {
                    val = pointObj["val"]?.GetValue<string>() ?? "nullString";
                }
                catch
                {
                    val = "invalidData";
                }

                if (name is null || val is null)
                    continue;

                thisEntry["data"]![name] = val;
            }

            dataArr.Add(thisEntry.DeepClone());

            i++;
        }

        var outObj = new JsonObject { ["data"] = dataArr.DeepClone() };

        return outObj;
    }

    private async Task<JsonNode?> GetAlarmsAsync(CancellationToken ct)
    {
        var sidOk = await EnsureSessionIdAsync(ct);
        if (!sidOk)
            return null;

        var response = await SendCommandAsync(
            "GetAlarms",
            HttpMethod.Post,
            ct,
            new JsonObject { ["sid"] = _sessionId });

        if (response is null)
        {
            _sessionId = string.Empty;
            return null;
        }

        // Validate JSON structure
        if (response["result"] is not JsonObject result)
        {
            _sessionId = string.Empty;
            return null;
        }

        if (result["alarms"] is not JsonArray alarms)
        {
            _sessionId = string.Empty;
            return null;
        }

        var outArr = new JsonArray();
        foreach (var entry in alarms)
        {
            var advId = entry?["advinstanceid"]?.GetValue<string>();

            if (string.IsNullOrEmpty(advId))
                continue;

            var data = NormalizerService.Normalize(entry?.AsObject());

            if (data is null)
                continue;

            var thisData = new JsonObject
            {
                ["device_key"] = $"alarm{advId}",
                ["data"] = data.DeepClone()
            };

            outArr.Add(thisData);
        }

        var outObj = new JsonObject
        {
            ["data"] = outArr.DeepClone()
        };

        return outObj;
    }
}