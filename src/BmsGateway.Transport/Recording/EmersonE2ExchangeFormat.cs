using System.Text.Json.Nodes;

namespace BmsGateway.Transport.Recording;

public sealed class EmersonE2ExchangeFormat : HttpExchangeFormat
{
    public override async Task<RecordedCommand> DescribeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var json = await request.Content!.ReadAsStringAsync(cancellationToken);
        return new RecordedCommand(json, json);
    }

    protected override bool IsUsable(RecordedCommand command, string content) =>
        JsonNode.Parse(content)?["result"] is not null;
}
