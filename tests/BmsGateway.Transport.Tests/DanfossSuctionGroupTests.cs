using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// A suction group is identified by its rack and its number on that rack. The two IDs differ here,
/// because a mix-up goes unnoticed when they are the same.
/// </summary>
public sealed class DanfossSuctionGroupTests
{
    private const string DevicesOnRack1Suction2 = """
        <resp>
          <device nodetype="16" node="1" mod="0" point="0" rack_id="1" suction_id="2" />
          <device nodetype="16" node="2" mod="0" point="0" rack_id="1" suction_id="2" />
        </resp>
        """;

    [Fact]
    public async Task Suction_group_and_circuits_are_requested_with_the_right_ids()
    {
        using var controller = await PollCircuitsAsync();

        var group = XElement.Parse(Assert.Single(controller.Requests("read_suction_group")));
        AssertIds(group);

        var circuits = controller.Requests("read_circuit").Select(XElement.Parse).ToList();
        Assert.Equal(["1", "2"], circuits.Select(c => c.Attribute("circuit_id")?.Value));
        Assert.All(circuits, AssertIds);
    }

    [Fact]
    public async Task Suction_group_and_circuits_are_stored_under_the_right_ids()
    {
        using var controller = await PollCircuitsAsync();

        var devices = (await controller.Database.GetDevicesAsync()).Distinct().ToList();

        Assert.Equal(["Danfoss:SuctionGroup:suctId2:rackId1"], devices.Where(d => d.StartsWith("Danfoss:SuctionGroup:")));
        Assert.Equal(
            ["Danfoss:circuit:rackId1:suctId2:circId1", "Danfoss:circuit:rackId1:suctId2:circId2"],
            devices.Where(d => d.StartsWith("Danfoss:circuit:")));
    }

    private static async Task<FakeController> PollCircuitsAsync()
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_devices"] = DevicesOnRack1Suction2;
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(5));
        return controller;
    }

    private static void AssertIds(XElement request)
    {
        Assert.Equal("1", request.Attribute("rack_id")?.Value);
        Assert.Equal("2", request.Attribute("suction_id")?.Value);
    }
}
