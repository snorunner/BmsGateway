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
    private DeviceClient? _deviceClient;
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
        if (_stateMachine.State == IotState.Ready)
            return;

        _logger.LogInformation("Connection to Azure IoT device...");

        var provisioning = await _deviceProvisioningService.GetOrProvisionAsync(ct);

        var auth = new DeviceAuthenticationWithRegistrySymmetricKey(
            provisioning.DeviceId,
            provisioning.DeviceKey);

        _deviceClient = DeviceClient.Create(provisioning.AssignedHub, auth, TransportType.Mqtt);

        _logger.LogInformation("Azure IoT Device has been provisioned successfully");
    }

    public async Task SendAsync(JsonNode payload, CancellationToken ct)
    {
        // TODO: retry/backoff/error handle logic? polly? opentelemetry?
        if (_stateMachine.CanFire(IotTrigger.Connect))
            await ConnectAsync(ct);

        if (_stateMachine.State != IotState.Ready)
        {
            _logger.LogError("Azure IoT device refusing to send while in state {State}", _stateMachine.State);
            throw new InvalidOperationException($"Cannot request to send while in state {_stateMachine.State}");
        }

        var enumerablePayload = NormalizeForHub(payload);
        var messagesToSend = ChunkMessages(enumerablePayload);

        foreach (var msg in messagesToSend)
        {
            if (_stateMachine.State == IotState.Ready)
            {
                IotTrigger nextTrigger = IotTrigger.Fault;
                try
                {
                    nextTrigger = IotTrigger.Send;
                    await _deviceClient!.SendEventAsync(msg, ct);
                    await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
                    _logger.LogInformation("Message sent to Azure IotHub successfully. Size (bytes): {Size}", msg.GetBytes());
                    _stateMachine.Fire(IotTrigger.Success);
                }
                catch (IotHubException e)
                {
                    nextTrigger = IotTrigger.Fault;
                    _logger.LogWarning(e, "Azure IoT device failed to send due to an IotHubException. It is now cooling down for {Seconds} seconds", 180);
                    await Task.Delay(TimeSpan.FromSeconds(180), ct);
                }
                catch (Exception e)
                {
                    nextTrigger = IotTrigger.Fault;
                    _logger.LogError(e, "An unexpected error occured while sending to Azure that is not an expected transient issue. Review recommended. It is now cooling down for {Seconds} seconds", 180);
                    await Task.Delay(TimeSpan.FromSeconds(180), ct);
                }
                finally
                {
                    _stateMachine.Fire(nextTrigger);
                }
            }
        }
    }

    private static IEnumerable<JsonObject> NormalizeForHub(JsonNode payload)
    {
        if (payload is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is null)
                    continue;

                var obj = item as JsonObject ?? new JsonObject { ["value"] = item };

                if (!obj.ContainsKey("Data"))
                    yield return obj;
            }
        }
        else if (payload is JsonObject obj)
        {
            if (obj.ContainsKey("Data"))
                yield return obj;
        }
        else
        {
            yield break;
        }
    }

    private static List<Message> ChunkMessages(IEnumerable<JsonObject> jsonPayloads)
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
                var compressedString = HubCompressor.ZstdB64Compress(jsonString);
                int size = Encoding.UTF8.GetByteCount(compressedString);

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

            var finalJson = JsonSerializer.Serialize(finalChunk);
            var finalCompressed = HubCompressor.ZstdB64Compress(finalJson);

            var message = new Message(Encoding.UTF8.GetBytes(finalCompressed));

            messages.Add(message);

            index += bestFit;
        }
        return messages;
    }
}