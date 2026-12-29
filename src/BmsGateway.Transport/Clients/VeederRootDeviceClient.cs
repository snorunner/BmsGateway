using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Tcp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Transport.Clients;

/// <summary>
/// Reads the tanks, liquid sensors and alarms of a Veeder-Root console. Every report covers all tanks or
/// sensors at once, so the number of commands does not depend on the size of the site.
/// </summary>
public sealed class VeederRootDeviceClient : IBmsClient
{
    // Data is sent to Azure every 2 minutes, so reading more often would only add load.
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan ListInterval = TimeSpan.FromHours(6);

    // In the order of the manual.
    private static readonly string[] InventoryKeys =
        ["volume", "tc_volume", "ullage", "height", "water", "temperature", "water_volume"];

    private readonly ITransport<TcpRequest, byte[]> _transport;
    private readonly VeederRootProtocol _protocol;
    private readonly string _ip;
    private readonly IRequestHealth _health;
    private readonly ILogger<VeederRootDeviceClient> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly List<(ClientCommand Command, RefreshSchedule Schedule)> _lists = [];
    private readonly List<(ClientCommand Command, RefreshSchedule Schedule)> _readings = [];
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;

    public VeederRootDeviceClient(
        ITransport<TcpRequest, byte[]> transport,
        VeederRootProtocol protocol,
        string deviceIp,
        IRequestHealth health,
        ILogger<VeederRootDeviceClient>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _transport = transport;
        _protocol = protocol;
        _ip = deviceIp;
        _health = health;
        _logger = logger ?? NullLogger<VeederRootDeviceClient>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;

        AddList(VeederRootReport.SoftwareVersion, data =>
            [Device("system", new() { ["software"] = VeederRootParser.ParseSoftwareVersion(data) })]);
        AddList(VeederRootReport.Units, data =>
            [Device("system", new() { ["units"] = VeederRootParser.ParseUnits(data) })]);
        AddList(VeederRootReport.TankLabels, data =>
            VeederRootParser.ParseTankLabels(data).Select(t => Device($"tank{t.Tank}", new() { ["product_label"] = t.Label })));

        AddReading(VeederRootReport.TankInventory, data => VeederRootParser.ParseTankInventory(data).Select(ToDevice));
        AddReading(VeederRootReport.TankStatus, data =>
            VeederRootParser.ParseTankStatus(data).Select(t => Device($"tank{t.Tank}", new() { ["alarms"] = ToList(t.Alarms) })));
        AddReading(VeederRootReport.ActiveAlarms, data => [ToDevice(VeederRootParser.ParseActiveAlarms(data))]);
        AddReading(VeederRootReport.LiquidSensors, data =>
            VeederRootParser.ParseLiquidSensors(data).Select(s => Device($"liquidSensor{s.Sensor}", new() { ["status"] = s.Status })));
    }

    public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask; // Nothing to wait for, but the interface is asynchronous.

        var now = _timeProvider.GetUtcNow();
        if (now < _nextPoll)
            yield break;

        _nextPoll = now + PollInterval;

        foreach (var (command, schedule) in _lists.Concat(_readings))
        {
            if (schedule.IsDue)
                yield return command;
        }
    }

    /// <summary>Adds a report that rarely changes.</summary>
    private void AddList(VeederRootReport report, Func<string, IEnumerable<JsonObject>> parse)
    {
        var schedule = new RefreshSchedule(ListInterval, _timeProvider);

        _lists.Add((new ClientCommand(
            report.ToString(),
            async ct => ToResult(await ReadAsync(report, parse, ct)),
            schedule.Record), schedule));
    }

    /// <summary>
    /// Adds a report that is read every time. If the console does not know it or has nothing to report, such as
    /// a site without liquid sensors, it is requested less and less often, but at least every 6 hours.
    /// </summary>
    private void AddReading(VeederRootReport report, Func<string, IEnumerable<JsonObject>> parse)
    {
        // Only failures are recorded, so the report stays due after a success.
        var schedule = new RefreshSchedule(ListInterval, _timeProvider);

        _readings.Add((new ClientCommand(
            report.ToString(),
            async ct =>
            {
                var devices = await ReadAsync(report, parse, ct);
                if (devices is { Count: 0 })
                    schedule.Record(stored: false);

                return ToResult(devices);
            }), schedule));
    }

    /// <returns>The devices in the report, none if there is nothing to report, or null if it could not be read.</returns>
    private async Task<List<JsonObject>?> ReadAsync(
        VeederRootReport report, Func<string, IEnumerable<JsonObject>> parse, CancellationToken ct)
    {
        var result = await _transport.SendAsync(_protocol.CreateRequest(report), ct);
        if (!result.IsSuccess)
        {
            var reason = result.ErrorMessage ?? "unknown";
            _logger.LogWarning("Request {Command} to IP {IP} failed: {Reason}", report, _ip, reason);
            _health.RequestFailed(_ip, report.ToString(), reason);
            return null;
        }

        try
        {
            List<JsonObject> devices = [];
            if (VeederRootProtocol.GetData(result.Value!) is { } data)
                devices = [.. parse(data)];
            else
                _logger.LogWarning("The console does not know the report {Report}. Its software may be too old.", report);

            _health.RequestSucceeded(_ip);
            return devices;
        }
        catch (Exception e)
        {
            // The handler logs it.
            _health.RequestFailed(_ip, report.ToString(), $"The answer could not be read. {e.Message}");
            throw;
        }
    }

    private static JsonObject? ToResult(List<JsonObject>? devices) =>
        devices is null ? null : new JsonObject { ["data"] = new JsonArray([.. devices]) };

    private static JsonObject Device(string key, JsonObject data) => new() { ["device_key"] = key, ["data"] = data };

    private static JsonObject ToDevice(VeederRootTank tank)
    {
        var data = new JsonObject { ["product_code"] = tank.ProductCode.ToString() };

        foreach (var (key, value) in InventoryKeys.Zip(tank.Values))
        {
            // Rounded, because sensor noise would otherwise make every value change every time.
            if (value is { } number)
                data[key] = Math.Round(number, 2);
        }

        if (tank.Status is { } status)
        {
            data["delivery_in_progress"] = (status & 1) != 0;
            data["leak_test_in_progress"] = (status & 2) != 0;
            data["invalid_fuel_height"] = (status & 4) != 0;
        }

        return Device($"tank{tank.Number}", data);
    }

    private static JsonObject ToDevice(List<string> alarms) => Device("system", new()
    {
        ["active_alarm_count"] = alarms.Count,
        ["active_alarms"] = ToList(alarms)
    });

    /// <summary>
    /// A JSON list in one value, so that it becomes empty when the alarms clear. A row per alarm would stay
    /// behind until it expires. Sorted, because another order is not a change.
    /// </summary>
    private static string ToList(List<string> alarms) => JsonSerializer.Serialize(alarms.Order(StringComparer.Ordinal));
}
