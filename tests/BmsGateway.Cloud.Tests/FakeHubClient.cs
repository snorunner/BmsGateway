using BmsGateway.Cloud.Azure;
using Microsoft.Azure.Devices.Client;

namespace BmsGateway.Cloud.Tests;

internal sealed class FakeHubClient(Func<Task> send, Action? dispose = null) : IHubClient
{
    public bool IsDisposed { get; private set; }

    /// <summary>The body of every message, including those that failed.</summary>
    public List<byte[]> Bodies { get; } = [];

    public Task SendAsync(Message message, CancellationToken ct)
    {
        Bodies.Add(message.GetBytes());
        return send();
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        dispose?.Invoke();
        return ValueTask.CompletedTask;
    }
}
