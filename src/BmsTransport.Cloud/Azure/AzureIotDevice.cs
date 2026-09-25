using Microsoft.Azure.Devices.Client;
using Microsoft.Extensions.Logging;
using BmsTransport.Cloud.Abstractions;
using Stateless;

namespace BmsTransport.Cloud.Azure;


public class AzureIotDevice
{
    public string Name;

    private DeviceClient? _deviceClient;

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly DeviceProvisioningService _deviceProvisioningService;
    private readonly StateMachine<IotState, IotTrigger> _stateMachine;
    private readonly ILogger<AzureIotDevice> _logger;

    public AzureIotDevice(
        string name,
        DeviceProvisioningService deviceProvisioningService,
        ILogger<AzureIotDevice> logger)
    {
        Name = name;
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
        if (_stateMachine.State == IotState.Ready)
            return;

        await _connectionLock.WaitAsync(ct);

        try
        {
            if (_stateMachine.State == IotState.Ready)
                return;

            _deviceClient ??= await _deviceProvisioningService.ProvisionDeviceAsync(Name, ct);
        }
        finally
        {
            _connectionLock.Release();
        }
    }
}