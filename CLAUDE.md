# BmsGateway

.NET 10 worker that polls building management controllers (Emerson E2/E3, Danfoss) over HTTP and Veeder-Root tank gauges over serial-to-TCP, stores readings in SQLite, and sends them to Azure IoT Hub. The protocols are reverse engineered from web interfaces and partial manuals. Production runs on Windows; the code must also build and run on Linux.

## Safety: do not overload the controllers

The endpoints are old industrial controllers that fail under load. This outranks speed, throughput and code style.

- **Never run the app (`dotnet run`) or send requests to a controller without the user's explicit approval.** The app starts polling every IP in `appsettings.json` immediately. Verify with tests and fakes instead. It is OK, however, to run dotnet test without the user's permission if the IPs are all 127.0.0.1 as it is a loopback. This is the ONLY acceptable time to run dotnet run without permission. You may edit the untracked appsettings files to achieve this, but ask for permission first.
- Tests must never contact a real controller, Azure, or any other network host except localhost (127.0.0.1)
- What matters for load is that a controller gets one command at a time, with a pause after each response. A few extra commands within those rules are fine.
- Ask before changing anything that could increase load. The current protections are:
  - one connection per controller (`MaxConnectionsPerServer = 1`, or one connection per command in `TcpTransport`), and one handler per IP
  - sequential commands per controller, with new ones queued only when the queue is empty (`BmsHandler`)
  - a delay after every request, including failed ones (`PacedTransport`), and at least the same delay before every retry (`TransportExtensions`)
  - limited retries with exponential backoff, and a circuit breaker that counts anything but a complete, successful response as a failure (`TransportExtensions`). Timeouts, 5XX and incomplete responses are not retried
  - E2 multi-property reads split into chunks of 35 (`E2DeviceClient`)
  - Veeder-Root readings at most once per minute (`VeederRootDeviceClient`)
  - at least 4 seconds between requests to a Danfoss 255 or 355, whatever the settings say (`DeviceTypeExtensions`), and at most 100 points per request (`DanfossLegacyDeviceClient`)
- Danfoss 800 and 800A controllers have the type `Danfoss`, and the 255 and 355 the type `DanfossLegacy`. Never configure one as the other: they need a different path and content type, and only answer with errors.
- Veeder-Root support is work in progress: built from the manual and never tested with a real console. Remove this line and the notes in the README and changelog once it is.
- **Only send Veeder-Root commands that read, which start with `i`.** With an `s`, the same numbers change settings, start leak tests or erase data. `VeederRootReport` is the complete list of allowed commands.
- Do not "clean up" odd protocol code, such as hardcoded indices, unusual encoding or field order, without evidence. It probably matches real device behaviour. Ask if the reason is unclear.

## Commands

```powershell
dotnet build BmsGateway.slnx
dotnet test BmsGateway.slnx
dotnet test tests/BmsGateway.Cloud.Tests
dotnet run --project src/BmsGateway.App
```

`BmsGateway.Transport.Tests` runs the real handler, clients and `HttpTransport` against a fake controller and a fake clock. Its answers are minimal and invented, not recorded from real devices, so a passing run says nothing about whether the protocols are right.

The local `Data/database.db` is only a test copy. Its data may be deleted without asking, including by the app's own cleanup during a run, unless the user says otherwise in a prompt.

## Layout

- `src/BmsGateway.App`: host, DI registration (`Extensions/`), options, background workers
- `src/BmsGateway.Transport`: HTTP and TCP transports, protocols, device clients, polling handlers
- `src/BmsGateway.Cloud`: Azure provisioning, IoT Hub client, certificates, device key storage
- `src/BmsGateway.Storage`: SQLite telemetry and captured raw responses
- `tests/`: xUnit, one project per source project

## Code

- Get dependencies through constructors and register them in `src/BmsGateway.App/Extensions`. Do not construct services inside factories or other services. A new device type is registered in `DeviceTypeExtensions`.
- Package versions go in `Directory.Packages.props`; `.csproj` files reference packages without a version.
- Guard platform-specific APIs with `OperatingSystem.IsWindows()` or `[SupportedOSPlatform]`, and provide an alternative for other systems.
- Pass `CancellationToken` through async calls.
- Take the time from `TimeProvider` in anything that waits or expires, so that tests can use a fake clock.
- Polled data only has to become correct eventually and then stay correct. Do not add complexity to avoid a temporary state that corrects itself, such as old data that expires within days.
- Behaviour changes need tests. Record notable changes in `CHANGELOG.md` under `[Unreleased]`.
- When you commit a branch that you have worked (unless it is a release branch) then you should delete it, except for master, which always stays, for obvious reasons.
- Try your best never to edit the way `DeviceKey` is constructed for commands. This is important because a lot of Azure consumption relies on stable DeviceKeys/the same format for the same kinds of messages over time. If you must change it, notify the user before doing so and explain why.

## Secrets

- Never commit or print secrets, certificates, or the contents of a real `appsettings.json`. The one in the repository root and every `appsettings.Development.json` are local configuration and git-ignored: never track them (`git add -f`), and leave their contents alone unless the user agrees.
- Never log a `DeviceProvisioningResult`: its generated `ToString()` includes the device key.
- `SecureDeviceProvisioningStore` stores the device key: DPAPI (`CurrentUser`) on Windows, AES-256-GCM with a key file elsewhere.
- `JsonDeviceProvisioningStore` (ROT13) is kept only to read and upgrade old files. Do not use it for anything new.

## Git

- Work on a branch. Never commit to `master` or merge into it; the user does that.
- Do not push unless asked.
- Stage files by name instead of using `git add .` or `git add -A`.
- Write commit subjects that say what changed, for example `Encrypt the stored device key with DPAPI`. The older `update to x.y.z` style is not required.

