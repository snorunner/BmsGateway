using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Utils;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace BmsGateway.Transport.Clients;

/// <summary>
/// Reads the AK-SC 255 and 355. They answer the same commands as the 800 in <see cref="DanfossDeviceClient"/>,
/// except that they describe racks and air handlers differently, and that older firmware lacks some commands.
/// </summary>
public sealed class DanfossLegacyDeviceClient(
    ITransport<HttpRequestMessage, HttpResponseMessage> transport,
    string deviceIp,
    DbReader dbReader,
    ILogger<DanfossLegacyDeviceClient> logger,
    IRequestFailureSink failures,
    TimeProvider? timeProvider = null) : IBmsClient
{
    // The largest site that was tried answered 110 in one request.
    internal const int MaxPointsPerRequest = 100;

    private const int MaxAlarmsPerCycle = 10;
    private const string HvacKey = "hvac:";

    private readonly DanfossLegacyProtocol _protocol = new();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private List<(ClientCommand Command, RefreshSchedule Schedule)>? _lists;

    // Every active alarm, and when its text was last read.
    private Dictionary<string, DateTimeOffset> _activeAlarms = [];

    // The commands that the firmware does not know, and when it said so.
    private readonly Dictionary<string, DateTimeOffset> _unknownCommands = [];

    // Whether the racks are only in the list for the web interface.
    private bool _racksNeedWebInterface;
    private readonly RefreshSchedule _equipment = new(TimeSpan.FromMinutes(15), timeProvider ?? TimeProvider.System);

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;

        foreach (var (command, schedule) in _lists ??= CreateLists())
        {
            if (schedule.IsDue)
                yield return command;
        }

        foreach (var command in GetContinuousCommands())
            yield return command;
    }

    private List<(ClientCommand Command, RefreshSchedule Schedule)> CreateLists()
    {
        var lists = new List<(ClientCommand, RefreshSchedule)>();

        Add("ReadSensorsAsync", ct => ReadPointListAsync("read_sensors", "sensor", "2", ct));
        Add("ReadRelaysAsync", ct => ReadPointListAsync("read_relays", "relay", "1", ct));
        Add("ReadInputsAsync", ct => ReadPointListAsync("read_inputs", "input", "0", ct));
        Add("ReadVarOutsAsync", ct => ReadPointListAsync("read_var_outs", "var_output", "3", ct));
        var units = Add("ReadUnitsAsync", ct => ReadBareAsync("read_units", "controller", ct));
        var devices = Add("ReadDevicesAsync", ReadDevicesAsync, requires: units);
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
        if (IsKnown("read_system_status"))
            yield return new ClientCommand("ReadSystemStatusAsync", ct => ReadBareAsync("read_system_status", "system_status", ct));

        yield return new ClientCommand("AlarmSummaryAsync", AlarmSummaryAsync);

        if (_racksNeedWebInterface && _equipment.IsDue)
            yield return new ClientCommand("ReadEquipmentAsync", ReadEquipmentAsync, _equipment.Record);

        if (IsKnown("read_lighting"))
        {
            yield return new ClientCommand("ReadLightingAsync", ct => ReadItemsAsync("read_lighting", GetLightingKey, ct));
            yield return new ClientCommand("ReadLightingZoneAsync", ReadLightingZoneAsync);
        }

        if (IsKnown("read_hvac"))
        {
            yield return new ClientCommand("ReadHvacAsync", ct => ReadItemsAsync("read_hvac", GetHvacKey, ct));
            yield return new ClientCommand("ReadHvacUnitAsync", ct => ReadPerAirHandlerAsync("read_hvac_unit", ct));
            yield return new ClientCommand("ReadHvacServiceAsync", ct => ReadPerAirHandlerAsync("read_hvac_service", ct));
        }

        if (IsKnown("read_meters"))
            yield return new ClientCommand("ReadMetersAsync", ct => ReadBareAsync("read_meters", "meters", ct));

        if (GetUnreadAlarms().Any())
            yield return new ClientCommand("AlarmDetailAsync", AlarmDetailAsync);

        yield return new ClientCommand("ReadSensorAsync", ct => ReadPointsAsync("read_sensor", "sensor", "2", "ReadSensorsAsync", ct));
        yield return new ClientCommand("ReadInputAsync", ct => ReadPointsAsync("read_input", "input", "0", "ReadInputsAsync", ct));
        yield return new ClientCommand("ReadRelayAsync", ct => ReadPointsAsync("read_relay", "relay", "1", "ReadRelaysAsync", ct));
        yield return new ClientCommand("ReadVarOutAsync", ct => ReadPointsAsync("read_var_out", "var_output", "3", "ReadVarOutsAsync", ct));
    }

    /// <summary>
    /// Whether to send a command in every cycle. One that the firmware does not know is only tried again after a
    /// day, in case the controller was updated.
    /// </summary>
    private bool IsKnown(string action) =>
        !_unknownCommands.TryGetValue(action, out var refusedAt)
        || _timeProvider.GetUtcNow() - refusedAt >= TimeSpan.FromDays(1);

    private async Task<JsonNode?> SendCommandAsync(
        string action,
        CancellationToken ct,
        IDictionary<string, string>? extraParams = null,
        Action<XElement>? modifyXml = null)
    {
        var result = await transport.SendAsync(_protocol.CreateRequest(action, extraParams, modifyXml), ct);
        var response = (await _protocol.ParseResponseAsync(result, ct)).GetValueOrReport(logger, failures, deviceIp, action);

        if (response is not null)
        {
            if (DanfossLegacyProtocol.IsUnknownCommand(response))
                _unknownCommands[action] = _timeProvider.GetUtcNow();
            else
                _unknownCommands.Remove(action);
        }

        return response;
    }

    /// <summary>Stores a whole answer as one device.</summary>
    private async Task<JsonNode?> ReadBareAsync(string action, string deviceKey, CancellationToken ct)
    {
        var response = await SendCommandAsync(action, ct);
        return response is null ? null : Wrap([ToBareDevice(deviceKey, response)]);
    }

    /// <summary>Stores every item of a list of devices under a key of its own.</summary>
    private async Task<JsonNode?> ReadItemsAsync(string action, Func<JsonObject, string> getKey, CancellationToken ct)
    {
        var response = await SendCommandAsync(action, ct);
        return response is null
            ? null
            : Wrap(GetItems("device", response).Select(entry => ToDevice(getKey(entry), entry)));
    }

    /// <summary>
    /// Reads the device list. Version G03.109 leaves its racks out of it, and only lists them for the web interface.
    /// Most other versions refuse that request, so it is only sent if the controller counts racks but lists none.
    /// </summary>
    private async Task<JsonNode?> ReadDevicesAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_devices", ct);
        if (response is null)
            return null;

        var entries = GetItems("device", response).ToList();
        var devices = entries.Select(entry => ToDevice(GetDeviceKey(entry), entry)).ToList();

        var controller = (await GetStoredAsync("ReadUnitsAsync", ct)).Select(row => Text(row.Data, "refrig"));
        _racksNeedWebInterface = entries.All(entry => entry["rack_id"] is null)
            && controller.Any(count => int.TryParse(count, out var racks) && racks > 0);

        if (_racksNeedWebInterface)
        {
            // Without these, the suction groups would not be read until this list is due again.
            if (await ReadWebInterfaceDevicesAsync(ct) is not { } equipment)
                return null;

            _equipment.Record(stored: true);
            devices.AddRange(equipment);
        }

        return Wrap(devices);
    }

    private async Task<JsonNode?> ReadEquipmentAsync(CancellationToken ct) =>
        await ReadWebInterfaceDevicesAsync(ct) is { } equipment ? Wrap(equipment) : null;

    /// <summary>The racks with their pressures, circuits and defrost schedules, as on the 800.</summary>
    private async Task<IEnumerable<JsonObject>?> ReadWebInterfaceDevicesAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("read_devices", ct, new Dictionary<string, string>
        {
            ["storeview_only"] = "1",
            ["version"] = "C"
        });

        return response is null
            ? null
            : GetItems("device", response).Select(entry => ToDevice(GetEquipmentKey(entry), entry));
    }

    /// <summary>As on the 800. In this list, not even the number per type is unique.</summary>
    private static string GetEquipmentKey(JsonObject entry)
    {
        var numbers = new[] { "@arg1", "@arg2", "@arg3", "@arg4" }.Select(name => Text(entry, name)).OfType<string>();
        return $"equipment:{Text(entry, "type") ?? "?"}:nt{Text(entry, "@nodetype") ?? "?"}:{string.Join('-', numbers)}";
    }

    /// <summary>
    /// The parts of a rack are numbered per type. Their address does not identify them: it is 0-0-0 for the rack
    /// and for every circuit without a sensor, and compressors can have the address of an input. Everything else
    /// has a real address, and gets the key that it also has in the list of points.
    /// </summary>
    private static string GetDeviceKey(JsonObject entry) =>
        Text(entry, "@comboindex") is { Length: > 0 } index
            ? $"equipment:{Text(entry, "type") ?? "?"}:{index}"
            : GetAddressKey(entry);

    /// <summary>
    /// As on the 800: zones have no address, and all breakers have the address of their panel. Relays that are
    /// not connected have no address either.
    /// </summary>
    private static string GetLightingKey(JsonObject entry) => (Text(entry, "type"), Text(entry, "@nodetype")) switch
    {
        ("LIGHTING", "1") when GetAddressKey(entry) == "nt1:n0:m0:p0" =>
            $"lighting:relay{Text(entry, "@comboindex") ?? "?"}",
        ("ZONE", _) => $"lighting:zone{Text(entry, "index") ?? "?"}",
        ("PANEL", _) => $"lighting:panel{Text(entry, "@node") ?? "?"}",
        ("LIGHTING", "7") => $"lighting:breaker{Text(entry, "@comboindex") ?? "?"}",
        _ => GetAddressKey(entry)
    };

    /// <summary>The number that the other HVAC commands want. The 255 calls it ahindex and the 355 arg1.</summary>
    private static string GetHvacKey(JsonObject entry) =>
        $"{HvacKey}{Text(entry, "@ahindex") ?? Text(entry, "@arg1") ?? "?"}";

    private static string GetAddressKey(JsonObject entry) =>
        GetPointKey(Text(entry, "@nodetype"), Text(entry, "@node"), Text(entry, "@mod"), Text(entry, "@point"));

    private static string GetPointKey(string? nodeType, string? node, string? mod, string? point) =>
        $"nt{nodeType ?? "?"}:n{node ?? "?"}:m{mod ?? "?"}:p{point ?? "?"}";

    private async Task<JsonNode?> ReadPointListAsync(string action, string element, string nodeType, CancellationToken ct)
    {
        var response = await SendCommandAsync(action, ct);
        return response is null
            ? null
            : Wrap(GetItems(element, response).Select(entry => ToDevice(
                GetPointKey(nodeType, Text(entry, "node"), Text(entry, "mod"), Text(entry, "point")), entry)));
    }

    /// <summary>
    /// Reads the values of all points in a stored list. Unlike for the 800, without <c>valid_only</c>, which old
    /// firmware refuses with error 2.
    /// </summary>
    private async Task<JsonNode?> ReadPointsAsync(
        string action, string element, string nodeType, string listSource, CancellationToken ct)
    {
        var points = (await GetStoredAsync(listSource, ct))
            .Select(row => (Node: Text(row.Data, "node"), Mod: Text(row.Data, "mod"), Point: Text(row.Data, "point")))
            .Where(p => !string.IsNullOrEmpty(p.Node) && !string.IsNullOrEmpty(p.Mod) && !string.IsNullOrEmpty(p.Point))
            .ToList();

        return await ReadEachAsync(points.Chunk(MaxPointsPerRequest), async chunk =>
        {
            var response = await SendCommandAsync(action, ct, modifyXml: command => command.Add(
                chunk.Select(p => new XElement(element,
                    new XAttribute("node", p.Node!),
                    new XAttribute("mod", p.Mod!),
                    new XAttribute("point", p.Point!)))));

            return response is null
                ? null
                : GetItems(element, response).Select(entry => ToDevice(
                    GetPointKey(nodeType, Text(entry, "@node"), Text(entry, "@mod"), Text(entry, "@point")), entry));
        });
    }

    private async Task<JsonNode?> ReadPerAirHandlerAsync(string action, CancellationToken ct)
    {
        // The number comes from the key, because the answers overwrite the attribute that contains it.
        var numbers = (await GetStoredAsync("ReadHvacAsync", ct))
            .Where(row => row.Key.StartsWith(HvacKey))
            .Select(row => row.Key[HvacKey.Length..]);

        return await ReadEachAsync(numbers, async number =>
        {
            var response = await SendCommandAsync(action, ct, new Dictionary<string, string> { ["ahindex"] = number });
            return response is null ? null : [ToBareDevice(HvacKey + number, response)];
        });
    }

    /// <summary>
    /// Reads the schedule and running hours of each zone once, however many relays it has, and stores them with the
    /// zone and with each of its relays.
    /// </summary>
    private async Task<JsonNode?> ReadLightingZoneAsync(CancellationToken ct)
    {
        var zones = (await GetStoredAsync("ReadLightingAsync", ct))
            .Where(row => !string.IsNullOrEmpty(Text(row.Data, "index")))
            .GroupBy(row => Text(row.Data, "index")!, row => row.Key);

        return await ReadEachAsync(zones, async zone =>
        {
            var response = await SendCommandAsync(
                "read_lighting_zone", ct, new Dictionary<string, string> { ["index"] = zone.Key });
            return response is null ? null : zone.Select(key => ToBareDevice(key, response));
        });
    }

    private async Task<JsonNode?> ReadSuctionGroupAsync(CancellationToken ct)
    {
        var groups = (await GetRacksAsync(ct)).SelectMany(rack =>
            Enumerable.Range(1, rack.SuctionGroups).Select(group => (Rack: rack.Id, Group: group.ToString())));

        return await ReadEachAsync(groups, async id =>
        {
            var response = await SendCommandAsync("read_suction_group", ct,
                new Dictionary<string, string> { ["rack_id"] = id.Rack, ["suction_id"] = id.Group });
            return response is null ? null : [ToBareDevice($"SuctionGroup:suctId{id.Group}:rackId{id.Rack}", response)];
        });
    }

    private async Task<JsonNode?> ReadCondenserAsync(CancellationToken ct)
    {
        return await ReadEachAsync(await GetRacksAsync(ct), async rack =>
        {
            var response = await SendCommandAsync(
                "read_condenser", ct, new Dictionary<string, string> { ["rack_id"] = rack.Id });
            return response is null ? null : [ToBareDevice($"condenser:rackId{rack.Id}", response)];
        });
    }

    private async Task<JsonNode?> ReadCircuitAsync(CancellationToken ct)
    {
        var circuits = (await GetStoredAsync("ReadSuctionGroupAsync", ct))
            .Select(row => (
                Rack: Text(row.Data, "@rack_id"),
                Group: Text(row.Data, "@suction_id"),
                Count: int.TryParse(Text(row.Data, "num_circuits"), out var count) ? count : 0))
            .Where(g => !string.IsNullOrEmpty(g.Rack) && !string.IsNullOrEmpty(g.Group) && g.Count > 0)
            .SelectMany(g => Enumerable.Range(1, g.Count)
                .Select(number => (Rack: g.Rack!, Group: g.Group!, Number: number.ToString())));

        return await ReadEachAsync(circuits, async id =>
        {
            var response = await SendCommandAsync("read_circuit", ct, new Dictionary<string, string>
            {
                ["rack_id"] = id.Rack,
                ["suction_id"] = id.Group,
                ["circuit_id"] = id.Number
            });

            return response is null
                ? null
                : [ToBareDevice($"circuit:rackId{id.Rack}:suctId{id.Group}:circId{id.Number}", response)];
        });
    }

    /// <summary>
    /// The racks in the device list. Each contains its number and how many suction groups it has, as in
    /// <c>&lt;rack_id num_suction="2"&gt;1&lt;/rack_id&gt;</c>. In the list for the web interface, each suction group
    /// has its number on the whole controller in arg1 and the rack in arg2. The commands want its position on the
    /// rack instead, starting at 1, and answer anything else with error 39.
    /// </summary>
    private async Task<List<(string Id, int SuctionGroups)>> GetRacksAsync(CancellationToken ct)
    {
        var devices = await GetStoredAsync("ReadDevicesAsync", ct);
        if (_racksNeedWebInterface)
            devices.AddRange(await GetStoredAsync("ReadEquipmentAsync", ct)); // The same devices, once read again.

        var racks = devices
            .Select(row => (
                Id: Text(row.Data, "rack_id__#text"),
                SuctionGroups: int.TryParse(Text(row.Data, "rack_id__@num_suction"), out var count) ? count : 0));

        var webInterfaceRacks = devices
            .Where(row => Text(row.Data, "type") == "RACK" && Text(row.Data, "@nodetype") == "2")
            .Where(row => row.Key.StartsWith("equipment:RACK:nt"))
            .DistinctBy(row => row.Key)
            .GroupBy(row => Text(row.Data, "@arg2"))
            .Select(rack => (Id: rack.Key, SuctionGroups: rack.Count()));

        return [.. racks.Concat(webInterfaceRacks)
            .Where(rack => !string.IsNullOrEmpty(rack.Id))
            .Select(rack => (rack.Id!, rack.SuctionGroups))];
    }
    private async Task<JsonNode?> AlarmSummaryAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("alarm_summary", ct);
        if (response is null)
            return null;

        // Kept here because the database also contains alarms that are no longer active.
        if (response["resp"] is JsonObject answer && answer["active"] is JsonObject active)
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

        return Wrap([ToBareDevice("alarm_summary", response)]);
    }

    /// <summary>
    /// Reads the text of the active alarms. It hardly changes, so each alarm is only read again after an hour,
    /// and a long list is divided over several cycles.
    /// </summary>
    private Task<JsonNode?> AlarmDetailAsync(CancellationToken ct) =>
        ReadEachAsync(GetUnreadAlarms().Take(MaxAlarmsPerCycle).ToList(), async alarm =>
        {
            var response = await SendCommandAsync("alarm_detail", ct, new Dictionary<string, string>
            {
                ["current"] = alarm,
                ["only"] = "any",
                ["expanded"] = "2",
                ["date_format"] = "2",
                ["time_format"] = "1"
            });

            if (response is null)
                return null;

            _activeAlarms[alarm] = _timeProvider.GetUtcNow();
            return [ToBareDevice($"alarm:ref{alarm}", response)];
        });

    private IEnumerable<string> GetUnreadAlarms() => _activeAlarms
        .Where(alarm => _timeProvider.GetUtcNow() - alarm.Value >= TimeSpan.FromHours(1))
        .Select(alarm => alarm.Key);

    /// <summary>
    /// Sends one command for each item, after each other. Null, which means failure, if there were items and none
    /// was answered.
    /// </summary>
    private static async Task<JsonNode?> ReadEachAsync<T>(
        IEnumerable<T> items, Func<T, Task<IEnumerable<JsonObject>?>> readAsync)
    {
        var devices = new List<JsonObject>();
        var requested = 0;
        var answered = 0;

        foreach (var item in items)
        {
            requested++;
            if (await readAsync(item) is not { } found)
                continue;

            answered++;
            devices.AddRange(found);
        }

        return requested > 0 && answered == 0 ? null : Wrap(devices);
    }

    /// <summary>What a command stored earlier, with the keys as this client made them.</summary>
    private async Task<List<(string Key, JsonObject Data)>> GetStoredAsync(string source, CancellationToken ct)
    {
        var rows = await dbReader.GetHotRowsAsJsonAsync(ip: deviceIp, source: source, ct);

        // The handler puts the device type in front of the key.
        return [.. rows.OfType<JsonObject>()
            .Select(row => (Key: Text(row, "DeviceKey") ?? "", Data: row["Data"] as JsonObject ?? []))
            .Select(row => (row.Key[(row.Key.IndexOf(':') + 1)..], row.Data))];
    }

    /// <summary>
    /// The items of a list in a response. The conversion from XML only makes an array of an element that
    /// repeats, so a list with one item arrives as a single object.
    /// </summary>
    private static IEnumerable<JsonObject> GetItems(string element, JsonNode response) =>
        (response["resp"] as JsonObject)?[element] switch
        {
            JsonArray items => items.OfType<JsonObject>(),
            JsonObject item => [item],
            _ => []
        };

    private static string? Text(JsonObject entry, string name) =>
        entry[name] is JsonValue value ? value.ToString() : null;

    private static JsonObject ToDevice(string key, JsonObject entry) => new()
    {
        ["device_key"] = key,
        ["data"] = NormalizerService.Normalize(entry)
    };

    private static JsonObject ToBareDevice(string key, JsonNode response) =>
        ToDevice(key, response["resp"] as JsonObject ?? []);

    private static JsonNode Wrap(IEnumerable<JsonObject> devices) =>
        new JsonObject { ["data"] = new JsonArray([.. devices]) };
}
