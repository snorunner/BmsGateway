using System.Text.Json.Nodes;
using System.Web;

namespace BmsGateway.Transport.Recording;

public sealed class EmersonE3ExchangeFormat : HttpExchangeFormat
{
    /// <summary>The command is in the URL. Its session ID is different in every run.</summary>
    public override Task<RecordedCommand> DescribeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = HttpUtility.ParseQueryString(request.RequestUri!.Query)["m"]!;
        var json = JsonNode.Parse(text)!;
        (json["params"] as JsonObject)?.Remove("sid");

        return Task.FromResult(new RecordedCommand(
            text, json.ToJsonString(), StartsSession: GetMethod(json) == "GetSessionID"));
    }

    /// <summary>
    /// Requires the same as E3DeviceClient. An expired session is reported in a successful response, which must
    /// not hide the last good one.
    /// </summary>
    protected override bool IsUsable(RecordedCommand command, string content)
    {
        var result = JsonNode.Parse(content)?["result"] as JsonObject;

        return GetMethod(JsonNode.Parse(command.Text)!) switch
        {
            "GetSessionID" => !string.IsNullOrEmpty(result?["sid"]?.GetValue<string>()),
            "GetSystemInventory" => result?["aps"] is JsonArray,
            "GetAppDescription" => result?["points"] is JsonArray,
            "GetAlarms" => result?["alarms"] is JsonArray,
            _ => result is not null
        };
    }

    private static string? GetMethod(JsonNode command) => command["method"]?.GetValue<string>();
}
