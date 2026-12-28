using Microsoft.Azure.Devices.Client;
using Microsoft.Extensions.Logging;
using BmsGateway.Cloud.Abstractions;
using Stateless;
using System.Text.Json.Nodes;
using System.Text.Json;
using BmsGateway.Cloud.Utils;
using System.Text;
using Microsoft.Azure.Devices.Client.Exceptions;

namespace BmsGateway.Cloud.Azure;

public sealed class AzureIotDevice : ICloudEdgeDevice
{
    private readonly Func<DeviceProvisioningResult, SendMessage> _createClient;
    private readonly TimeProvider _timeProvider;
    private SendMessage? _sendMessage;
    private readonly DeviceProvisioningService _deviceProvisioningService;
    private readonly StateMachine<IotState, IotTrigger> _stateMachine;
    private readonly ILogger<AzureIotDevice> _logger;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly bool _useCompression;

    /// <summary>Sends one message to the hub the client was created for.</summary>
    internal delegate Task SendMessage(Message message, CancellationToken ct);

    public AzureIotDevice(
        DeviceProvisioningService deviceProvisioningService,
        ILogger<AzureIotDevice> logger,
        bool useCompression,
        TimeProvider? timeProvider = null)
        : this(deviceProvisioningService, CreateHubClient, logger, useCompression, timeProvider)
    {
    }

    /// <summary>Lets tests replace the IoT Hub client.</summary>
    internal AzureIotDevice(
        DeviceProvisioningService deviceProvisioningService,
        Func<DeviceProvisioningResult, SendMessage> createClient,
        ILogger<AzureIotDevice> logger,
        bool useCompression,
        TimeProvider? timeProvider = null)
    {
        _createClient = createClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _deviceProvisioningService = deviceProvisioningService;
        _stateMachine = new StateMachine<IotState, IotTrigger>(IotState.Created);
        _logger = logger;
        _useCompression = useCompression;

        ConfigureStateMachine();

        if (_stateMachine.CanFire(IotTrigger.Start))
            _stateMachine.Fire(IotTrigger.Start);
    }

    private static SendMessage CreateHubClient(DeviceProvisioningResult provisioning)
    {
        var auth = new DeviceAuthenticationWithRegistrySymmetricKey(
            provisioning.DeviceId,
            provisioning.DeviceKey);

        return DeviceClient.Create(provisioning.AssignedHub, auth, TransportType.Mqtt).SendEventAsync;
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
        await _sendLock.WaitAsync(ct);
        try
        {
            if (_stateMachine.State == IotState.Ready)
                return;

            _logger.LogInformation("Connecting to Azure IoT device...");

            var provisioning = await _deviceProvisioningService.GetOrProvisionAsync(ct);

            _sendMessage = _createClient(provisioning);

            if (_stateMachine.CanFire(IotTrigger.Connect))
                _stateMachine.Fire(IotTrigger.Connect);

            _logger.LogInformation("Azure IoT Device has been provisioned and connected successfully");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task SendAsync(JsonNode payload, CancellationToken ct)
    {
        if (_stateMachine.State != IotState.Ready)
        {
            await ConnectAsync(ct);
        }

        await _sendLock.WaitAsync(ct);
        try
        {
            if (_stateMachine.State != IotState.Ready)
            {
                throw new InvalidOperationException($"Cannot send while in state {_stateMachine.State}");
            }

            var enumerablePayload = NormalizeForHub(payload);
            var messagesToSend = ChunkMessages(enumerablePayload, _useCompression);

            foreach (var msg in messagesToSend)
            {
                try
                {
                    _stateMachine.Fire(IotTrigger.Send);

                    await _sendMessage!(msg, ct);
                    await Task.Delay(TimeSpan.FromMilliseconds(800), _timeProvider, ct);

                    _logger.LogInformation("Message sent to Azure IotHub successfully.");
                    _stateMachine.Fire(IotTrigger.Success);
                }
                catch (IotHubException e)
                {
                    // Over MQTT, a wrong key and a deleted or disabled device all look like this.
                    if (e is UnauthorizedException)
                        _deviceProvisioningService.ReportRejected();

                    _logger.LogWarning(e, "Azure IoT device failed to send due to an IotHubException. Cooling down. for 3 minutes..");
                    _stateMachine.Fire(IotTrigger.Fault);
                    await Task.Delay(TimeSpan.FromSeconds(180), _timeProvider, ct);
                    break;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Unexpected error while sending to Azure. Cooling down for 3 minutes...");
                    _stateMachine.Fire(IotTrigger.Fault);
                    await Task.Delay(TimeSpan.FromSeconds(180), _timeProvider, ct);
                    break;
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static IEnumerable<JsonObject> NormalizeForHub(JsonNode payload)
    {
        if (payload is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is null) continue;
                var obj = item as JsonObject ?? new JsonObject { ["value"] = item };
                if (obj.ContainsKey("Data")) yield return obj;
            }
        }
        else if (payload is JsonObject obj)
        {
            if (obj.ContainsKey("Data")) yield return obj;
        }
    }

    private static List<Message> ChunkMessages(IEnumerable<JsonObject> jsonPayloads, bool compress)
    {
        var list = jsonPayloads.ToList();
        var messages = new List<Message>();

        int index = 0;
        while (index < list.Count)
        {
            int left = 1;
            int right = list.Count - index;
            int bestFit = 1;

            while (left <= right)
            {
                int mid = (left + right) / 2;

                var chunk = new JsonArray();
                for (int i = 0; i < mid; i++)
                    chunk.Add(list[index + i].DeepClone());

                var jsonString = JsonSerializer.Serialize(chunk);

                int size;
                if (compress)
                {
                    var compressedString = HubCompressor.ZstdB64Compress(jsonString);
                    size = Encoding.UTF8.GetByteCount(compressedString);
                }
                else
                {
                    size = Encoding.UTF8.GetByteCount(jsonString);
                }


                if (size <= 238_000)
                {
                    bestFit = mid;
                    left = mid + 1;
                }
                else
                {
                    right = mid - 1;
                }
            }

            var finalChunk = new JsonArray();
            for (int i = 0; i < bestFit; i++)
                finalChunk.Add(list[index + i].DeepClone());

            if (compress)
            {
                var finalJson = JsonSerializer.Serialize(finalChunk);
                var finalCompressed = HubCompressor.ZstdB64Compress(finalJson);
                var message = new Message(Encoding.UTF8.GetBytes(finalCompressed));
                messages.Add(message);
            }
            else
            {
                var finalJson = JsonSerializer.Serialize(finalChunk);

                var message = new Message(Encoding.UTF8.GetBytes(finalJson));
                messages.Add(message);
            }

            index += bestFit;
        }
        return messages;
    }
}