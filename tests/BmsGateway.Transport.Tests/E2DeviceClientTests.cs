using System.Text.Json.Nodes;
using BmsGateway.Transport.Protocols;

namespace BmsGateway.Transport.Tests;

public sealed class E2DeviceClientTests
{
    // Not taken from the client, so that raising the limit there is noticed.
    private const int MaxPointsPerRequest = 35;

    [Fact]
    public async Task The_points_of_a_large_cell_are_requested_in_parts()
    {
        var (cellType, points) = E2PointCatalog.ByCellType.MaxBy(type => type.Value.Count);
        Assert.True(points.Count > MaxPointsPerRequest, "No cell type is large enough for this test.");

        using var controller = new FakeController(ControllerType.E2);
        controller.Answers["E2.GetCellList"] =
            $$"""{ "result": { "data": [{ "cellname": "AC1", "celltype": "{{cellType}}" }] } }""";
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(1));

        var requests = controller.Requests("E2.GetMultiExpandedStatus").Select(GetPoints).ToList();
        Assert.All(requests, request => Assert.InRange(request.Count, 1, MaxPointsPerRequest));
        Assert.Equal(
            points.Select(p => $"MAIN:AC1:{p.Index}").Distinct().Order(StringComparer.Ordinal),
            requests.SelectMany(request => request).Distinct().Order(StringComparer.Ordinal));
    }

    private static List<string> GetPoints(string request) =>
        [.. JsonNode.Parse(request)!["params"]![0]!.AsArray().Select(point => point!.GetValue<string>())];
}
