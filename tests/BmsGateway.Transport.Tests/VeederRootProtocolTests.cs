using System.Text;
using BmsGateway.Transport.Protocols;

namespace BmsGateway.Transport.Tests;

public sealed class VeederRootProtocolTests
{
    // 5329 gallons and so on, from the example in the manual.
    private const string Volumes = "45A68800" + "45A92800" + "4592D800" + "4243E148" + "00000000" + "42158F5C" + "00000000";

    private static byte[]? Find(VeederRootReport report, byte[] received) =>
        new VeederRootProtocol().CreateRequest(report).FindAnswer(received);

    [Theory]
    [InlineData(VeederRootReport.ActiveAlarms, "i10100")]
    [InlineData(VeederRootReport.TankInventory, "i20100")]
    [InlineData(VeederRootReport.TankStatus, "i20500")]
    [InlineData(VeederRootReport.LiquidSensors, "i30100")]
    [InlineData(VeederRootReport.Units, "i50500")]
    [InlineData(VeederRootReport.TankLabels, "i60200")]
    [InlineData(VeederRootReport.SoftwareVersion, "i90200")]
    public void A_command_has_the_documented_form(VeederRootReport report, string functionCode)
    {
        Assert.Equal($"\u0001{functionCode}", Encoding.ASCII.GetString(
            new VeederRootProtocol().CreateRequest(report).Payload.Span));
        Assert.Equal($"\u0001SECRET{functionCode}", Encoding.ASCII.GetString(
            new VeederRootProtocol("SECRET").CreateRequest(report).Payload.Span));
    }

    /// <summary>An s instead of the i would change settings, start leak tests or erase data.</summary>
    [Fact]
    public void Every_command_only_reads()
    {
        Assert.All(Enum.GetValues<VeederRootReport>(), report =>
            Assert.Equal((byte)'i', new VeederRootProtocol().CreateRequest(report).Payload.Span[1]));

        Assert.Throws<ArgumentOutOfRangeException>(() => new VeederRootProtocol().CreateRequest((VeederRootReport)0x052));
    }

    [Fact]
    public void An_unknown_command_is_recognised()
    {
        var answer = Find(VeederRootReport.TankInventory, FakeConsole.UnknownCommand);

        Assert.Null(VeederRootProtocol.GetData(answer!));
    }

    [Fact]
    public void An_answer_is_only_complete_with_its_whole_checksum()
    {
        var message = FakeConsole.Message("i20100", "data");

        for (var length = 0; length < message.Length - 1; length++)
            Assert.Null(Find(VeederRootReport.TankInventory, message[..length]));

        Assert.NotNull(Find(VeederRootReport.TankInventory, message[..^1])); // The last character can differ.
    }

    [Fact]
    public void A_parity_bit_is_ignored()
    {
        var message = FakeConsole.Message("i20100", "data").Select(b => (byte)(b | 0x80)).ToArray();

        Assert.Equal("data", VeederRootProtocol.GetData(Find(VeederRootReport.TankInventory, message)!));
    }

    [Fact]
    public void Data_may_contain_the_end_marker()
    {
        var message = FakeConsole.Message("i60200", "01GAS && DIESEL&&&1234&");

        Assert.Equal("01GAS && DIESEL&&&1234&", VeederRootProtocol.GetData(Find(VeederRootReport.TankLabels, message)!));
    }

    [Fact]
    public void An_answer_without_a_date_is_refused() =>
        Assert.Throws<FormatException>(() => VeederRootProtocol.GetData(Encoding.ASCII.GetBytes("\u0001i20100&&FD6B")));

    [Fact]
    public void Tank_inventory_is_read()
    {
        var tanks = VeederRootParser.ParseTankInventory($"0110003" + "07" + Volumes + "12D0000" + "07" + Volumes);

        Assert.Equal([1, 12], tanks.Select(t => t.Number));
        Assert.Equal(['1', 'D'], tanks.Select(t => t.ProductCode));
        Assert.Equal([3, 0], tanks.Select(t => t.Status));
        Assert.Equal([5329, 5413, 4699, 48.97, 0, 37.39, 0], tanks[0].Values.Select(v => Math.Round(v!.Value, 2)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16)]
    public void Any_number_of_tanks_is_read(int count)
    {
        var data = string.Concat(Enumerable.Range(1, count).Select(n => $"{n:D2}1000007{Volumes}"));

        Assert.Equal(Enumerable.Range(1, count), VeederRootParser.ParseTankInventory(data).Select(t => t.Number));
    }

    /// <summary>The number of values is hexadecimal, so 10 of them are written as 0A.</summary>
    [Fact]
    public void Another_number_of_values_does_not_shift_the_next_tank()
    {
        var ten = string.Concat(Enumerable.Repeat("3F800000", 10));

        var tanks = VeederRootParser.ParseTankInventory($"01100000A{ten}021000001BF800000");

        Assert.Equal(10, tanks[0].Values.Count);
        Assert.Equal([-1.0], tanks[1].Values);
    }

    [Fact]
    public void Missing_values_stay_empty()
    {
        var tank = Assert.Single(VeederRootParser.ParseTankInventory("011????03????????7FC000003F800000"));

        Assert.Null(tank.Status);
        Assert.Equal([null, null, 1.0], tank.Values);
    }

    [Theory]
    [InlineData("3F800000", 1.0)]
    [InlineData("B8D1B717", -0.0001)]
    [InlineData("00000000", 0.0)]
    public void Floats_match_the_examples_in_the_manual(string text, double expected)
    {
        var tank = Assert.Single(VeederRootParser.ParseTankInventory($"011000001{text}"));

        Assert.Equal(expected, tank.Values[0]!.Value, precision: 8);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("011000007" + "3F800000")]
    [InlineData("011000001" + "3F80000")]
    [InlineData("011000001" + "3F80000G")]
    public void Data_that_does_not_fit_is_refused(string data) =>
        Assert.Throws<FormatException>(() => VeederRootParser.ParseTankInventory(data));

    [Fact]
    public void Tank_status_is_read()
    {
        var tanks = VeederRootParser.ParseTankStatus("0100" + "02020511" + "0301" + "88");

        Assert.Equal([1, 2, 3], tanks.Select(t => t.Tank));
        Assert.Empty(tanks[0].Alarms);
        Assert.Equal(["Tank Low Product Alarm", "Tank Delivery Needed Warning"], tanks[1].Alarms);
        Assert.Equal(["Tank Alarm 88"], tanks[2].Alarms);
    }

    [Theory]
    [InlineData("")]
    [InlineData("000000")]
    public void No_alarms_are_read(string data) => Assert.Empty(VeederRootParser.ParseActiveAlarms(data));

    [Fact]
    public void Active_alarms_are_read()
    {
        var alarms = VeederRootParser.ParseActiveAlarms("010100" + "020502" + "030301" + "280704" + "020577" + "550101");

        Assert.Equal(
            [
                "Printer out of Paper", "Tank Low Product Alarm (2)", "Liquid Sensor Fuel Alarm (1)",
                "Smart Sensor Water Alarm (4)", "Tank Low Product Alarm (77)", "Category 55 Alarm 01 (1)"
            ],
            alarms);
    }

    [Fact]
    public void Liquid_sensors_are_read() =>
        Assert.Equal(
            [(1, "Normal"), (2, "Fuel Alarm"), (13, "Unknown 00FF")],
            VeederRootParser.ParseLiquidSensors("010000" + "020002" + "1300FF"));

    [Fact]
    public void Tank_labels_are_read() =>
        Assert.Equal(
            [(1, "REGULAR UNLEADED"), (2, "")],
            VeederRootParser.ParseTankLabels("01REGULAR UNLEADED    02                    "));

    [Theory]
    [InlineData("11", "US")]
    [InlineData("21", "Metric")]
    [InlineData("34", "Imperial")]
    [InlineData("91", "Unknown 9")]
    public void Units_are_read(string data, string expected) => Assert.Equal(expected, VeederRootParser.ParseUnits(data));

    [Theory]
    [InlineData("SOFTWARE# 346110-101-BCREATED - 95.11.20.13.28", "346110-101-B")]
    [InlineData("something else", "something else")]
    public void Software_version_is_read(string data, string expected) =>
        Assert.Equal(expected, VeederRootParser.ParseSoftwareVersion(data));
}
