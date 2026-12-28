using System.Text.Json.Nodes;

namespace BmsGateway.Transport.Clients;

/// <param name="Name">Stored as the source of the data that the command returns.</param>
/// <param name="Action">Sends the request. Returns null if there was no usable answer.</param>
/// <param name="Completed">Called afterwards with whether the answer was usable and has been stored.</param>
public record ClientCommand(
    string Name,
    Func<CancellationToken, Task<JsonNode?>> Action,
    Action<bool>? Completed = null
);
