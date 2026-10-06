using System.Text.Json.Nodes;
using System.Text.Json;
using BmsGateway.Transport.Abstractions;
namespace BmsGateway.Transport.Protocols;

public sealed class EmersonE3Protocol(string transportEndpoint)
{
    public string VendorType => "EmersonE3";
    private readonly string _transportEndpoint = transportEndpoint;

    public HttpRequestMessage CreateRequest(
        string method,
        HttpMethod httpMethod,
        JsonObject? parameters = null)
    {
        object payload;

        if (parameters is not null)
        {
            var dict = parameters.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value is JsonValue v
                    ? v.GetValue<object>()
                    : kvp.Value);

            payload = new
            {
                jsonrpc = "2.0",
                method,
                id = "0",
                @params = dict
            };
        }
        else
        {
            payload = new
            {
                jsonrpc = "2.0",
                method,
                id = "0",
            };
        }

        var json = JsonSerializer.Serialize(payload);
        var encoded = Uri.EscapeDataString(json);
        var url = $"{_transportEndpoint}?m={encoded}";

        var request = new HttpRequestMessage(httpMethod, url);

        // Only POST gets a body
        if (httpMethod == HttpMethod.Post)
        {
            request.Content = new StringContent("");
        }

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
