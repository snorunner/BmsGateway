using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>The summary only lists reference numbers. The text of each alarm takes a request of its own.</summary>
public sealed class DanfossAlarmTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(23)] // More than are read in one cycle.
    public async Task Every_active_alarm_is_read_once(int count)
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        var refs = Enumerable.Range(101, count).Select(i => i.ToString()).ToList();
        SetActive(controller, refs);
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(10));

        Assert.Equal(refs, RequestedAlarms(controller).Order());
        var devices = (await controller.Database.GetDevicesAsync()).Distinct();
        Assert.Equal(refs.Select(r => $"Danfoss:alarm:ref{r}"), devices.Where(d => d.StartsWith("Danfoss:alarm:")));
    }

    [Fact]
    public async Task An_alarm_that_stays_active_is_read_again_every_hour()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        SetActive(controller, ["101"]);
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(150));

        Assert.Equal(3, RequestedAlarms(controller).Count());
    }

    [Fact]
    public async Task An_alarm_that_is_no_longer_active_is_not_read_again()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        SetActive(controller, ["101", "102"]);
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(5));

        SetActive(controller, ["102"]);
        await controller.PollAsync(TimeSpan.FromMinutes(90));

        Assert.Equal(["101", "102", "102"], RequestedAlarms(controller).Order());
    }

    [Fact]
    public async Task Variable_outputs_are_not_requested_when_there_are_none()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(2));

        Assert.NotEqual(0, controller.Count("read_var_outs"));
        Assert.Equal(0, controller.Count("read_var_out"));
    }

    private static void SetActive(FakeController controller, IEnumerable<string> refs) =>
        controller.Answers["alarm_summary"] = new XElement("resp",
            new XElement("active", refs.Select(r => new XElement("ref", r)), new XElement("total_active", refs.Count())),
            new XElement("cleared", new XElement("ref", "7"), new XElement("ref", "8"))).ToString();

    private static IEnumerable<string?> RequestedAlarms(FakeController controller) =>
        controller.Requests("alarm_detail").Select(r => XElement.Parse(r).Attribute("current")?.Value);
}
