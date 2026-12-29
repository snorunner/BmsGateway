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
    private readonly Func<DeviceProvisioningResult, IHubClient> _createClient;
    private readonly TimeProvider _timeProvider;
    private IHubClient? _client;
    private readonly DeviceProvisioningService _deviceProvisioningService;
    private readonly StateMachine<IotState, IotTrigger> _stateMachine;
    private readonly ILogger<AzureIotDevice> _logger;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly bool _useCompression;

    public AzureIotDevice(
        DeviceProvisioningService deviceProvisioningService,
        ILogger<AzureIotDevice> logger,
        bool useCompression,
        TimeProvider? timeProvider = null)
        : this(deviceProvisioningService, provisioning => new HubClient(provisioning), logger, useCompression, timeProvider)
    {
    }

    /// <summary>Lets tests replace the IoT Hub client.</summary>
    internal AzureIotDevice(
        DeviceProvisioningService deviceProvisioningService,
        Func<DeviceProvisioningResult, IHubClient> createClient,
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

            _client = _createClient(provisioning);

            if (_stateMachine.CanFire(IotTrigger.Connect))
                _stateMachine.Fire(IotTrigger.Connect);

            _logger.LogInformation("Azure IoT Device has been provisioned and connected successfully");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task<SendResult> SendAsync(JsonNode payload, CancellationToken ct)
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
            var (messagesToSend, done) = ChunkMessages(enumerablePayload, _useCompression);

            foreach (var (msg, items) in messagesToSend)
            {
                try
                {
                    _stateMachine.Fire(IotTrigger.Send);

                    await _client!.SendAsync(msg, ct);
                    await Task.Delay(TimeSpan.FromMilliseconds(800), _timeProvider, ct);

                    _logger.LogInformation("Message sent to Azure IotHub successfully.");
                    _stateMachine.Fire(IotTrigger.Success);
                    done.AddRange(items);
                }
                catch (IotHubException e)
                {
                    // Over MQTT, a wrong key and a deleted or disabled device all look like this.
                    if (e is UnauthorizedException)
                        _deviceProvisioningService.ReportRejected();

                    _logger.LogWarning(e, "Azure IoT device failed to send due to an IotHubException. Cooling down. for 3 minutes..");
                    _stateMachine.Fire(IotTrigger.Fault);
                    await CloseClientAsync();
                    await Task.Delay(TimeSpan.FromSeconds(180), _timeProvider, ct);
                    return new SendResult(done, items);
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Unexpected error while sending to Azure. Cooling down for 3 minutes...");
                    _stateMachine.Fire(IotTrigger.Fault);
                    await CloseClientAsync();
                    await Task.Delay(TimeSpan.FromSeconds(180), _timeProvider, ct);
                    return new SendResult(done, items);
                }
            }

            return new SendResult(done, []);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// Closes the client after a failure. IoT Hub allows one connection per device, so an old client that
    /// reconnects on its own could disconnect the next one.
    /// </summary>
    private async Task CloseClientAsync()
    {
        var client = _client;
        _client = null;

        if (client is null)
            return;

        try
        {
            await client.DisposeAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "The old Azure IoT client could not be closed cleanly.");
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

    /// <summary>
    /// Divides the values of an item over two items for the same device, like the partial items in a delta frame.
    /// Returns nothing if the item has only one value.
    /// </summary>
    private static JsonObject[] SplitItem(JsonObject item)
    {
        if (item["Data"] is not JsonObject { Count: > 1 } data)
            return [];

        var half = data.Count / 2;
        return [WithData(data.Take(half)), WithData(data.Skip(half))];

        JsonObject WithData(IEnumerable<KeyValuePair<string, JsonNode?>> values)
        {
            var part = new JsonObject();

            foreach (var (key, value) in item)
            {
                part[key] = key == "Data"
                    ? new JsonObject(values.Select(v => KeyValuePair.Create(v.Key, v.Value?.DeepClone())))
                    : value?.DeepClone();
            }

            return part;
        }
    }

    /// <summary>
    /// Divides the items over messages that IoT Hub accepts, and also returns the ones that do not fit in any message.
    /// </summary>
    private (List<(Message Message, List<JsonObject> Items)> Messages, List<JsonObject> Skipped) ChunkMessages(
        IEnumerable<JsonObject> jsonPayloads, bool compress)
    {
        var list = jsonPayloads.ToList();
        var messages = new List<(Message, List<JsonObject>)>();
        var skipped = new List<JsonObject>();

        int index = 0;
        while (index < list.Count)
        {
            int left = 1;
            int right = list.Count - index;
            int bestFit = 0;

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

            // Not even one item fits. IoT Hub would reject it, and everything after it would not be sent.
            if (bestFit == 0)
            {
                var item = list[index];
                var parts = SplitItem(item);

                if (parts.Length == 0)
                {
                    _logger.LogWarning(
                        "Skipped a value that is too large for one IoT Hub message: {DataKey} of device {DeviceKey} at {Ip}.",
                        (item["Data"] as JsonObject)?.FirstOrDefault().Key, item["DeviceKey"], item["Ip"]);
                    skipped.Add(item);
                }

                list.RemoveAt(index);
                list.InsertRange(index, parts);
                continue;
            }

            var finalChunk = new JsonArray();
            for (int i = 0; i < bestFit; i++)
                finalChunk.Add(list[index + i].DeepClone());

            if (compress)
            {
                var finalJson = JsonSerializer.Serialize(finalChunk);
                var finalCompressed = HubCompressor.ZstdB64Compress(finalJson);
                var message = new Message(Encoding.UTF8.GetBytes(finalCompressed));
                messages.Add((message, list.GetRange(index, bestFit)));
            }
            else
            {
                var finalJson = JsonSerializer.Serialize(finalChunk);

                var message = new Message(Encoding.UTF8.GetBytes(finalJson));
                messages.Add((message, list.GetRange(index, bestFit)));
            }

            index += bestFit;
        }
        return (messages, skipped);
    }
}