using System.Xml.Linq;

namespace BmsGateway.Transport.Recording;

public sealed class DanfossExchangeFormat : HttpExchangeFormat
{
    /// <summary>
    /// Some commands list the address of every sensor. Their order depends on the local database, so it is not
    /// part of the identity.
    /// </summary>
    public override async Task<RecordedCommand> DescribeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = await request.Content!.ReadAsStringAsync(cancellationToken);
        var command = XElement.Parse(text);
        command.ReplaceNodes(command.Elements()
            .OrderBy(e => e.ToString(SaveOptions.DisableFormatting), StringComparer.Ordinal)
            .ToList());

        return new RecordedCommand(text, command.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>Errors arrive in a successful response, such as error="39" for an unknown ID.</summary>
    protected override bool IsUsable(RecordedCommand command, string content) =>
        XElement.Parse(content).Attribute("error")?.Value is null or "0";
}
