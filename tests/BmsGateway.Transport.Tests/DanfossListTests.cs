using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// A list in a Danfoss answer is a repeated XML element, so a list with one item looks the same as a
/// single value. It must still be read as a list.
/// </summary>
public sealed class DanfossListTests
{
    // The default answers of the fake controller do not use this node.
    private const string Node = "7";

    public static TheoryData<string, string, string, bool, int> Lists()
    {
        (string Command, string Element, string NodeType, bool UsesAttributes)[] commands =
        [
            ("read_sensors", "sensor", "2", false),
            ("read_relays", "relay", "1", false),
            ("read_inputs", "input", "0", false),
            ("read_var_outs", "var_output", "3", false),
            ("read_sensor", "sensor", "2", true),
            ("read_relay", "relay", "1", true),
            ("read_input", "input", "0", true),
            ("read_var_out", "var_output", "3", true),
            ("read_devices", "device", "16", true),
            ("read_lighting", "device", "16", true),
            ("read_hvac", "device", "16", true)
        ];

        var data = new TheoryData<string, string, string, bool, int>();
        foreach (var (command, element, nodeType, usesAttributes) in commands)
        {
            for (var count = 0; count <= 2; count++)
                data.Add(command, element, nodeType, usesAttributes, count);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task Every_item_is_stored(string command, string element, string nodeType, bool usesAttributes, int count)
    {
        var points = Enumerable.Range(1, count).ToList();
        var answer = new XElement("resp", points.Select(p => Item(element, nodeType, p, usesAttributes)));

        using var controller = await PollAsync(command, answer);

        Assert.NotEqual(0, controller.Count(command));
        var devices = (await controller.Database.GetDevicesAsync()).Distinct();
        Assert.Equal(
            points.Select(p => $"Danfoss:nt{nodeType}:n{Node}:m1:p{p}"),
            devices.Where(d => d.Contains($":n{Node}:")));
    }

    /// <summary>The answers above do not depend on the request, so this looks at the requests.</summary>
    [Theory]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task Values_are_requested_for_the_points_in_the_list_of_the_same_type(ControllerType type)
    {
        (string List, string Values, string Element, int[] Points)[] commands =
        [
            ("read_sensors", "read_sensor", "sensor", [1, 2]),
            ("read_relays", "read_relay", "relay", [3]),
            ("read_inputs", "read_input", "input", [4, 5]),
            ("read_var_outs", "read_var_out", "var_output", [6])
        ];

        using var controller = new FakeController(type);
        foreach (var (list, _, element, points) in commands)
        {
            controller.Answers[list] = new XElement("resp",
                points.Select(p => Item(element, nodeType: "", p, usesAttributes: false))).ToString();
        }

        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(1));

        Assert.All(commands, c =>
        {
            var requests = controller.Requests(c.Values);
            Assert.NotEmpty(requests);
            Assert.All(requests, r => Assert.Equal(
                c.Points.Select(p => $"{Node}/1/{p}"),
                XElement.Parse(r).Elements(c.Element)
                    .Select(e => $"{e.Attribute("node")?.Value}/{e.Attribute("mod")?.Value}/{e.Attribute("point")?.Value}")
                    .Order(StringComparer.Ordinal)));
        });
    }

    [Fact]
    public async Task A_single_hvac_unit_is_requested()
    {
        using var controller = await PollAsync("read_hvac", new XElement("resp", Item("device", "16", 1, usesAttributes: true)));

        AssertOnlyFirstUnit(controller.Requests("read_hvac_unit"));
        AssertOnlyFirstUnit(controller.Requests("read_hvac_service"));
    }

    private static void AssertOnlyFirstUnit(IReadOnlyList<string> requests)
    {
        Assert.NotEmpty(requests);
        Assert.All(requests, r => Assert.Equal("1", XElement.Parse(r).Attribute("ahindex")?.Value));
    }

    private static async Task<FakeController> PollAsync(string command, XElement answer)
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_var_outs"] = "<resp><var_output><node>1</node><mod>1</mod><point>1</point></var_output></resp>";
        controller.Answers[command] = answer.ToString();
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(1));
        return controller;
    }

    private static XElement Item(string element, string nodeType, int point, bool usesAttributes) => usesAttributes
        ? new XElement(element,
            new XAttribute("nodetype", nodeType),
            new XAttribute("node", Node),
            new XAttribute("mod", 1),
            new XAttribute("point", point))
        : new XElement(element,
            new XElement("node", Node),
            new XElement("mod", 1),
            new XElement("point", point));
}
