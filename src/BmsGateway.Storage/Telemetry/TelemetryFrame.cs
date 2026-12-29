using System.Text.Json.Nodes;

namespace BmsGateway.Storage.Telemetry;

/// <summary>
/// Values to send, as read at one moment. Pass what has arrived to <see cref="DbReader.MarkAsSentAsync"/>.
/// </summary>
public sealed class TelemetryFrame
{
    internal TelemetryFrame(JsonArray items, List<TelemetryRecord> rows)
    {
        Items = items.Select(item => item!.AsObject()).ToList();
        Rows = rows;
    }

    /// <summary>The values, with one item per device.</summary>
    public IReadOnlyList<JsonObject> Items { get; }

    internal List<TelemetryRecord> Rows { get; }
}
