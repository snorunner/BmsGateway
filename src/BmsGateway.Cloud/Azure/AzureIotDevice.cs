using Microsoft.Azure.Devices.Client;
using Microsoft.Extensions.Logging;
using BmsGateway.Cloud.Abstractions;
using Stateless;
using System.Security.Cryptography;

namespace BmsGateway.Cloud.Azure;


public sealed class AzureIotDevice : ICloudEdgeDevice
{
    private DeviceClient? _deviceClient;

    // private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly DeviceProvisioningService _deviceProvisioningService;
    private readonly StateMachine<IotState, IotTrigger> _stateMachine;
    private readonly ILogger<AzureIotDevice> _logger;

    public AzureIotDevice(
        DeviceProvisioningService deviceProvisioningService,
        ILogger<AzureIotDevice> logger)
    {
        _deviceProvisioningService = deviceProvisioningService;
        _stateMachine = new StateMachine<IotState, IotTrigger>(IotState.Created);
        _logger = logger;

        ConfigureStateMachine();

        if (_stateMachine.CanFire(IotTrigger.Start))
            _stateMachine.Fire(IotTrigger.Start);
    }

    private void ConfigureStateMachine()
    {
        _stateMachine.Configure(IotState.Created)
            .Permit(IotTrigger.Start, IotState.Disconnected);

        _stateMachine.Configure(IotState.Disconnected)
            .Permit(IotTrigger.Connect, IotState.Ready);

        _stateMachine.Configure(IotState.Ready)
            .Permit(IotTrigger.Send, IotState.Sending)
            .Permit(IotTrigger.Disconnect, IotState.Disconnected);

        _stateMachine.Configure(IotState.Sending)
            .Permit(IotTrigger.Success, IotState.Ready)
            .Permit(IotTrigger.Fault, IotState.Disconnected);
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Connection to Azure IoT device...");

        var provisioning = await _deviceProvisioningService.GetOrProvisionAsync(ct);

        var auth = new DeviceAuthenticationWithRegistrySymmetricKey(
            provisioning.DeviceId,
            provisioning.DeviceKey);

        _deviceClient = DeviceClient.Create(provisioning.AssignedHub, auth, TransportType.Mqtt);

        _logger.LogInformation("Azure IoT Device has been provisioned successfully");
    }
}