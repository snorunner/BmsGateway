using Microsoft.Azure.Devices.Client;

namespace BmsGateway.Cloud.Azure;

/// <summary>A connection to the hub it was created for. Disposing it closes the connection.</summary>
internal interface IHubClient : IAsyncDisposable
{
    Task SendAsync(Message message, CancellationToken ct);
}

internal sealed class HubClient : IHubClient
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    private readonly DeviceClient _client;

    public HubClient(DeviceProvisioningResult provisioning)
    {
        var auth = new DeviceAuthenticationWithRegistrySymmetricKey(
            provisioning.DeviceId,
            provisioning.DeviceKey);

        _client = DeviceClient.Create(provisioning.AssignedHub, auth, TransportType.Mqtt);
    }

    public Task SendAsync(Message message, CancellationToken ct) => _client.SendEventAsync(message, ct);

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await _client.CloseAsync(timeout.Token);
        }
        finally
        {
            // Closing can fail on a broken connection. Only disposing reliably stops the client from reconnecting.
            _client.Dispose();
        }
    }
}
