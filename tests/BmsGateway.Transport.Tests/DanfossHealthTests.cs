namespace BmsGateway.Transport.Tests;

public sealed class DanfossHealthTests
{
    [Fact]
    public async Task The_health_of_the_controller_is_stored()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_system_status"] =
            "<resp><nodes_offline>2</nodes_offline><battery_low>1</battery_low><db_cleared>0</db_cleared></resp>";
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(1));

        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();
        var data = Assert.Single(devices, d => d!["DeviceKey"]!.GetValue<string>() == "Danfoss:system_status")!["Data"]!;
        Assert.Equal("2", data["nodes_offline"]?.GetValue<string>());
        Assert.Equal("1", data["battery_low"]?.GetValue<string>());
        Assert.Equal("0", data["db_cleared"]?.GetValue<string>());
    }
}
