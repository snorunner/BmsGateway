using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// The device list numbers suction groups across the whole controller, but every other command wants the
/// position of the group on its rack. The two only match on the first rack.
/// </summary>
public sealed class DanfossSuctionGroupTests
{
    // Rack 1 has suction group 1, and rack 2 has groups 2 and 3. Not in order, and with a repeated group.
    private const string DevicesOnTwoRacks = """
        <resp>
          <device nodetype="16" node="1" mod="0" point="0" rack_id="2" suction_id="3" />
          <device nodetype="16" node="2" mod="0" point="0" rack_id="1" suction_id="1" />
          <device nodetype="16" node="3" mod="0" point="0" rack_id="2" suction_id="2" />
          <device nodetype="16" node="4" mod="0" point="0" rack_id="2" suction_id="2" />
        </resp>
        """;

    [Fact]
    public async Task Suction_groups_and_circuits_are_requested_by_their_position_on_the_rack()
    {
        using var controller = await PollCircuitsAsync();

        Assert.Equal(["1/1", "2/1", "2/2"], Ids(controller, "read_suction_group", "rack_id", "suction_id"));
        Assert.Equal(
            ["1/1/1", "1/1/2", "2/1/1", "2/1/2", "2/2/1", "2/2/2"],
            Ids(controller, "read_circuit", "rack_id", "suction_id", "circuit_id"));
    }

    [Fact]
    public async Task Suction_groups_and_circuits_are_stored_by_their_position_on_the_rack()
    {
        using var controller = await PollCircuitsAsync();

        var devices = (await controller.Database.GetDevicesAsync()).Distinct().Order().ToList();

        Assert.Equal(
            [
                "Danfoss:SuctionGroup:suctId1:rackId1",
                "Danfoss:SuctionGroup:suctId1:rackId2",
                "Danfoss:SuctionGroup:suctId2:rackId2"
            ],
            devices.Where(d => d.StartsWith("Danfoss:SuctionGroup:")));
        Assert.Equal(
            [
                "Danfoss:circuit:rackId1:suctId1:circId1", "Danfoss:circuit:rackId1:suctId1:circId2",
                "Danfoss:circuit:rackId2:suctId1:circId1", "Danfoss:circuit:rackId2:suctId1:circId2",
                "Danfoss:circuit:rackId2:suctId2:circId1", "Danfoss:circuit:rackId2:suctId2:circId2"
            ],
            devices.Where(d => d.StartsWith("Danfoss:circuit:")));
    }

    private static async Task<FakeController> PollCircuitsAsync()
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_devices"] = DevicesOnTwoRacks;
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(5));
        return controller;
    }

    private static IEnumerable<string> Ids(FakeController controller, string command, params string[] attributes) =>
        controller.Requests(command)
            .Select(XElement.Parse)
            .Select(r => string.Join('/', attributes.Select(a => r.Attribute(a)?.Value)))
            .Order();
}
