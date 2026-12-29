namespace BmsGateway.Transport.Tests;

/// <summary>
/// Most polling depends on lists of devices that are only requested every few hours.
/// These tests check that losing or missing a list does not stop polling until the next one is due.
/// </summary>
public sealed class DeviceListTests
{
    private static readonly TimeSpan HalfAnHour = TimeSpan.FromMinutes(30);

    [Theory]
    [InlineData(ControllerType.E2)]
    [InlineData(ControllerType.E3)]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task Polling_continues_after_a_cleanup(ControllerType type)
    {
        using var controller = new FakeController(type);
        await controller.Database.StoreAsync("gone", "1", controller.Time.GetUtcNow().UtcDateTime);
        controller.StartPolling();

        // Longer than the age limit, so the lists only survive because they were stored again in the meantime.
        await controller.PollAsync(TimeSpan.FromHours(80), timePerCycle: TimeSpan.FromHours(4));
        Assert.Equal(1, await controller.Database.Reader.CleanDbAsync(TimeSpan.FromDays(3)));

        var before = controller.ListDependentCount;
        Assert.True(await controller.PollAsync(HalfAnHour, () => controller.ListDependentCount > before + 1));
    }

    [Theory]
    [InlineData(ControllerType.E2)]
    [InlineData(ControllerType.E3)]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task Polling_recovers_soon_after_a_failed_start(ControllerType type)
    {
        using var controller = new FakeController(type) { Fails = _ => true };
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(1));

        controller.Fails = _ => false;

        Assert.True(await controller.PollAsync(HalfAnHour, () => controller.ListDependentCount > 0));
    }

    [Theory]
    [InlineData("E2.GetControllerList")] // The cell list needs the name in this one.
    [InlineData("E2.GetCellList")]
    public async Task Both_E2_lists_are_requested_again_if_one_fails(string failing)
    {
        using var controller = new FakeController(ControllerType.E2);
        controller.Fails = command => command == failing && controller.Count(failing) == 1;
        controller.StartPolling();

        await controller.PollAsync(HalfAnHour);

        Assert.Equal(2, controller.Count("E2.GetControllerList"));
        Assert.Equal(2, controller.Count("E2.GetCellList"));
    }

    [Fact]
    public async Task Only_the_failed_Danfoss_list_is_requested_again()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.Fails = command => command == "read_sensors" && controller.Count(command) == 1;
        controller.StartPolling();

        await controller.PollAsync(HalfAnHour);

        Assert.Equal(2, controller.Count("read_sensors"));
        Assert.Equal(1, controller.Count("read_relays"));
        Assert.Equal(1, controller.Count("read_devices"));
        Assert.Equal(2, controller.Count("read_circuit")); // One for each circuit.
    }

    [Theory]
    [InlineData("read_devices")]
    [InlineData("read_suction_group")]
    public async Task Danfoss_circuits_are_read_once_the_lists_they_need_arrive(string failing)
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.Fails = command => command == failing && controller.Count(failing) == 1;
        controller.StartPolling();

        Assert.True(await controller.PollAsync(TimeSpan.FromMinutes(45), () => controller.Count("read_circuit") == 2));
        Assert.Equal(2, controller.Count(failing));
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetCellList")]
    [InlineData(ControllerType.E3, "GetSystemInventory")]
    [InlineData(ControllerType.Danfoss, "read_sensors")]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors")]
    public async Task A_list_that_keeps_failing_is_requested_less_and_less(ControllerType type, string list)
    {
        using var controller = new FakeController(type) { Fails = command => command == list };
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromHours(5));

        // At 0, 10, 30, 70, 150 and, for Danfoss, 270 minutes.
        Assert.InRange(controller.Count(list), 4, 6);
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetCellList", 5.5)]
    [InlineData(ControllerType.E3, "GetSystemInventory", 5.5)]
    [InlineData(ControllerType.Danfoss, "read_sensors", 1.8)]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors", 1.8)]
    public async Task A_stored_list_is_not_requested_again_until_it_is_due(ControllerType type, string list, double hours)
    {
        using var controller = new FakeController(type);
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromHours(hours));
        Assert.Equal(1, controller.Count(list));

        await controller.PollAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, controller.Count(list));
    }
}
