using BmsGateway.Cloud.Azure;
using Microsoft.Azure.Devices.Client;

namespace BmsGateway.Cloud.Tests;

internal sealed class FakeHubClient(Func<Task> send, Action? dispose = null) : IHubClient
{
    public bool IsDisposed { get; private set; }

    public Task SendAsync(Message message, CancellationToken ct) => send();

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        dispose?.Invoke();
        return ValueTask.CompletedTask;
    }
}
