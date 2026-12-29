using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// Lighting zones have no address, and all breakers have the address of their panel. Each must still be stored
/// separately. Zones with ordinary relays have a real address, which is also the key of the relay.
/// </summary>
public sealed class DanfossLightingTests
{
    private const string Panels = """
        <resp>
          <device nodetype="255" combo="7" comboindex="0" node="0" mod="0" point="0" arg1="1" value="On"><name>Sales</name><index>1</index><type>ZONE</type></device>
          <device nodetype="255" combo="7" comboindex="1" node="0" mod="0" point="0" arg1="2" value="Off"><name>Canopy</name><index>2</index><type>ZONE</type></device>
          <device nodetype="7" combo="10" comboindex="0" node="1" mod="0" point="0" arg1="1" arg2="1" value="On"><name>Breaker 1-02</name><type>LIGHTING</type></device>
          <device nodetype="7" combo="10" comboindex="1" node="1" mod="0" point="0" arg1="1" arg2="1" value="On"><name>Breaker 1-03</name><type>LIGHTING</type></device>
          <device nodetype="7" combo="10" comboindex="2" node="2" mod="0" point="0" arg1="2" arg2="2" value="Off"><name>Breaker 2-02</name><type>LIGHTING</type></device>
          <device nodetype="7" combo="10" comboindex="0" node="1" mod="0" point="0" arg1="1" value="1"><name>LP1</name><type>PANEL</type></device>
          <device nodetype="7" combo="10" comboindex="1" node="2" mod="0" point="0" arg1="2" value="2"><name>LP2</name><type>PANEL</type></device>
        </resp>
        """;

    // The first zone has two relays.
    private const string Relays = """
        <resp>
          <device nodetype="255" comboindex="0" node="0" mod="0" point="0" arg1="1" value="On"><name>Sales</name><index>1</index><type>ZONE</type></device>
          <device nodetype="1" comboindex="0" node="6" mod="2" point="9" arg1="1" arg2="1" value="On"><name>Relay1</name><index>1</index><type>LIGHTING</type></device>
          <device nodetype="1" comboindex="1" node="7" mod="1" point="9" arg1="1" arg2="2" value="On"><name>Relay2</name><index>1</index><type>LIGHTING</type></device>
          <device nodetype="255" comboindex="1" node="0" mod="0" point="0" arg1="2" value="Off"><name>Canopy</name><index>2</index><type>ZONE</type></device>
          <device nodetype="1" comboindex="2" node="6" mod="2" point="10" arg1="2" arg2="1" value="Off"><name>Relay1</name><index>2</index><type>LIGHTING</type></device>
        </resp>
        """;

    [Fact]
    public async Task Every_zone_panel_and_breaker_is_stored()
    {
        using var controller = await PollAsync(Panels);

        Assert.Equal(
            [
                "Danfoss:lighting:breaker0 Breaker 1-02 On",
                "Danfoss:lighting:breaker1 Breaker 1-03 On",
                "Danfoss:lighting:breaker2 Breaker 2-02 Off",
                "Danfoss:lighting:panel1 LP1 1",
                "Danfoss:lighting:panel2 LP2 2",
                "Danfoss:lighting:zone1 Sales On",
                "Danfoss:lighting:zone2 Canopy Off"
            ],
            await GetStoredAsync(controller, "name", "@value"));
    }

    [Fact]
    public async Task Relays_of_a_zone_keep_the_key_of_the_relay()
    {
        using var controller = await PollAsync(Relays);

        Assert.Equal(
            [
                "Danfoss:lighting:zone1 1 On",
                "Danfoss:lighting:zone2 2 Off",
                "Danfoss:nt1:n6:m2:p10 2 Off",
                "Danfoss:nt1:n6:m2:p9 1 On",
                "Danfoss:nt1:n7:m1:p9 1 On"
            ],
            await GetStoredAsync(controller, "index", "@value"));
    }

    [Fact]
    public async Task The_details_of_a_zone_are_stored_with_the_zone_and_its_relays()
    {
        using var controller = await PollAsync(Relays);

        Assert.Equal(
            [
                "Danfoss:lighting:zone1 Details 1",
                "Danfoss:lighting:zone2 Details 2",
                "Danfoss:nt1:n6:m2:p10 Details 2",
                "Danfoss:nt1:n6:m2:p9 Details 1",
                "Danfoss:nt1:n7:m1:p9 Details 1"
            ],
            await GetStoredAsync(controller, "zone__@name"));
    }

    [Fact]
    public async Task Each_zone_is_requested_once_per_cycle()
    {
        using var controller = await PollAsync(Relays);

        var requested = controller.Requests("read_lighting_zone")
            .Select(r => XElement.Parse(r).Attribute("index")?.Value)
            .ToList();

        // The number of relays must not matter, and the last cycle may not be finished.
        Assert.Equal(["1", "2"], requested.Take(2).Order(StringComparer.Ordinal));
        Assert.True(requested.Count <= 2 * controller.Count("read_lighting"));
    }

    private static async Task<FakeController> PollAsync(string lighting)
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_lighting"] = lighting;
        controller.AnswerTo = (command, content) => command == "read_lighting_zone"
            ? $"""<resp error="0"><zone name="Details {XElement.Parse(content).Attribute("index")?.Value}" type="PWRLK" status="On" /></resp>"""
            : null;
        controller.StartPolling();

        // The second list is only requested after the zones of the first cycle are stored.
        await controller.PollAsync(TimeSpan.FromMinutes(10), until: () => controller.Count("read_lighting") >= 2);
        return controller;
    }

    private static async Task<IEnumerable<string>> GetStoredAsync(FakeController controller, params string[] dataKeys)
    {
        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();

        return devices
            .Where(d => d!["Data"]![dataKeys[0]] is not null && d["Data"]![dataKeys[^1]] is not null)
            .Where(d => d!["DeviceKey"]!.GetValue<string>() is var key
                && (key.Contains(":lighting:") || key.Contains(":nt1:") || key.Contains(":nt7:") || key.Contains(":nt255:")))
            .Select(d => $"{d!["DeviceKey"]} {string.Join(' ', dataKeys.Select(k => d["Data"]![k]))}")
            .Order(StringComparer.Ordinal);
    }
}