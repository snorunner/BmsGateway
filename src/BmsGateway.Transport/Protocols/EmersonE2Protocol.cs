using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BmsGateway.Transport.Abstractions;
using System.Text.Encodings.Web;

namespace BmsGateway.Transport.Protocols;

public class EmersonE2Protocol
{
    public string VendorType => "EmersonE2";

    private static readonly JsonSerializerOptions RawJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public HttpRequestMessage CreateRequest(string method, JsonArray? parameters)
    {
        var payload = new JsonObject
        {
            ["id"] = "0",
            ["method"] = method
        };

        if (parameters is not null)
            payload["params"] = parameters;

        var request = new HttpRequestMessage(HttpMethod.Post, string.Empty)
        {
            Content = new StringContent(
                payload.ToJsonString(RawJsonOptions),
                Encoding.UTF8,
                "application/json")
        };

        request.Headers.ConnectionClose = true;

        return request;
    }

    public async Task<JsonNode?> ParseResponseAsync(TransportResult<HttpResponseMessage> response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccess || response.Value is null)
            return null;

        var json = await response.Value.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return JsonNode.Parse(json);
        }
        catch
        {
            return null;
        }
    }
}
