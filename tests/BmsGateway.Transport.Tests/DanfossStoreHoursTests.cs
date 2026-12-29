namespace BmsGateway.Transport.Tests;

public sealed class DanfossStoreHoursTests
{
    [Fact]
    public async Task Store_hours_and_holidays_are_read_once_a_day()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_store_schedule"] =
            """<resp><days count="1"><day value="Monday" id="1"><open><hour>07</hour></open></day></days></resp>""";
        controller.Answers["read_holidays"] =
            "<resp><holiday_count>1</holiday_count><holiday><id>1</id><desc>XMAS</desc></holiday></resp>";
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromHours(5));

        Assert.Equal(1, controller.Count("read_store_schedule"));
        Assert.Equal(1, controller.Count("read_holidays"));

        await controller.PollAsync(TimeSpan.FromHours(20));

        Assert.Equal(2, controller.Count("read_store_schedule"));
        Assert.Equal(2, controller.Count("read_holidays"));

        var devices = (await controller.Database.Reader.GetHotRowsAsJsonAsync())
            .ToDictionary(d => d!["DeviceKey"]!.GetValue<string>(), d => d!["Data"]!);
        Assert.Equal("07", devices["Danfoss:store_schedule"]["days__day__open__hour"]?.GetValue<string>());
        Assert.Equal("XMAS", devices["Danfoss:holidays"]["holiday__desc"]?.GetValue<string>());
    }
}
