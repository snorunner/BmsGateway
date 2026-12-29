using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Protocols;

/// <summary>
/// The protocol of the AK-SC 255 and 355. The commands are those of the 800, but these controllers answer 415
/// unless the XML is sent as a form, and 404 on the path of the 800.
/// </summary>
public class DanfossLegacyProtocol
{
    public const string Path = "/html/xml.cgi";

    /// <summary>The error of a command that the firmware does not know. Older versions know fewer.</summary>
    private const string UnknownCommand = "11";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public HttpRequestMessage CreateRequest(
        string action,
        IDictionary<string, string>? extraParams = null,
        Action<XElement>? modifyXml = null)
    {
        var element = new XElement("cmd",
            new XAttribute("lang", "e"),
            new XAttribute("units", "U"),
            new XAttribute("action", action));

        foreach (var (name, value) in extraParams ?? new Dictionary<string, string>())
            element.Add(new XAttribute(name, value));

        modifyXml?.Invoke(element);

        var request = new HttpRequestMessage(HttpMethod.Post, "")
        {
            // The plain XML, not encoded as a form. Without a charset, because no other value was ever tried.
            Content = new StringContent(
                element.ToString(SaveOptions.DisableFormatting),
                Encoding.UTF8,
                new MediaTypeHeaderValue("application/x-www-form-urlencoded"))
        };

        request.Headers.ConnectionClose = true;

        return request;
    }

    public async Task<JsonNode?> ParseResponseAsync(
        TransportResult<HttpResponseMessage> response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccess || response.Value is null)
            return null;

        try
        {
            var body = await response.Value.Content.ReadAsByteArrayAsync(cancellationToken);

            var xmlDoc = new XmlDocument();
            xmlDoc.LoadXml(Decode(body));

            return JsonNode.Parse(Newtonsoft.Json.JsonConvert.SerializeXmlNode(xmlDoc));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public static bool IsUnknownCommand(JsonNode response) =>
        response["resp"] is JsonObject answer && answer["@error"]?.GetValue<string>() == UnknownCommand;

    /// <summary>
    /// Every answer claims to be UTF-8, but some controllers send the degree sign as Latin-1. This differs
    /// between controllers with the same firmware version, so it can only be seen in the answer itself.
    /// </summary>
    internal static string Decode(byte[] body)
    {
        try
        {
            return StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(body);
        }
    }
}
