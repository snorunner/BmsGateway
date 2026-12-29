using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using BmsGateway.Transport.Utils;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Transport.Clients;

public sealed class DanfossDeviceClient(
    ITransport<HttpRequestMessage, HttpResponseMessage> transport,
    string deviceIp,
    DbReader dbReader,
    ILogger<DanfossDeviceClient> logger,
    IRequestFailureSink failures,
    TimeProvider? timeProvider = null) : IBmsClient
{
    private readonly DanfossProtocol _protocol = new();
    private readonly ITransport<HttpRequestMessage, HttpResponseMessage> _transport = transport;
    private readonly string _ip = deviceIp;
    private readonly DbReader _dbReader = dbReader;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private List<(ClientCommand Command, RefreshSchedule Schedule)>? _lists;
    private readonly Dictionary<string, DriveModel> _driveModels = [];
    private RefreshSchedule? _equipment;

    // Every active alarm, and when its text was last read.
    private Dictionary<string, DateTimeOffset> _activeAlarms = [];
    private const int MaxAlarmsPerCycle = 10;

    // The limit in the manual of the controller.
    private const int MaxValuesPerRequest = 100;

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var (command, schedule) in _lists ??= CreateLists())
        {
            if (schedule.IsDue)
                yield return command;
        }

        foreach (var cmd in GetContinuousCommands())
        {
            yield return cmd;
        }

        var controller = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadUnitsAsync", cancellationToken);

        // Large, so not in every cycle.
        _equipment ??= new RefreshSchedule(TimeSpan.FromMinutes(15), _timeProvider);
        if (HasEquipment("refrig") && _equipment.IsDue)
            yield return new ClientCommand("ReadEquipmentAsync", ReadEquipmentAsync, _equipment.Record);

        if (HasEquipment("leaks"))
            yield return new ClientCommand("ReadLeaksAsync", ReadLeaksAsync);
        if (HasEquipment("drives"))
            yield return new ClientCommand("ReadDrivesAsync", ReadDrivesAsync);

        // The controller counts its own equipment, so that nothing is requested for equipment it does not have.
        bool HasEquipment(string count) => controller.Any(c =>
            int.TryParse(c?["Data"]?[count]?.GetValue<string>(), out var number) && number > 0);
    }

    // These make the controller answer the way it does for its own web interface, which shows more.
    private static Dictionary<string, string> WebInterfaceParams => new()
    {
        ["storeview_only"] = "1",
        ["version"] = "C"
    };

    private List<(ClientCommand Command, RefreshSchedule Schedule)> CreateLists()
    {
        var lists = new List<(ClientCommand, RefreshSchedule)>();

        Add("ReadSensorsAsync", ReadSensorsAsync);
        Add("ReadRelaysAsync", ReadRelaysAsync);
        Add("ReadInputsAsync", ReadInputsAsync);
        Add("ReadVarOutsAsync", ReadVarOutsAsync);
        var devices = Add("ReadDevicesAsync", ReadDevicesAsync);
        Add("ReadUnitsAsync", ReadUnitsAsync);
        var suctionGroups = Add("ReadSuctionGroupAsync", ReadSuctionGroupAsync, requires: devices);
        Add("ReadCondenserAsync", ReadCondenserAsync, requires: devices);
        Add("ReadCircuitAsync", ReadCircuitAsync, requires: suctionGroups);
        Add("ReadStoreScheduleAsync", ct => ReadBareAsync("read_store_schedule", "store_schedule", ct), hours: 24);
        Add("ReadHolidaysAsync", ct => ReadBareAsync("read_holidays", "holidays", ct), hours: 24);

        return lists;

        RefreshSchedule Add(
            string name, Func<CancellationToken, Task<JsonNode?>> read, RefreshSchedule? requires = null, int hours = 2)
        {
            var schedule = new RefreshSchedule(TimeSpan.FromHours(hours), _timeProvider, requires);

            // The required list may have failed since this command was queued.
            lists.Add((new ClientCommand(
                name,
                ct => schedule.IsWaiting ? Task.FromResult<JsonNode?>(null) : read(ct),
                schedule.Record), schedule));

            return schedule;
        }
    }

    private IEnumerable<ClientCommand> GetContinuousCommands()
    {
        yield return new ClientCommand("ReadSystemStatusAsync", ct => ReadBareAsync("read_system_status", "system_status", ct));
        yield return new ClientCommand("AlarmSummaryAsync", ct => AlarmSummaryAsync(ct));
        yield return new ClientCommand("ReadLightingAsync", ct => ReadLightingAsync(ct));
        yield return new ClientCommand("ReadHvacAsync", ct => ReadHvacAsync(ct));
        yield return new ClientCommand("ReadHvacUnitAsync", ct => ReadHvacUnitAsync(ct));
        yield return new ClientCommand("ReadHvacServiceAsync", ct => ReadHvacServiceAsync(ct));
        yield return new ClientCommand("ReadLightingZoneAsync", ct => ReadLightingZoneAsync(ct));
        yield return new ClientCommand("ReadMetersAsync", ct => ReadMetersAsync(ct));
        if (GetUnreadAlarms().Any())
            yield return new ClientCommand("AlarmDetailAsync", ct => AlarmDetailAsync(ct));
        yield return new ClientCommand("ReadSensorAsync", ct => ReadSensorAsync(ct));
        yield return new ClientCommand("ReadInputAsync", ct => ReadInputAsync(ct));
        yield return new ClientCommand("ReadRelayAsync", ct => ReadRelayAsync(ct));
        yield return new ClientCommand("ReadVarOutAsync", ct => ReadVarOutAsync(ct));
    }

    private async Task<JsonNode?> SendCommandAsync(
        string action,
        CancellationToken ct,
        IDictionary<string, string>? extraParams = null,
        Action<XElement>? modifyXml = null)
    {
        var request = _protocol.CreateRequest(
            action: action,
            extraParams: extraParams,
            modifyXml: modifyXml);

        var transportResult = await _transport.SendAsync(request, ct);
        var response = await _protocol.ParseResponseAsync(transportResult, ct);
        return response.GetValueOrReport(logger, failures, _ip, action);
    }

    private async Task<JsonNode?> ReadSensorsAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_sensors", ct);
        if (response is null)
            return null;

        return InjectedNodetypeParse("2", "sensor", response);
    }

    private async Task<JsonNode?> ReadRelaysAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_relays", ct);
        if (response is null)
            return null;

        return InjectedNodetypeParse("1", "relay", response);
    }

    private async Task<JsonNode?> ReadInputsAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_inputs", ct);
        if (response is null)
            return null;

        return InjectedNodetypeParse("0", "input", response);
    }

    private async Task<JsonNode?> ReadVarOutsAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_var_outs", ct);
        if (response is null)
            return null;

        return InjectedNodetypeParse("3", "var_output", response);
    }

    /// <summary>Stores a whole answer as one device.</summary>
    private async Task<JsonNode?> ReadBareAsync(string action, string deviceKey, CancellationToken ct)
    {
        var response = await SendCommandAsync(action, ct);
        return response is null ? null : BareParse(deviceKey, response);
    }

    private async Task<JsonNode?> AlarmSummaryAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("alarm_summary", ct);
        if (response is null)
            return null;

        // Kept here because the database also contains alarms that are no longer active.
        if (response["resp"]?["active"] is JsonObject active)
        {
            var refs = active["ref"] switch
            {
                JsonArray several => several.Select(r => r?.ToString()),
                JsonValue one => [one.ToString()],
                _ => []
            };

            _activeAlarms = refs.OfType<string>().Distinct()
                .ToDictionary(r => r, r => _activeAlarms.GetValueOrDefault(r));
        }

        return BareParse("alarm_summary", response);
    }

    private async Task<JsonNode?> ReadDevicesAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_devices", ct);
        if (response is null)
            return null;

        return AtParse("device", response);
    }

    private async Task<JsonNode?> ReadLightingAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_lighting", ct);
        if (response is null)
            return null;

        var dataArray = new JsonArray();
        foreach (var entry in GetItems("device", response))
        {
            dataArray.Add(new JsonObject
            {
                ["device_key"] = GetLightingKey(entry),
                ["data"] = NormalizerService.Normalize(entry)
            });
        }

        return new JsonObject { ["data"] = dataArray };
    }

    /// <summary>
    /// Zones have no address, and all breakers have the address of their panel, so the address does not identify
    /// them. Nothing but the position in the list and the name differs between breakers. Ordinary relays have a
    /// real address, and keep the key that they also have in the list of relays.
    /// </summary>
    private static string GetLightingKey(JsonObject entry)
    {
        return (Get("type"), Get("@nodetype")) switch
        {
            ("ZONE", _) => $"lighting:zone{Get("index")}",
            ("PANEL", _) => $"lighting:panel{Get("@node")}",
            ("LIGHTING", "7") => $"lighting:breaker{Get("@comboindex")}",
            _ => $"nt{Get("@nodetype")}:n{Get("@node")}:m{Get("@mod")}:p{Get("@point")}"
        };

        string Get(string name) => entry[name]?.GetValue<string>() ?? "?";
    }

    private async Task<JsonNode?> ReadUnitsAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_units", ct);
        if (response is null)
            return null;

        return BareParse("controller", response);
    }

    private async Task<JsonNode?> ReadHvacAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_hvac", ct);
        if (response is null)
            return null;

        return AtParse("device", response);
    }

    private async Task<JsonNode?> ReadHvacUnitAsync(CancellationToken ct)
    {
        var atContainer = new JsonObject();
        var arrContainer = new JsonObject();
        var jsonArr = new JsonArray();

        // string methodName = "ReadHvacUnitAsync";

        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadHvacAsync", ct);

        for (var i = 1; i < jsonRows.Count + 1; i++)
        {
            // _logger.LogInformation("Executing {methodName} step {i} of {jsonRows.Count}", methodName, i, jsonRows.Count);

            var response = await SendCommandAsync(
                "read_hvac_unit",
                ct,
                new Dictionary<string, string>() { ["ahindex"] = i.ToString() }
            );

            if (response is null)
                continue;

            var jsonData = response["resp"]?.AsObject() ?? [];
            jsonArr.Add(jsonData.DeepClone());
        }

        arrContainer["arrkey"] = jsonArr;
        atContainer["resp"] = arrContainer;

        var final = AtParse("arrkey", atContainer);

        return final;
    }

    private async Task<JsonNode?> ReadHvacServiceAsync(CancellationToken ct)
    {
        var atContainer = new JsonObject();
        var arrContainer = new JsonObject();
        var jsonArr = new JsonArray();

        // string methodName = "ReadHvacServiceAsync";

        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadHvacAsync", ct);

        for (var i = 1; i < jsonRows.Count + 1; i++)
        {
            // _logger.LogInformation("Executing {methodName} step {i} of {jsonRows.Count}", methodName, i, jsonRows.Count);

            var response = await SendCommandAsync(
                "read_hvac_service",
                ct,
                new Dictionary<string, string>() { ["ahindex"] = i.ToString() }
            );

            if (response is null)
                continue;

            var jsonData = response["resp"]?.AsObject() ?? [];
            jsonArr.Add(jsonData.DeepClone());
        }

        arrContainer["arrkey"] = jsonArr;
        atContainer["resp"] = arrContainer;

        var final = SingleAtParse("arrkey", "@ahindex", atContainer);

        return final;
    }

    /// <summary>
    /// Reads the schedule and running hours of each zone once, however many relays it has, and stores them with the
    /// zone and with each of its relays.
    /// </summary>
    private async Task<JsonNode?> ReadLightingZoneAsync(CancellationToken ct)
    {
        const string keyPrefix = "Danfoss:"; // Added when a value is stored.

        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadLightingAsync", ct);

        var zones = jsonRows
            .Select(row => (
                Key: row!["DeviceKey"]!.GetValue<string>(),
                Index: row["Data"]?["index"]?.GetValue<string>()))
            .Where(row => !string.IsNullOrEmpty(row.Index))
            .GroupBy(row => row.Index!, row => row.Key);

        var dataArray = new JsonArray();
        foreach (var zone in zones)
        {
            var response = await SendCommandAsync(
                "read_lighting_zone",
                ct,
                new Dictionary<string, string>() { ["index"] = zone.Key }
            );

            if (response is null)
                continue;

            foreach (var key in zone)
                dataArray.Add(BareParse(key[keyPrefix.Length..], response)["data"]![0]!.DeepClone());
        }

        return new JsonObject { ["data"] = dataArray };
    }

    private async Task<JsonNode?> ReadSuctionGroupAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadDevicesAsync", ct);

        var outArr = new JsonArray();

        var groups = GetSuctionGroupPositions(jsonRows);
        foreach (var (rId, sId) in groups)
        {
            var response = await SendCommandAsync(
                "read_suction_group",
                ct,
                new Dictionary<string, string>() { ["rack_id"] = rId, ["suction_id"] = sId }
            );

            if (response is null)
                continue;

            var result = BareParse($"SuctionGroup:suctId{sId}:rackId{rId}", response);
            outArr.Add(result["data"]![0]!.DeepClone());
        }

        if (groups.Count > 0 && outArr.Count == 0)
            return null;

        var jsonWrap = new JsonObject
        {
            ["data"] = outArr.DeepClone()
        };
        return jsonWrap;
    }

    /// <summary>
    /// The device list numbers suction groups across the whole controller. The commands for suction groups and
    /// circuits want the position on the rack instead, starting at 1, and answer anything else with error 39.
    /// </summary>
    private static List<(string RackId, string SuctionId)> GetSuctionGroupPositions(JsonArray devices)
    {
        var ids = new HashSet<(int Rack, int Suction)>();
        foreach (var device in devices)
        {
            if (int.TryParse(device?["Data"]?["@rack_id"]?.GetValue<string>(), out var rack)
                && int.TryParse(device?["Data"]?["@suction_id"]?.GetValue<string>(), out var suction))
            {
                ids.Add((rack, suction));
            }
        }

        return [.. ids
            .GroupBy(id => id.Rack)
            .OrderBy(rack => rack.Key)
            .SelectMany(rack => rack
                .OrderBy(id => id.Suction)
                .Select((_, index) => (rack.Key.ToString(), (index + 1).ToString())))];
    }

    private async Task<JsonNode?> ReadCondenserAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadDevicesAsync", ct);

        var outArr = new JsonArray();

        var seen = new HashSet<string>();
        foreach (var entry in jsonRows)
        {
            var rId = entry?["Data"]?["@rack_id"]?.GetValue<string>() ?? null;

            if (string.IsNullOrEmpty(rId))
                continue;

            if (seen.Contains(rId))
                continue;

            seen.Add(rId);
        }

        // string methodName = "ReadCondenserAsync";
        int i = 0;
        foreach (var idAddr in seen)
        {
            i++;
            // _logger.LogInformation("Executing {methodName} step {i} of {seen.Count}", methodName, i, seen.Count);

            var response = await SendCommandAsync(
                "read_condenser",
                ct,
                new Dictionary<string, string>() { ["rack_id"] = idAddr }
            );

            if (response is null)
                continue;

            var result = BareParse($"condenser:rackId{idAddr}", response);
            outArr.Add(result["data"]![0]!.DeepClone());
        }

        if (seen.Count > 0 && outArr.Count == 0)
            return null;

        var jsonWrap = new JsonObject
        {
            ["data"] = outArr.DeepClone()
        };
        return jsonWrap;
    }

    private async Task<JsonNode?> ReadCircuitAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadSuctionGroupAsync", ct);

        var outArr = new JsonArray();

        // string methodName = "ReadCircuitAsync";
        int i = 0;
        var requested = 0;
        foreach (var entry in jsonRows)
        {
            var sId = entry?["Data"]?["@suction_id"]?.GetValue<string>() ?? null;
            var rId = entry?["Data"]?["@rack_id"]?.GetValue<string>() ?? null;
            var num = entry?["Data"]?["num_circuits"]?.GetValue<string>() ?? "0";

            if (!int.TryParse(num, out var numInt))
            {
                continue;
            }

            if (string.IsNullOrEmpty(rId) || string.IsNullOrEmpty(sId))
                continue;

            i++;
            // _logger.LogInformation("Executing {methodName} step {i} of {jsonRows.Count}", methodName, i, jsonRows.Count);

            for (var j = 1; j < numInt + 1; j++)
            {
                // _logger.LogInformation("Executing {methodName} step {i} substep {j} of {numInt}", methodName, i, j, numInt);

                requested++;
                var response = await SendCommandAsync(
                    "read_circuit",
                    ct,
                    new Dictionary<string, string>() { ["rack_id"] = rId, ["suction_id"] = sId, ["circuit_id"] = j.ToString() }
                );

                if (response is null)
                    continue;

                var result = BareParse($"circuit:rackId{rId}:suctId{sId}:circId{j}", response);
                outArr.Add(result["data"]![0]!.DeepClone());
            }

        }

        if (requested > 0 && outArr.Count == 0)
            return null;

        var jsonWrap = new JsonObject
        {
            ["data"] = outArr.DeepClone()
        };
        return jsonWrap;
    }

    private async Task<JsonNode?> ReadMetersAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_meters", ct);
        if (response is null)
            return null;

        return BareParse("meters", response);
    }

    /// <summary>
    /// Reads the device list with everything the web interface shows: condenser fans and their VFD, compressors,
    /// pressures, cut-outs and defrost schedules. It does not replace the normal list, because it lacks the
    /// suction group of each device.
    /// </summary>
    private async Task<JsonNode?> ReadEquipmentAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_devices", ct, WebInterfaceParams);
        if (response is null)
            return null;

        var dataArray = new JsonArray();
        foreach (var entry in GetItems("device", response))
        {
            string? Get(string name) => entry[name]?.GetValue<string>();

            // The address is not unique here, for example when a condenser has none. The node type tells a rack
            // (255) from its suction group.
            var numbers = new[] { "@arg1", "@arg2", "@arg3", "@arg4" }.Select(Get).OfType<string>();

            dataArray.Add(new JsonObject
            {
                ["device_key"] = $"equipment:{Get("type") ?? "?"}:nt{Get("@nodetype") ?? "?"}:{string.Join('-', numbers)}",
                ["data"] = NormalizerService.Normalize(entry)
            });
        }

        return new JsonObject { ["data"] = dataArray };
    }

    /// <summary>
    /// Reads the leak detectors and their zones. The answer also contains sensors, relays and inputs, which are
    /// skipped because they are already read as points.
    /// </summary>
    private async Task<JsonNode?> ReadLeaksAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_misc", ct, WebInterfaceParams);
        if (response is null)
            return null;

        var dataArray = new JsonArray();
        foreach (var entry in GetItems("device", response))
        {
            if (entry["type"]?.GetValue<string>() != "LEAK")
                continue;

            dataArray.Add(new JsonObject
            {
                ["device_key"] = GetLeakKey(entry),
                ["data"] = NormalizerService.Normalize(entry)
            });

            if (!IsLeakZone(entry) && await ReadLeakDetectorAsync(entry, ct) is { } details)
                dataArray.Add(new JsonObject { ["device_key"] = GetLeakKey(entry), ["data"] = details });
        }

        return new JsonObject { ["data"] = dataArray };
    }

    /// <summary>
    /// Reads the refrigerant of a leak detector, and its own error status if its type has one, from the page that
    /// the web interface shows for it. An error answer is stored too, so that missing values can be explained.
    /// </summary>
    private async Task<JsonObject?> ReadLeakDetectorAsync(JsonObject detector, CancellationToken ct)
    {
        const string statusPage = "20010";
        const string refrigerant = "5050";
        const string detectorError = "5057"; // The name varies, for example "HGM 1 Error".

        if (!int.TryParse(Get("@bpidx"), out var index))
            return null;

        var response = await SendCommandAsync("read_list", ct, new Dictionary<string, string>(WebInterfaceParams)
        {
            ["table_name"] = "",
            ["tableaddress"] = statusPage,
            ["index"] = "0",
            ["combo"] = Get("@combo") ?? "0",
            ["bpidx"] = Math.Max(index - 1, 0).ToString(), // The page counts from 0 and the list from 1.
            ["stype"] = Get("stype") ?? "0",
            ["nodetype"] = Get("@nodetype") ?? "0",
            ["node"] = Get("@node") ?? "0",
            ["arg1"] = Get("@arg1") ?? "0",
            ["arg2"] = Get("@arg2") ?? "0",
            ["arg3"] = Get("@arg3") ?? "0"
        });

        if (response?["resp"] is not JsonObject answer)
            return null;

        var details = new JsonObject { ["details_error"] = answer["@error"]?.GetValue<string>() ?? "0" };
        foreach (var item in AsItems(answer["items"] is JsonObject items ? items["l"] : null))
        {
            var name = item["@pnum"]?.GetValue<string>().TrimEnd('|') switch // Some detectors send "5050|".
            {
                refrigerant => "refrigerant",
                detectorError => "detector_error",
                _ => null
            };

            if (name is not null)
                details[name] = item["@value"]?.GetValue<string>() ?? "";
        }

        return details;

        string? Get(string name) => detector[name]?.GetValue<string>();
    }

    /// <summary>
    /// All zones of a detector have the address of the detector. The first zone also has the same two numbers
    /// as the detector itself, and only <c>showcombo</c> tells them apart: 0 is a zone.
    /// </summary>
    private static string GetLeakKey(JsonObject leak)
    {
        var detector = $"leak:n{Get("@node")}:m{Get("@mod")}:p{Get("@point")}:d{Get("@arg1")}";
        return IsLeakZone(leak) ? $"{detector}:z{Get("@arg2")}" : detector;

        string Get(string name) => leak[name]?.GetValue<string>() ?? "?";
    }

    private static bool IsLeakZone(JsonObject leak) => leak["showcombo"]?.GetValue<string>() == "0";

    /// <summary>
    /// Reads every parameter of the drives on the field bus that cannot be changed: speed, power, energy, running
    /// hours, temperatures, alarms and so on. Settings are left out.
    /// </summary>
    private async Task<JsonNode?> ReadDrivesAsync(CancellationToken ct)
    {
        var devices = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadDevicesAsync", ct);
        var dataArray = new JsonArray();

        foreach (var device in devices)
        {
            string? Get(string name) => device?["Data"]?[name]?.GetValue<string>();

            if (Get("type") != "DRIVE" || Get("@nodetype") is not { } nodeType || Get("@node") is not { } node
                || Get("@device_id") is not { Length: > 0 } model)
            {
                continue;
            }

            var data = new JsonObject();
            foreach (var parameters in (await GetDriveParametersAsync(model, ct)).Chunk(MaxValuesPerRequest))
            {
                var response = await SendCommandAsync("read_val", ct, modifyXml: element => element.Add(
                    parameters.Select(p => new XElement("val",
                        new XAttribute("nodetype", nodeType),
                        new XAttribute("node", node),
                        new XAttribute("cid", p.Cid),
                        new XAttribute("vid", p.Vid)))));

                if (response is not null)
                    AddValues(response, data);
            }

            if (data.Count > 0)
            {
                dataArray.Add(new JsonObject
                {
                    ["device_key"] = $"nt{nodeType}:n{node}:m{Get("@mod") ?? "?"}:p{Get("@point") ?? "?"}",
                    ["data"] = data
                });
            }
        }

        return dataArray.Count > 0 ? new JsonObject { ["data"] = dataArray } : null;
    }

    /// <summary>The parameters only depend on the model, and the answer is large, so they are kept for a day.</summary>
    private async Task<IReadOnlyList<(string Cid, string Vid)>> GetDriveParametersAsync(string model, CancellationToken ct)
    {
        if (!_driveModels.TryGetValue(model, out var known))
            _driveModels[model] = known = new DriveModel(new RefreshSchedule(TimeSpan.FromDays(1), _timeProvider));

        if (!known.Schedule.IsDue)
            return known.Parameters;

        var response = await SendCommandAsync("read_parm_info", ct, new Dictionary<string, string> { ["device_id"] = model });

        var parameters = AsItems(response?["resp"]?["parms"] is JsonObject list ? list["parm"] : null)
            .Where(p => p["@rw"]?.GetValue<string>() == "R")
            .Select(p => (Cid: p["@cid"]?.GetValue<string>() ?? "", Vid: p["@vid"]?.GetValue<string>() ?? ""))
            .Where(p => p.Cid.Length > 0 && p.Vid.Length > 0)
            .ToList();

        known.Schedule.Record(parameters.Count > 0);
        if (parameters.Count > 0)
            known.Parameters = parameters;

        return known.Parameters;
    }

    private static void AddValues(JsonNode response, JsonObject data)
    {
        foreach (var value in GetItems("val", response))
        {
            if (value["@error"]?.GetValue<string>() is not (null or "0"))
                continue;

            // The text is more precise than parval, and readable where parval is the number of a choice.
            var name = value["@name"]?.GetValue<string>() ?? "?";
            if (data.ContainsKey(name))
                name = $"{name} ({value["@cid"]})";

            data[name] = value["#text"]?.GetValue<string>().Trim() ?? "";
            data[$"{name}__parval"] = value["@parval"]?.GetValue<string>() ?? "";
            data[$"{name}__units"] = value["@units"]?.GetValue<string>() ?? "";
        }
    }

    private sealed class DriveModel(RefreshSchedule schedule)
    {
        public RefreshSchedule Schedule { get; } = schedule;

        public IReadOnlyList<(string Cid, string Vid)> Parameters { get; set; } = [];
    }

    /// <summary>
    /// Reads the text of the active alarms. It hardly changes, so each alarm is only read again after an hour,
    /// and a long list is divided over several cycles.
    /// </summary>
    private async Task<JsonNode?> AlarmDetailAsync(CancellationToken ct)
    {
        var dataArray = new JsonArray();

        foreach (var alarmRef in GetUnreadAlarms().Take(MaxAlarmsPerCycle).ToList())
        {
            var response = await SendCommandAsync(
                "alarm_detail",
                ct,
                new Dictionary<string, string>()
                {
                    ["current"] = alarmRef,
                    ["only"] = "any",
                    ["expanded"] = "2",
                    ["date_format"] = "2",
                    ["time_format"] = "1"
                }
            );

            if (response is null)
                continue;

            _activeAlarms[alarmRef] = _timeProvider.GetUtcNow();
            dataArray.Add(BareParse($"alarm:ref{alarmRef}", response)["data"]![0]!.DeepClone());
        }

        return dataArray.Count > 0 ? new JsonObject { ["data"] = dataArray } : null;
    }

    private IEnumerable<string> GetUnreadAlarms() => _activeAlarms
        .Where(alarm => _timeProvider.GetUtcNow() - alarm.Value >= TimeSpan.FromHours(1))
        .Select(alarm => alarm.Key);
    private async Task<JsonNode?> ReadSensorAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadSensorsAsync", ct);

        var addresses = new List<(string node, string mod, string point)>();

        foreach (var entry in jsonRows)
        {
            var node = entry?["Data"]?["node"]?.GetValue<string>() ?? null;
            var mod = entry?["Data"]?["mod"]?.GetValue<string>() ?? null;
            var point = entry?["Data"]?["point"]?.GetValue<string>() ?? null;

            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(mod) || string.IsNullOrEmpty(point))
                continue;

            addresses.Add((node, mod, point));
        }

        var response = await SendCommandAsync(
            "read_sensor",
            ct,
            new Dictionary<string, string>() { ["valid_only"] = "1" },
            element =>
            {
                foreach (var (node, mod, point) in addresses)
                {
                    element.Add(
                        new XElement("sensor",
                            new XAttribute("node", node),
                            new XAttribute("mod", mod),
                            new XAttribute("point", point)
                        )
                    );
                }
            }
        );

        if (response is null)
            return null;

        return InjectedAtNodetypeParse("2", "sensor", response);
    }

    private async Task<JsonNode?> ReadInputAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadInputsAsync", ct);

        var addresses = new List<(string node, string mod, string point)>();

        foreach (var entry in jsonRows)
        {
            var node = entry?["Data"]?["node"]?.GetValue<string>() ?? null;
            var mod = entry?["Data"]?["mod"]?.GetValue<string>() ?? null;
            var point = entry?["Data"]?["point"]?.GetValue<string>() ?? null;

            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(mod) || string.IsNullOrEmpty(point))
                continue;

            addresses.Add((node, mod, point));
        }

        var response = await SendCommandAsync(
            "read_input",
            ct,
            new Dictionary<string, string>() { ["valid_only"] = "1" },
            element =>
            {
                foreach (var (node, mod, point) in addresses)
                {
                    element.Add(
                        new XElement("input",
                            new XAttribute("node", node),
                            new XAttribute("mod", mod),
                            new XAttribute("point", point)
                        )
                    );
                }
            }
        );

        if (response is null)
            return null;

        return InjectedAtNodetypeParse("0", "input", response);
    }

    private async Task<JsonNode?> ReadRelayAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadRelaysAsync", ct);

        var addresses = new List<(string node, string mod, string point)>();

        foreach (var entry in jsonRows)
        {
            var node = entry?["Data"]?["node"]?.GetValue<string>() ?? null;
            var mod = entry?["Data"]?["mod"]?.GetValue<string>() ?? null;
            var point = entry?["Data"]?["point"]?.GetValue<string>() ?? null;

            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(mod) || string.IsNullOrEmpty(point))
                continue;

            addresses.Add((node, mod, point));
        }

        var response = await SendCommandAsync(
            "read_relay",
            ct,
            null,
            element =>
            {
                foreach (var (node, mod, point) in addresses)
                {
                    element.Add(
                        new XElement("relay",
                            new XAttribute("node", node),
                            new XAttribute("mod", mod),
                            new XAttribute("point", point)
                        )
                    );
                }
            }
        );

        if (response is null)
            return null;

        return InjectedAtNodetypeParse("1", "relay", response);
    }

    private async Task<JsonNode?> ReadVarOutAsync(CancellationToken ct)
    {
        var jsonRows = await _dbReader.GetHotRowsAsJsonAsync(ip: _ip, source: "ReadVarOutsAsync", ct);

        var addresses = new List<(string node, string mod, string point)>();

        foreach (var entry in jsonRows)
        {
            var node = entry?["Data"]?["node"]?.GetValue<string>() ?? null;
            var mod = entry?["Data"]?["mod"]?.GetValue<string>() ?? null;
            var point = entry?["Data"]?["point"]?.GetValue<string>() ?? null;

            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(mod) || string.IsNullOrEmpty(point))
                continue;

            addresses.Add((node, mod, point));
        }

        // Without addresses the controller only answers with error 10.
        if (addresses.Count == 0)
            return new JsonObject { ["data"] = new JsonArray() };

        var response = await SendCommandAsync(
            "read_var_out",
            ct,
            null,
            element =>
            {
                foreach (var (node, mod, point) in addresses)
                {
                    element.Add(
                        new XElement("var_output",
                            new XAttribute("node", node),
                            new XAttribute("mod", mod),
                            new XAttribute("point", point)
                        )
                    );
                }
            }
        );

        if (response is null)
            return null;

        return InjectedAtNodetypeParse("3", "var_output", response);
    }

    /// <summary>
    /// The items of a list in a response. The conversion from XML only makes an array of an element that
    /// repeats, so a list with one item arrives as a single object.
    /// </summary>
    private static IEnumerable<JsonObject> GetItems(string subKey, JsonNode data) =>
        AsItems(data["resp"]?.AsObject()[subKey]);

    private static IEnumerable<JsonObject> AsItems(JsonNode? list) => list switch
    {
        JsonArray items => items.OfType<JsonObject>(),
        JsonObject item => [item],
        _ => []
    };

    private JsonObject InjectedNodetypeParse(string nodeType, string subKey, JsonNode data)
    {
        var root = new JsonObject();
        var dataArray = new JsonArray();

        foreach (var entry in GetItems(subKey, data))
        {
            var node = entry["node"]?.GetValue<string>() ?? "?";
            var mod = entry["mod"]?.GetValue<string>() ?? "?";
            var point = entry["point"]?.GetValue<string>() ?? "?";

            var normalized = NormalizerService.Normalize(entry);

            var obj = new JsonObject
            {
                ["device_key"] = $"nt{nodeType}:n{node}:m{mod}:p{point}",
                ["data"] = normalized.DeepClone()
            };

            dataArray.Add(obj);
        }

        root["data"] = dataArray;
        return root;
    }

    private JsonObject BareParse(string deviceKey, JsonNode data)
    {
        var jsonResponse = data["resp"]?.AsObject() ?? [];
        var normalized = NormalizerService.Normalize(jsonResponse);

        var obj = new JsonObject
        {
            ["device_key"] = deviceKey,
            ["data"] = normalized.DeepClone()
        };

        var root = new JsonObject
        {
            ["data"] = new JsonArray(obj)
        };
        return root;
    }

    private JsonObject AtParse(string subKey, JsonNode data)
    {
        var root = new JsonObject();
        var dataArray = new JsonArray();

        foreach (var entry in GetItems(subKey, data))
        {
            var nodeType = entry["@nodetype"]?.GetValue<string>() ?? "?";
            var node = entry["@node"]?.GetValue<string>() ?? "?";
            var mod = entry["@mod"]?.GetValue<string>() ?? "?";
            var point = entry["@point"]?.GetValue<string>() ?? "?";

            var normalized = NormalizerService.Normalize(entry);

            var obj = new JsonObject
            {
                ["device_key"] = $"nt{nodeType}:n{node}:m{mod}:p{point}",
                ["data"] = normalized.DeepClone()
            };

            dataArray.Add(obj);
        }

        root["data"] = dataArray;
        return root;
    }

    private JsonObject SingleAtParse(string subKey, string atKey, JsonNode data)
    {
        var root = new JsonObject();
        var dataArray = new JsonArray();

        foreach (var entry in GetItems(subKey, data))
        {
            var atVal = entry[atKey]?.GetValue<string>() ?? "?";

            var normalized = NormalizerService.Normalize(entry);

            var obj = new JsonObject
            {
                ["device_key"] = $"{atKey}{atVal}",
                ["data"] = normalized.DeepClone()
            };

            dataArray.Add(obj);
        }

        root["data"] = dataArray;
        return root;
    }

    private JsonObject InjectedAtNodetypeParse(string nodeType, string subKey, JsonNode data)
    {
        var root = new JsonObject();
        var dataArray = new JsonArray();

        foreach (var entry in GetItems(subKey, data))
        {
            var node = entry["@node"]?.GetValue<string>() ?? "?";
            var mod = entry["@mod"]?.GetValue<string>() ?? "?";
            var point = entry["@point"]?.GetValue<string>() ?? "?";

            var normalized = NormalizerService.Normalize(entry);

            var obj = new JsonObject
            {
                ["device_key"] = $"nt{nodeType}:n{node}:m{mod}:p{point}",
                ["data"] = normalized.DeepClone()
            };

            dataArray.Add(obj);
        }

        root["data"] = dataArray;
        return root;
    }
}