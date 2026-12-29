using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>Drives on the field bus have parameters that depend on the model, so the controller is asked for them first.</summary>
public sealed class DanfossDriveTests
{
    private const string Units = "<resp><drives>1</drives></resp>";

    private const string Devices = """
        <resp>
          <device nodetype="16" node="31" mod="0" point="0" device_id="FC-103_031x" rack_id="1" suction_id="1"><name>Cond 1 VFD</name><type>DRIVE</type></device>
          <device nodetype="2" node="1" mod="1" point="1" rack_id="1" suction_id="1"><name>Case</name><type>EVAPIO</type></device>
        </resp>
        """;

    private const string Parameters = """
        <resp><parms count="3" total="3">
          <parm cid="1" vid="1" name="0-01 Language" rw="W" type="C"></parm>
          <parm cid="428" vid="1" name="16-10 Power" rw="R" type="F"></parm>
          <parm cid="461" vid="2" name="16-61 Term 53 Sw Set" rw="R" type="C"></parm>
        </parms></resp>
        """;

    private const string Values = """
        <resp>
          <val nodetype="16" node="31" cid="428" vid="1" name="16-10 Power" error="0" parval="0.9" units="kw">    0.95kW</val>
          <val nodetype="16" node="31" cid="461" vid="2" name="16-61 Term 53 Sw Set" error="0" parval="1" units="">Voltage</val>
          <val nodetype="16" node="31" cid="999" vid="1" name="Broken" error="10" parval="0" units="">0</val>
        </resp>
        """;

    [Fact]
    public async Task Values_are_stored_under_the_name_of_the_parameter()
    {
        using var controller = await PollAsync();

        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();
        var data = Assert.Single(devices, d => d!["DeviceKey"]!.GetValue<string>() == "Danfoss:nt16:n31:m0:p0")!["Data"]!;

        Assert.Equal("Cond 1 VFD", data["name"]?.GetValue<string>());
        Assert.Equal("0.95kW", data["16-10 Power"]?.GetValue<string>());
        Assert.Equal("0.9", data["16-10 Power__parval"]?.GetValue<string>());
        Assert.Equal("kw", data["16-10 Power__units"]?.GetValue<string>());
        Assert.Equal("Voltage", data["16-61 Term 53 Sw Set"]?.GetValue<string>());
        Assert.Null(data["Broken"]);
    }

    [Fact]
    public async Task Only_parameters_that_cannot_be_changed_are_requested()
    {
        using var controller = await PollAsync();

        var requests = controller.Requests("read_val");
        Assert.NotEmpty(requests);
        Assert.All(requests, r => Assert.Equal(["16/31/428/1", "16/31/461/2"], RequestedValues(r)));
    }

    [Fact]
    public async Task The_parameters_of_a_model_are_requested_once_a_day()
    {
        using var controller = await PollAsync();
        var cycle = TimeSpan.FromMinutes(30);
        await controller.PollAsync(TimeSpan.FromHours(23), timePerCycle: cycle);

        var request = XElement.Parse(Assert.Single(controller.Requests("read_parm_info")));
        Assert.Equal("FC-103_031x", request.Attribute("device_id")?.Value);
        Assert.True(controller.Count("read_val") > 10);

        await controller.PollAsync(TimeSpan.FromHours(2), timePerCycle: cycle);
        Assert.Equal(2, controller.Count("read_parm_info"));
    }

    [Fact]
    public async Task Failing_parameters_are_not_requested_every_cycle()
    {
        using var controller = Create();
        controller.Fails = command => command == "read_parm_info";
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromHours(1));

        Assert.InRange(controller.Count("read_parm_info"), 2, 3); // At 0, 10 and 30 minutes.
        Assert.Equal(0, controller.Count("read_val"));
    }

    [Fact]
    public async Task At_most_100_values_are_requested_at_a_time()
    {
        using var controller = Create();
        controller.Answers["read_parm_info"] = new XElement("resp", new XElement("parms",
            Enumerable.Range(1, 120).Select(i => new XElement("parm",
                new XAttribute("cid", i), new XAttribute("vid", 1), new XAttribute("name", $"P{i}"), new XAttribute("rw", "R"))))).ToString();
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromHours(1), () => controller.Count("read_val") >= 2);

        Assert.Equal([100, 20], controller.Requests("read_val").Take(2).Select(r => RequestedValues(r).Count()));
    }

    [Fact]
    public async Task A_controller_without_drives_gets_no_extra_requests()
    {
        using var controller = Create();
        controller.Answers["read_units"] = "<resp><drives>0</drives></resp>";
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(0, controller.Count("read_parm_info"));
        Assert.Equal(0, controller.Count("read_val"));
    }

    private static FakeController Create()
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_units"] = Units;
        controller.Answers["read_devices"] = Devices;
        controller.Answers["read_parm_info"] = Parameters;
        controller.Answers["read_val"] = Values;
        return controller;
    }

    private static async Task<FakeController> PollAsync()
    {
        var controller = Create();
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(2));
        return controller;
    }

    private static IEnumerable<string> RequestedValues(string request) =>
        XElement.Parse(request).Elements("val").Select(v =>
            string.Join('/', new[] { "nodetype", "node", "cid", "vid" }.Select(a => v.Attribute(a)?.Value)));
}
