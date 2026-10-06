using System.Text.Json.Nodes;
using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Protocols;

public interface IBmsProtocol
{
    string VendorType { get; }

    HttpRequestMessage CreateRequest(string method, JsonArray? Parameters);

    Task<JsonNode?> ParseResponseAsync(TransportResult<HttpResponseMessage> response, CancellationToken cancellationToken);
}

//TODO: Delete this interface?