using System.Text.Json.Nodes;

namespace BmsGateway.Transport.Clients;

public record ClientCommand(
    string Name,
    Func<CancellationToken, Task<JsonNode?>> Action
);
