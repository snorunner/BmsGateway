using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// Where the 255 and 355 differ from the 800. The answers have the structure of real ones from firmware R02.246,
/// R02.171, R02.155, G03.109 and 2.045, with invented names and values.
/// </summary>
public sealed class DanfossLegacyTests
{
    // Two circuits without a sensor, and a compressor with the address of an input.
    private const string TwoRacks = """
        <resp error="0">
          <device nodetype="255" combo="27" comboindex="0" node="0" mod="0" point="0"><name>Rack A</name><type>RACK_ONLY</type><rack_id num_suction="1">1</rack_id></device>
          <device nodetype="255" combo="1" comboindex="0" node="1" mod="1" point="21" rack_id="1"><name>Condenser A</name><type>COND</type></device>
          <device nodetype="2" combo="26" comboindex="0" node="1" mod="1" point="21"><name>Suction A</name><type>RACK</type></device>
          <device nodetype="0" combo="28" comboindex="0" node="1" mod="0" point="5"><name>Compressor A1</name><type>COMPRESSOR</type></device>
          <device nodetype="2" combo="5" comboindex="0" node="0" mod="0" point="0"><name>Case 1</name><type>EVAPIO</type></device>
          <device nodetype="2" combo="5" comboindex="1" node="0" mod="0" point="0"><name>Case 2</name><type>EVAPIO</type></device>
          <device nodetype="255" combo="27" comboindex="1" node="0" mod="0" point="0"><name>Rack B</name><type>RACK_ONLY</type><rack_id num_suction="2">2</rack_id></device>
          <device nodetype="1" node="99" mod="8" point="9"><name>Demand</name><type>RO</type></device>
        </resp>
        """;

    // The racks of version G03.109, which numbers suction groups across the whole controller.
    private const string WebInterfaceRacks = """
        <resp error="0">
          <device nodetype="255" combo="27" comboindex="0" arg1="1"><name>Rack A</name><type>RACK</type></device>
          <device nodetype="2" combo="2" comboindex="0" node="2" mod="0" point="1" arg1="1" arg2="1"><name>Low</name><type>RACK</type></device>
          <device nodetype="2" combo="5" comboindex="3" node="4" mod="0" point="1" arg1="1" arg2="1" arg3="1" arg4="1"><name>Case 1</name><type>EVAPIO</type></device>
          <device nodetype="2" combo="5" comboindex="3" node="4" mod="0" point="2" arg1="1" arg2="2" arg3="1" arg4="1"><name>Case 2</name><type>EVAPIO</type></device>
          <device nodetype="2" combo="2" comboindex="1" node="1" mod="0" point="1" arg1="2" arg2="1"><name>Medium</name><type>RACK</type></device>
          <device nodetype="2" combo="2" comboindex="2" node="3" mod="0" point="1" arg1="3" arg2="2"><name>Other</name><type>RACK</type></device>
        </resp>
        """;

    private const string Unknown = """<resp error="11">Error: Undefined Command</resp>""";

    [Fact]
    public async Task Every_part_of_a_rack_is_stored_under_its_own_key()
    {
        using var controller = Create(("read_devices", TwoRacks), ("read_inputs",
            "<resp><input><name>Door</name><node>1</node><mod>0</mod><point>5</point></input></resp>"));

        await PollTwiceAsync(controller);

        Assert.Equal(
            [
                "equipment:COMPRESSOR:0 Compressor A1", "equipment:COND:0 Condenser A",
                "equipment:EVAPIO:0 Case 1", "equipment:EVAPIO:1 Case 2",
                "equipment:RACK:0 Suction A", "equipment:RACK_ONLY:0 Rack A", "equipment:RACK_ONLY:1 Rack B",
                "nt0:n1:m0:p5 Door", "nt1:n99:m8:p9 Demand"
            ],
            await GetStoredAsync(controller, "name"));
    }

    [Fact]
    public async Task Racks_are_read_by_the_numbers_in_the_device_list()
    {
        using var controller = Create(("read_devices", TwoRacks));

        await PollTwiceAsync(controller);

        Assert.Equal(["1", "2"], Ids(controller, "read_condenser", "rack_id"));
        Assert.Equal(["1/1", "2/1", "2/2"], Ids(controller, "read_suction_group", "rack_id", "suction_id"));
        Assert.Equal(
            ["1/1/1", "1/1/2", "2/1/1", "2/1/2", "2/2/1", "2/2/2"],
            Ids(controller, "read_circuit", "rack_id", "suction_id", "circuit_id"));
    }

    [Fact]
    public async Task The_web_interface_list_is_not_requested_without_need()
    {
        using var listed = Create(("read_devices", TwoRacks), ("read_units", "<resp><refrig>2</refrig></resp>"));
        using var none = Create(("read_devices", "<resp><total>0</total></resp>"), ("read_units", "<resp><refrig>0</refrig></resp>"));
        using var unknown = Create(("read_devices", "<resp><total>0</total></resp>"));

        await Task.WhenAll(PollTwiceAsync(listed), PollTwiceAsync(none), PollTwiceAsync(unknown));

        Assert.All([listed, none, unknown], controller =>
            Assert.DoesNotContain(controller.Requests("read_devices"), r => r.Contains("storeview_only")));
    }

    [Fact]
    public async Task Racks_that_are_missing_from_the_list_come_from_the_web_interface_list()
    {
        using var controller = new FakeController(ControllerType.DanfossLegacy)
        {
            AnswerTo = (command, content) => command == "read_devices" && content.Contains("storeview_only")
                ? WebInterfaceRacks
                : null
        };
        controller.Answers["read_units"] = "<resp><refrig>3</refrig></resp>";
        controller.Answers["read_devices"] =
            """<resp><device nodetype="2" node="4" mod="0" point="1"><name>Case 1</name><type>Monitoring</type></device></resp>""";

        await PollTwiceAsync(controller);

        Assert.Equal(["1", "2"], Ids(controller, "read_condenser", "rack_id"));
        Assert.Equal(["1/1", "1/2", "2/1"], Ids(controller, "read_suction_group", "rack_id", "suction_id"));
        Assert.Equal(
            [
                "equipment:EVAPIO:nt2:1-1-1-1 Case 1", "equipment:EVAPIO:nt2:1-2-1-1 Case 2",
                "equipment:RACK:nt255:1 Rack A",
                "equipment:RACK:nt2:1-1 Low", "equipment:RACK:nt2:2-1 Medium", "equipment:RACK:nt2:3-2 Other",
                "nt2:n4:m0:p1 Case 1"
            ],
            await GetStoredAsync(controller, "name"));

        // Every 15 minutes, while the suction groups are still found after that.
        await controller.PollAsync(TimeSpan.FromHours(3));
        Assert.InRange(controller.Requests("read_devices").Count(r => r.Contains("storeview_only")), 11, 14);
        Assert.Equal(6, controller.Count("read_suction_group"));
    }

    [Theory]
    [InlineData("ahindex")] // 255
    [InlineData("arg1")] // 355
    public async Task Air_handlers_are_read_by_their_number(string attribute)
    {
        // Neither has an address.
        using var controller = Create(("read_hvac", $"""
            <resp>
              <device nodetype="2" {attribute}="2" node="0" mod="0" point="0" value="70.1"><name>Sales</name></device>
              <device nodetype="2" {attribute}="5" node="0" mod="0" point="0" value="68.0"><name>Office</name></device>
            </resp>
            """));
        controller.AnswerTo = (command, content) => command == "read_hvac_unit"
            ? $"""<resp ahindex="9" error="0"><status>Status {XElement.Parse(content).Attribute("ahindex")?.Value}</status></resp>"""
            : null;

        await PollTwiceAsync(controller);

        Assert.Equal(["2", "5"], Ids(controller, "read_hvac_unit", "ahindex").Distinct());
        Assert.Equal(["2", "5"], Ids(controller, "read_hvac_service", "ahindex").Distinct());
        Assert.Equal(["hvac:2 Sales", "hvac:5 Office"], await GetStoredAsync(controller, "name"));
        Assert.Equal(["hvac:2 Status 2", "hvac:5 Status 5"], await GetStoredAsync(controller, "status"));
    }

    [Fact]
    public async Task Lighting_zones_and_unconnected_relays_are_stored_separately()
    {
        using var controller = Create(("read_lighting", """
            <resp>
              <device nodetype="255" comboindex="0" node="0" mod="0" point="0"><name>Sales</name><index>1</index><type>ZONE</type></device>
              <device nodetype="1" comboindex="0" node="2" mod="0" point="1"><name>Relay1</name><index>1</index><type>LIGHTING</type></device>
              <device nodetype="255" comboindex="1" node="0" mod="0" point="0"><name>Canopy</name><index>2</index><type>ZONE</type></device>
              <device nodetype="1" comboindex="1" node="0" mod="0" point="0"><name>Relay2</name><index>2</index><type>LIGHTING</type></device>
              <device nodetype="1" comboindex="2" node="0" mod="0" point="0"><name>Relay3</name><index>2</index><type>LIGHTING</type></device>
            </resp>
            """));
        controller.AnswerTo = (command, content) => command == "read_lighting_zone"
            ? $"""<resp error="0"><zone name="Details {XElement.Parse(content).Attribute("index")?.Value}" /></resp>"""
            : null;

        await PollTwiceAsync(controller);

        Assert.Equal(
            ["lighting:relay1 Relay2", "lighting:relay2 Relay3", "lighting:zone1 Sales", "lighting:zone2 Canopy", "nt1:n2:m0:p1 Relay1"],
            await GetStoredAsync(controller, "name"));
        Assert.Equal(
            [
                "lighting:relay1 Details 2", "lighting:relay2 Details 2", "lighting:zone1 Details 1",
                "lighting:zone2 Details 2", "nt1:n2:m0:p1 Details 1"
            ],
            await GetStoredAsync(controller, "zone__@name"));
    }

    [Fact]
    public async Task Points_are_requested_in_parts_and_without_valid_only()
    {
        const int count = 101; // The limit is 100. Not taken from the client, so that raising it there is noticed.
        var list = string.Concat(Enumerable.Range(1, count)
            .Select(i => $"<sensor><node>1</node><mod>0</mod><point>{i}</point></sensor>"));
        using var controller = Create(("read_sensors", $"<resp>{list}</resp>"));

        await PollTwiceAsync(controller);

        var requests = controller.Requests("read_sensor").Select(XElement.Parse).Take(2).ToList();
        Assert.Equal([count - 1, 1], requests.Select(r => r.Elements("sensor").Count()));
        Assert.All(requests, r => Assert.Null(r.Attribute("valid_only")));
        Assert.Equal(count, requests.SelectMany(r => r.Elements()).Select(e => e.Attribute("point")!.Value).Distinct().Count());
        Assert.Equal(0, controller.Count("read_input")); // Nothing to ask for.
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("latin1")]
    public async Task The_degree_sign_is_read_in_both_encodings(string encoding)
    {
        using var controller = new FakeController(ControllerType.DanfossLegacy) { AnswerEncoding = Encoding.GetEncoding(encoding) };
        controller.Answers["read_sensor"] =
            """<?xml version="1.0" encoding="UTF-8"?><resp><sensor node="1" mod="1" point="1" name="Zone">70.5 °F</sensor></resp>""";

        await PollTwiceAsync(controller);

        Assert.Equal(["nt2:n1:m1:p1 70.5 °F"], await GetStoredAsync(controller, "#text"));
    }

    [Fact]
    public async Task A_command_that_the_firmware_does_not_know_is_tried_once_a_day()
    {
        string[] missing = ["read_system_status", "read_hvac", "read_lighting", "read_meters"];
        using var controller = Create([.. missing.Select(command => (command, Unknown))]);

        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromHours(23));
        Assert.True(controller.Count("read_sensor") > 100);
        Assert.All(missing, command => Assert.Equal(1, controller.Count(command)));

        // After an update of the controller.
        controller.Answers["read_hvac"] = "<resp><total>0</total></resp>";
        await controller.PollAsync(TimeSpan.FromHours(3));
        Assert.True(controller.Count("read_hvac") > 2);
        Assert.Equal(2, controller.Count("read_meters"));
    }

    [Fact]
    public async Task Active_alarms_are_read_once_an_hour()
    {
        using var controller = Create(
            ("alarm_summary", "<resp><active><ref>7</ref><ref>8</ref></active><cleared><ref>1</ref></cleared></resp>"),
            ("alarm_detail", """<resp error="0"><name>High temperature</name></resp>"""));

        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(150));

        // At 0, 60 and 120 minutes.
        Assert.Equal(["7", "7", "7", "8", "8", "8"], Ids(controller, "alarm_detail", "current"));
        Assert.Equal(
            ["alarm:ref7 High temperature", "alarm:ref8 High temperature"], await GetStoredAsync(controller, "name"));
    }

    private static FakeController Create(params (string Command, string Answer)[] answers)
    {
        var controller = new FakeController(ControllerType.DanfossLegacy);
        foreach (var (command, answer) in answers)
            controller.Answers[command] = answer;

        return controller;
    }

    private static async Task PollTwiceAsync(FakeController controller)
    {
        controller.StartPolling();
        Assert.True(await controller.PollAsync(TimeSpan.FromMinutes(10), () => controller.Count("alarm_summary") >= 3));
    }

    private static IEnumerable<string> Ids(FakeController controller, string command, params string[] attributes) =>
        controller.Requests(command)
            .Select(XElement.Parse)
            .Select(r => string.Join('/', attributes.Select(a => r.Attribute(a)?.Value)))
            .Order(StringComparer.Ordinal);

    /// <summary>The devices with a value for the data key, without the type in front of their key.</summary>
    private static async Task<IEnumerable<string>> GetStoredAsync(FakeController controller, string dataKey)
    {
        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();

        return devices.OfType<JsonObject>()
            .Where(d => d["Data"]![dataKey] is not null)
            .Select(d => $"{d["DeviceKey"]!.GetValue<string>()["DanfossLegacy:".Length..]} {d["Data"]![dataKey]}")
            .Order(StringComparer.Ordinal);
    }
}
