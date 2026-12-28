using System.Globalization;

namespace BmsGateway.Transport.Protocols;

/// <param name="Number">The number of the tank.</param>
/// <param name="ProductCode">One character, chosen by the site.</param>
/// <param name="Status">Bits: 1 = delivery in progress, 2 = leak test in progress, 4 = invalid fuel height.</param>
/// <param name="Values">In the order of the manual. Null if the console has no value.</param>
public sealed record VeederRootTank(int Number, char ProductCode, int? Status, IReadOnlyList<double?> Values);

/// <summary>
/// Reads the data of each report, without the date and time at the start. The fields have fixed widths and no
/// separators, so data of an unexpected length throws a <see cref="FormatException"/> instead of being guessed.
/// </summary>
/// <remarks>Whether a number is decimal or hexadecimal differs per field, as described in the manual.</remarks>
public static class VeederRootParser
{
    public static List<VeederRootTank> ParseTankInventory(string data)
    {
        var tanks = new List<VeederRootTank>();
        var reader = new FieldReader(data);

        while (!reader.IsAtEnd)
        {
            var number = reader.ReadDecimal(2);
            var productCode = reader.Read(1)[0];
            var status = reader.ReadStatus();
            var values = new double?[reader.ReadHex(2)];

            for (var i = 0; i < values.Length; i++)
                values[i] = reader.ReadFloat();

            tanks.Add(new VeederRootTank(number, productCode, status, values));
        }

        return tanks;
    }

    /// <returns>The active alarms of each tank.</returns>
    public static List<(int Tank, List<string> Alarms)> ParseTankStatus(string data)
    {
        var tanks = new List<(int, List<string>)>();
        var reader = new FieldReader(data);

        while (!reader.IsAtEnd)
        {
            var number = reader.ReadDecimal(2);
            var count = reader.ReadHex(2);
            var alarms = new List<string>();

            for (var i = 0; i < count; i++)
                alarms.Add(VeederRootAlarmCatalog.GetTankAlarm(reader.Read(2)));

            tanks.Add((number, alarms));
        }

        return tanks;
    }

    /// <returns>The active alarms, each with the number of the tank or sensor if it has one.</returns>
    public static List<string> ParseActiveAlarms(string data)
    {
        const string allNormal = "00";

        var alarms = new List<string>();
        var reader = new FieldReader(data);

        while (!reader.IsAtEnd)
        {
            var category = reader.Read(2);
            var type = reader.Read(2);
            var device = reader.ReadDecimal(2);

            if (category == allNormal)
                continue;

            var name = VeederRootAlarmCatalog.GetName(category, type);
            alarms.Add(device == 0 ? name : $"{name} ({device})");
        }

        return alarms;
    }

    /// <returns>The status of each liquid sensor.</returns>
    public static List<(int Sensor, string Status)> ParseLiquidSensors(string data)
    {
        var sensors = new List<(int, string)>();
        var reader = new FieldReader(data);

        while (!reader.IsAtEnd)
        {
            var number = reader.ReadDecimal(2);
            var status = reader.Read(4);

            // One lower than the types of the same alarms in VeederRootAlarmCatalog.
            sensors.Add((number, status switch
            {
                "0000" => "Normal",
                "0001" => "Setup Data Warning",
                "0002" => "Fuel Alarm",
                "0003" => "Out Alarm",
                "0004" => "Short Alarm",
                "0005" => "Water Alarm",
                "0006" => "Water Out Alarm",
                "0007" => "High Liquid Alarm",
                "0008" => "Low Liquid Alarm",
                "0009" => "Liquid Warning",
                _ => $"Unknown {status}"
            }));
        }

        return sensors;
    }

    public static List<(int Tank, string Label)> ParseTankLabels(string data)
    {
        var labels = new List<(int, string)>();
        var reader = new FieldReader(data);

        while (!reader.IsAtEnd)
            labels.Add((reader.ReadDecimal(2), reader.Read(20).Trim()));

        return labels;
    }

    /// <returns>The units of all volumes, heights and temperatures.</returns>
    public static string ParseUnits(string data) => new FieldReader(data).Read(1) switch
    {
        "1" => "US",
        "2" => "Metric",
        "3" => "Imperial",
        var other => $"Unknown {other}"
    };

    /// <returns>For example "346110-101-B".</returns>
    public static string ParseSoftwareVersion(string data)
    {
        const string prefix = "SOFTWARE#";

        var version = data.Split("CREATED", 2)[0].Trim();
        return version.StartsWith(prefix, StringComparison.Ordinal) ? version[prefix.Length..].Trim() : version;
    }

    private ref struct FieldReader(string data)
    {
        private readonly string _data = data;
        private int _position;

        public readonly bool IsAtEnd => _position == _data.Length;

        public string Read(int length)
        {
            if (_position + length > _data.Length)
                throw new FormatException("The data ends in the middle of a field.");

            var field = _data.Substring(_position, length);
            _position += length;
            return field;
        }

        public int ReadDecimal(int length) => int.Parse(Read(length), NumberStyles.None, CultureInfo.InvariantCulture);

        public int ReadHex(int length) => int.Parse(Read(length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

        /// <summary>The console fills a value that it does not have with question marks.</summary>
        public int? ReadStatus() => Read(4) is var field && field == "????"
            ? null
            : int.Parse(field, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

        /// <summary>The bits of a 32-bit float, written as hexadecimal characters.</summary>
        public double? ReadFloat()
        {
            var field = Read(8);
            if (field == "????????")
                return null;

            var value = BitConverter.UInt32BitsToSingle(
                uint.Parse(field, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));

            return float.IsFinite(value) ? value : null;
        }
    }
}
