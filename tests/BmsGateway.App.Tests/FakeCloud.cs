using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using BmsGateway.Cloud.Abstractions;

namespace BmsGateway.App.Tests;

/// <summary>Divides payloads into messages and stops at the first one that fails, like the real device.</summary>
internal sealed class FakeCloud : ICloudEdgeDevice
{
    /// <summary>Every message, including those that failed.</summary>
    public ConcurrentQueue<string> Sent { get; } = new();

    public ConcurrentQueue<string> Arrived { get; } = new();

    public int ItemsPerMessage { get; set; } = int.MaxValue;

    /// <summary>Runs while a message is being sent, and decides whether that succeeds.</summary>
    public Func<string, Task<bool>> OnSend { get; set; } = _ => Task.FromResult(true);

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public async Task<SendResult> SendAsync(JsonNode payload, CancellationToken ct = default)
    {
        var done = new List<JsonObject>();

        foreach (var items in payload.AsArray().Select(item => item!.AsObject()).Chunk(ItemsPerMessage))
        {
            var json = new JsonArray([.. items.Select(item => item.DeepClone())]).ToJsonString();
            Sent.Enqueue(json);

            if (!await OnSend(json))
                return new SendResult(done, items);

            Arrived.Enqueue(json);
            done.AddRange(items);
        }

        return new SendResult(done, []);
    }
}
