using System.Text.Json.Nodes;

namespace BmsGateway.Cloud.Abstractions;

/// <summary>
/// What happened to each item of a payload. A large item can be divided, so that parts of it are in both lists. Items
/// in neither list were not tried.
/// </summary>
/// <param name="Done">Items that arrived, or that were skipped because they can never be sent.</param>
/// <param name="Failed">The items of the message that failed. Nothing is sent after it.</param>
public sealed record SendResult(IReadOnlyList<JsonObject> Done, IReadOnlyList<JsonObject> Failed);
