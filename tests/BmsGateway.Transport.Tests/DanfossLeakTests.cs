using System.Xml.Linq;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// All zones of a leak detector have the same address, and the first zone also shares both of its numbers
/// with the detector itself. Each must still be stored separately.
/// </summary>
public sealed class DanfossLeakTests
{
    private const string TwoDetectors = """
        <resp>
          <device nodetype="2" node="1" mod="1" point="1" value="70.0"><name>Case</name><type>SI</type></device>
          <device nodetype="255" node="1" mod="3" point="18" arg1="1" arg2="1" value="0ppm" alarm="0"><name>Rack C/D</name><type>LEAK</type><showcombo>0</showcombo></device>
          <device nodetype="255" node="1" mod="3" point="18" arg1="1" arg2="2" value="12ppm" alarm="1"><name>Bakery Frz</name><type>LEAK</type><showcombo>0</showcombo></device>
          <device nodetype="255" node="1" mod="3" point="18" arg1="1" arg2="1" value="12ppm" alarm="1"><name>Leak 1</name><type>LEAK</type><showcombo>1</showcombo></device>
          <device nodetype="255" node="14" mod="5" point="20" arg1="2" value="1ppm" alarm="0"><name>Rack 1 Leak</name><type>LEAK</type><showcombo>2</showcombo></device>
        </resp>
        """;

    [Fact]
    public async Task Every_zone_and_detector_is_stored_with_its_name_and_value()
    {
        using var controller = await PollAsync("<leaks>2</leaks>", TwoDetectors);

        Assert.Equal(
            [
                "Danfoss:leak:n14:m5:p20:d2 Rack 1 Leak 1ppm 0",
                "Danfoss:leak:n1:m3:p18:d1 Leak 1 12ppm 1",
                "Danfoss:leak:n1:m3:p18:d1:z1 Rack C/D 0ppm 0",
                "Danfoss:leak:n1:m3:p18:d1:z2 Bakery Frz 12ppm 1"
            ],
            await GetStoredLeaksAsync(controller));
    }

    [Fact]
    public async Task A_single_detector_is_stored()
    {
        using var controller = await PollAsync("<leaks>1</leaks>", """
            <resp><device nodetype="255" node="14" mod="5" point="20" arg1="1" value="1ppm" alarm="0"><name>Rack 1 Leak</name><type>LEAK</type><showcombo>2</showcombo></device></resp>
            """);

        Assert.Equal(["Danfoss:leak:n14:m5:p20:d1 Rack 1 Leak 1ppm 0"], await GetStoredLeaksAsync(controller));
    }

    [Fact]
    public async Task The_request_has_the_attributes_that_make_the_controller_list_leaks()
    {
        using var controller = await PollAsync("<leaks>1</leaks>", TwoDetectors);

        var requests = controller.Requests("read_misc");
        Assert.NotEmpty(requests);
        Assert.All(requests.Select(XElement.Parse), r =>
        {
            Assert.Equal("1", r.Attribute("storeview_only")?.Value);
            Assert.Equal("C", r.Attribute("version")?.Value);
        });
    }

    [Theory]
    [InlineData("<leaks>0</leaks>")]
    [InlineData("")]
    public async Task A_controller_without_leak_detectors_gets_no_extra_request(string count)
    {
        using var controller = await PollAsync(count, TwoDetectors);

        Assert.NotEqual(0, controller.Count("read_units"));
        Assert.Equal(0, controller.Count("read_misc"));
    }

    private static async Task<FakeController> PollAsync(string leakCount, string answer)
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_units"] = $"<resp><store_name>Test</store_name>{leakCount}</resp>";
        controller.Answers["read_misc"] = answer;
        controller.StartPolling();

        await controller.PollAsync(TimeSpan.FromMinutes(2));
        return controller;
    }

    private static async Task<IEnumerable<string>> GetStoredLeaksAsync(FakeController controller)
    {
        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();

        return devices
            .Where(d => d!["DeviceKey"]!.GetValue<string>().StartsWith("Danfoss:leak:"))
            .Select(d => $"{d!["DeviceKey"]} {d["Data"]!["name"]} {d["Data"]!["@value"]} {d["Data"]!["@alarm"]}")
            .Order(StringComparer.Ordinal);
    }
}
