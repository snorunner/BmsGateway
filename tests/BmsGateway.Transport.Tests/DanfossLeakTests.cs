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

    private const string DetectorsWithAddress = """
        <resp>
          <device nodetype="255" combo="13" bpidx="44" node="1" mod="3" point="18" arg1="1" arg2="1" value="0ppm" alarm="0"><name>Rack C/D</name><type>LEAK</type><showcombo>0</showcombo><stype>13</stype></device>
          <device nodetype="255" combo="13" bpidx="44" node="1" mod="3" point="18" arg1="1" arg2="1" value="0ppm" alarm="0"><name>Leak 1</name><type>LEAK</type><showcombo>1</showcombo><stype>13</stype></device>
          <device nodetype="255" combo="13" bpidx="12" node="14" mod="5" point="20" arg1="2" value="1ppm" alarm="0"><name>Rack 1 Leak</name><type>LEAK</type><showcombo>2</showcombo><stype>13</stype></device>
        </resp>
        """;

    // The name of the error contains the type of the detector, so only the number identifies it.
    private const string DetectorStatus = """
        <resp error="0"><items>
          <l li="0" name="Refrigerant" value="R407A" pnum="5050" />
          <l li="1" name="HGM 1 Error" value="Off" pnum="5057" />
          <l li="2" name="Rack C/D" value="0 ppm" pnum="5053" />
        </items></resp>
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

    [Fact]
    public async Task The_refrigerant_and_the_error_status_are_stored_with_each_detector()
    {
        using var controller = await PollAsync("<leaks>2</leaks>", DetectorsWithAddress, DetectorStatus);

        Assert.Equal(
            ["Danfoss:leak:n14:m5:p20:d2 R407A Off 0", "Danfoss:leak:n1:m3:p18:d1 R407A Off 0"],
            await GetStoredDetailsAsync(controller));

        // The zones must not disappear when the details are stored.
        Assert.Equal(3, (await GetStoredLeaksAsync(controller)).Count());
    }

    [Fact]
    public async Task The_refrigerant_is_found_when_the_numbers_end_with_a_separator()
    {
        // Another type of detector, which does not report an error status.
        using var controller = await PollAsync("<leaks>2</leaks>", DetectorsWithAddress, """
            <resp error="0"><items>
              <l li="0" name="Refrigerant" value="R448A" pnum="5050|" />
              <l li="1" name="Leak Alarm 1" value="Off" pnum="5068|" />
            </items></resp>
            """);

        Assert.Equal(
            ["Danfoss:leak:n14:m5:p20:d2 R448A  0", "Danfoss:leak:n1:m3:p18:d1 R448A  0"],
            await GetStoredDetailsAsync(controller));
    }
    [Fact]
    public async Task Each_detector_is_requested_once_per_cycle_with_the_index_that_the_web_interface_uses()
    {
        using var controller = await PollAsync("<leaks>2</leaks>", DetectorsWithAddress, DetectorStatus);

        var requests = controller.Requests("read_list").Select(XElement.Parse).ToList();
        Assert.Equal(2 * controller.Count("read_misc"), requests.Count);
        Assert.All(requests, r => Assert.Equal("20010", r.Attribute("tableaddress")?.Value));

        // One less than in the list of leaks.
        Assert.Equal(
            ["11 13 13 255 14 2 0", "43 13 13 255 1 1 1"],
            requests
                .Select(r => string.Join(' ', new[] { "bpidx", "combo", "stype", "nodetype", "node", "arg1", "arg2" }
                    .Select(name => r.Attribute(name)?.Value)))
                .Distinct()
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_error_answer_is_stored_and_does_not_affect_the_ppm_values()
    {
        using var controller = await PollAsync(
            "<leaks>2</leaks>", DetectorsWithAddress, """<resp error="10">Error: Data Access</resp>""");

        Assert.Equal(
            ["Danfoss:leak:n14:m5:p20:d2   10", "Danfoss:leak:n1:m3:p18:d1   10"],
            await GetStoredDetailsAsync(controller));
        Assert.Equal(3, (await GetStoredLeaksAsync(controller)).Count());
    }
    private static async Task<FakeController> PollAsync(string leakCount, string answer, string? details = null)
    {
        var controller = new FakeController(ControllerType.Danfoss);
        controller.Answers["read_units"] = $"<resp><store_name>Test</store_name>{leakCount}</resp>";
        controller.Answers["read_misc"] = answer;
        if (details is not null)
            controller.Answers["read_list"] = details;
        controller.StartPolling();

        // Leaks are only read once the number of detectors is stored, and a busy computer can delay that.
        await controller.PollAsync(TimeSpan.FromMinutes(10), until: () => controller.Count("read_misc") >= 2);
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

    private static async Task<IEnumerable<string>> GetStoredDetailsAsync(FakeController controller)
    {
        var devices = await controller.Database.Reader.GetHotRowsAsJsonAsync();

        return devices
            .Where(d => d!["Data"]!["details_error"] is not null)
            .Select(d => $"{d!["DeviceKey"]} {d["Data"]!["refrigerant"]} {d["Data"]!["detector_error"]} {d["Data"]!["details_error"]}")
            .Order(StringComparer.Ordinal);
    }
}
