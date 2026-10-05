# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [2.0.0] - 2026-10-05

### Added
- Secure persistent DPS registration storage to minimize calls to DPS
- Azure DPS/cached results are able to retry dynamically
- Base64-encoded, ztsd-compressed payload size reduction
- Dynamic and configurable request failure ratios to circuit break BMS connections

### Changed
- Retries are now handled by native HttpClientFactory and Polly
- Circuit breaking is now handled by native HttpClientFactory and Polly
- appsettings.json configuration arguments
- Retry behavior when attempting a particular request
- Retries now have exponential backoff enabled

### Removed
- Blazor WebServer and associated WebUI componentry
- Informational SQL logs from EntityFrameworkCore
- Disabled experimental "list" command from Danfoss

### To-Do
- Determine use and exact function of "list" command
- Add configurable UseCompression option
- Exit codes
- OpenTelemetry
- Re-enable health telemetry
- Re-enable E3
- Add one-offs
- Gzip suffix for '-base64' on device id when compression parameter is set to true (Not doing this)
- errordescription column order/headers
- check if multiple devices types can work at once on a single driver instance
- E008 -> warning
- add feature for warnings in addition to errors

### Gemini Summary
1. Project Overview

The BMS Gateway is a high-performance, resilient .NET 8 edge application designed to run on gateways deployed inside commercial facilities. Its primary mission is to:

    Poll local Building Management System (BMS) hardware devices (such as Emerson E2 controllers) over local networks.

    Persist raw telemetry locally into an SQLite database via high-performance bulk operations.

    Sync data intelligently to the cloud (Azure IoT Hub), dynamically balancing bandwidth through delta compression and periodic full snapshots.

    Resist network disruptions via robust background supervision, thread safety, and state-machine-managed cloud connectivity.

2. Core Architectural Components & What We Built
A. The Transport & Polling Pipeline (BmsHandler & IBmsClient)

    The Actor/Mailbox Pattern: Each device IP gets its own dedicated BmsHandler. It utilizes a decoupled producer-consumer model using .NET Channels (Channel<ClientCommand>).

    Producer (RunPollerProducerAsync): Periodically calls the BMS client's polling sequence if the queue is empty, pushing commands into the channel safely tracked by an atomic counter (_queuedCount).

    Consumer (RunConsumerAsync & ExecutePollStepAsync): Sequentially executes commands, extracts raw JSON nodes, flattens them into key-value telemetry records, and uses EFCore.BulkExtensions for high-speed batch inserts.

B. The Supervision Layer (BmsSupervisor)

    Implements a hosted BackgroundService that reads device configurations at startup.

    Dynamically instantiates and supervises individual BmsHandler workers, providing a unified registry and managing graceful shutdown sequences across the entire cluster.

C. The Storage & Delta Engine (DbReader)

    Acts as the local caching layer. It tracks changes over time so the application only sends bandwidth-heavy full frames once an hour (GetHotRowsAsJsonAsync), relying on compressed incremental diffs (GetDeltaAsync) for regular intervals.

    Features automated snapshot replacement (ReplaceSnapshotAsync) and scheduled database pruning (CleanDbAsync).

D. The Cloud Edge Pipeline (AzureIotDevice)

    State Machine Protection: Utilizes the Stateless library combined with SemaphoreSlim thread synchronization to govern connection states (Created -> Disconnected -> Ready -> Sending).

    Zstd + Base64 Compression Engine: Runs a binary search chunking algorithm to bundle telemetry rows, compress them via Zstd, encode them to Base64, and pack them safely under IoT Hub's size thresholds.

3. Blueprint for Porting the Next 2 BMS Protocols

Because the entire infrastructure (supervision, channels, bulk storage, delta reading, and Azure IoT Hub cloud dispatch) is completely agnostic to the underlying hardware, porting a new BMS protocol is a modular, plug-and-play task.

To port a new protocol (let's call it VendorXClient), you only need to build two things: a protocol client and its data mapper.
Step 1: Implement IBmsClient

Your new client must implement the IBmsClient abstraction (or mirror the pattern used by E2DeviceClient). It needs to expose a method that yields polling commands:
C#

public interface IBmsClient
{
    // Returns an async stream of commands representing one full polling cycle
    IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync(CancellationToken cancellationToken);
}

Step 2: Define ClientCommand Actions

Each ClientCommand contains a Name (string) and an Action (a delegate that executes the network call and returns a JsonNode? representing the raw payload from the hardware device):
C#

public sealed record ClientCommand(
    string Name,
    Func<CancellationToken, Task<JsonNode?>> Action
);

Step 3: Map the Data Schema

Inside BmsHandler.ExecutePollStepAsync, the code parses the returned JsonNode looking for a standard structure (device_key and a nested data dictionary of key-value metrics). As long as your new protocol client normalizes its hardware response into a compatible JsonArray format (or you adjust the mapper in ExecutePollStepAsync), the rest of the gateway—bulk storage, delta readers, and Azure transmission—will handle it automatically without changes.
What's Next?

Now that the core pipeline is fully mapped, tested with E2, and ready for expansion, would you like to dive into OpenTelemetry to add production-grade health telemetry, metrics, and tracing across these handlers and cloud pipelines?