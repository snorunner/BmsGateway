using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// The controller sends a more detailed device list to its own web interface, with condenser fans, their VFD
/// and compressors. A rack and its suction group can have the same numbers there, and must not be mixed up.
/// </summary>
public sealed class DanfossEquipmentTests
{
    private const string Detailed = """
        <resp>
          <device arg1="1" arg2="1" nodetype="255"><name>Rack A</name><type>RACK</type></device>
          <device arg1="1" arg2="1" nodetype="2" node="21" mod="1" point="17"><name>LT A</name><type>RACK</type>
            <compressors><dsch>157.7 psi</dsch><comp><name>Compressor A1</name><status>Off</status></comp></compressors></device>
          <device arg1="1" nodetype="2" node="12" mod="1" point="19"><name>Condenser A</name><type>COND</type>
            <fans><inv_pct>200</inv_pct><fan><name>Fan 1</name><status>On</status></fan><fan><name>Fan 2</name><status>Off</status></fan></fans></device>
          <device arg1="1" arg2="4" arg3="1" arg4="2" nodetype="2" node="20" mod="2" point="23"><name>B4a</name><type>EVAPIO</type></device>
        </resp>
        """;

    [Fact]
    public async Task Everything_in_the_detailed_list_is_stored_separately()
    {
        using var controller = Create("<refrig>1</refrig>");
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(2));

        var devices = (await controller.Database.Reader.GetHotRowsAsJsonAsync())
            .Where(d => d!["DeviceKey"]!.GetValue<string>().StartsWith("Danfoss:equipment:"))
            .ToDictionary(d => d!["DeviceKey"]!.GetValue<string>(), d => d!["Data"]!);

        Assert.Equal(
            [
                "Danfoss:equipment:COND:nt2:1", "Danfoss:equipment:EVAPIO:nt2:1-4-1-2",
                "Danfoss:equipment:RACK:nt255:1-1", "Danfoss:equipment:RACK:nt2:1-1"
            ],
            devices.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("200", devices["Danfoss:equipment:COND:nt2:1"]["fans__inv_pct"]?.GetValue<string>());
        Assert.Equal("Off", devices["Danfoss:equipment:COND:nt2:1"]["fans__fan[1]__status"]?.GetValue<string>());
        Assert.Equal("157.7 psi", devices["Danfoss:equipment:RACK:nt2:1-1"]["compressors__dsch"]?.GetValue<string>());
        Assert.Equal("Rack A", devices["Danfoss:equipment:RACK:nt255:1-1"]["name"]?.GetValue<string>());
    }

    [Fact]
    public async Task The_detailed_list_is_requested_every_15_minutes_next_to_the_normal_one()
    {
        using var controller = Create("<refrig>1</refrig>");
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(50));

        var requests = controller.Requests("read_devices").Select(XElement.Parse).ToLookup(r => r.Attribute("storeview_only")?.Value);

        Assert.Single(requests[null]);
        Assert.InRange(requests["1"].Count(), 3, 4);
        Assert.All(requests["1"], r => Assert.Equal("C", r.Attribute("version")?.Value));
    }

    [Fact]
    public async Task A_controller_without_refrigeration_gets_no_extra_request()
    {
        using var controller = Create("<refrig>0</refrig>");
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(5));

        Assert.Equal(1, controller.Count("read_devices"));
    }

    private static FakeController Create(string counts)
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_units"] = $"<resp>{counts}</resp>";
        controller.Answers["read_devices"] = Detailed;
        return controller;
    }
}
