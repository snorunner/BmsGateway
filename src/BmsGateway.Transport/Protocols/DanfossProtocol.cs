using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using BmsGateway.Transport.Abstractions;
namespace BmsGateway.Transport.Protocols;

public class DanfossProtocol
{
    public string VendorType => "Danfoss";

    private readonly Dictionary<string, string> _requiredParams = new()
    {
        ["lang"] = "e",
        ["units"] = "U"
    };

    public HttpRequestMessage CreateRequest(
        string action,
        IDictionary<string, string>? extraParams,
        Action<XElement>? modifyXml = null)
    {
        var attributes = new List<XAttribute>();

        // Required params
        attributes.AddRange(_requiredParams.Select(kv => new XAttribute(kv.Key, kv.Value)));

        // Action
        attributes.Add(new XAttribute("action", action));

        // Extra params
        if (extraParams is not null)
        {
            attributes.AddRange(extraParams.Select(kv => new XAttribute(kv.Key, kv.Value)));
        }

        // Root element
        var element = new XElement("cmd", attributes);

        // EXTENSION POINT
        modifyXml?.Invoke(element);

        var xml = element.ToString(SaveOptions.DisableFormatting);

        var request = new HttpRequestMessage(HttpMethod.Post, "")
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        };

        request.Headers.ConnectionClose = true;

        return request;
    }

    public Task<TransportResult<JsonNode>> ParseResponseAsync(
        TransportResult<HttpResponseMessage> response,
        CancellationToken cancellationToken) =>
        ResponseReader.ReadAsync(
            response,
            content => content.ReadAsStringAsync(cancellationToken),
            ParseXml,
            cancellationToken);

    internal static JsonNode? ParseXml(string xml)
    {
        var xmlDoc = new XmlDocument();
        xmlDoc.LoadXml(xml);

        return JsonNode.Parse(Newtonsoft.Json.JsonConvert.SerializeXmlNode(xmlDoc));
    }
}
