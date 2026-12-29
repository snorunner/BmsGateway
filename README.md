# BmsGateway

![Version](https://img.shields.io/badge/version-2.7.0-green)
![License](https://img.shields.io/badge/license-MIT-blue?style=flat)
![Cloud](https://img.shields.io/badge/Azure-IoT_Hub-0089D6?style=flat&logo=microsoftazure&logoColor=white)
![.NET Version](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat&logo=.net&logoColor=white)
![Platform](https://img.shields.io/badge/platform-Windows-0078D6?style=flat&logo=windows&logoColor=white)

## Description
The BMS Gateway is a .NET 10 edge application designed to run on virtual machines deployed inside commercial facilities. Its primary mission is to:

- Poll local Building Management System (BMS) hardware devices (Emerson E2 and E3 controllers, Danfoss controllers and, as work in progress, Veeder-Root tank gauges) over local networks.

- Persist raw telemetry locally into an SQLite database via high-performance bulk operations.

- Sync data intelligently to the cloud (Azure IoT Hub), dynamically balancing bandwidth through delta compression and periodic full snapshots.

- Resist network disruptions via robust background supervision, thread safety, and state-machine-managed cloud connectivity.

The application achieves this via individually-managed connections to BMS endpoints with automatic back-off logic and retry policies. It sends telemetry to the configured Azure IoT device in Azure IoT Hub on a set 2-minute schedule while leveraging features like change-of-value tracking and Zstandard compression to keep telemetry costs to a minimum.

## Appsettings
Note: all appsettings are case-sensitive.

The program does not start if a setting is outside the limits below. The log says which one.

### Logger
- MinimumLevel `string`: The minimum level to allow into the logs. Options are:
    - `Debug`
    - `Information`
    - `Warning` (recommended for long-term deployment)
    - `Error`
- FilePath `string`: The path where logs will be saved.
- FileSizeLimitBytes `int`: The maximum size of a log file in bytes.
    - Minimum: 100,000
    - Maximum: 50,000,000
- RetainedFileCountLimit `int`: Number of files to keep (rolls on day, and when a file is full).
    - Minimum: 1
    - Maximum: 100

### Azure
- TenantId `string`: The Azure tenant ID.
- ClientId `string`: The Azure client ID.
- DeviceId `string`: The name the edge device will provision as in Azure IoT Hub.
- ScopeId `string`: The Azure scope ID.
- SecretName `string`: The Azure KeyVault secret (the Device Provisioning Service enrollment group key)
- VaultName `string`: The Azure KeyVault name.
- CertificateSubject `string`: The x509 pfx certificate subject name, used to search the certificate stores.
- CertificatePath `string`: Optional. Full path of a PFX file without a password. It is used before the certificate stores, and its subject is not checked.
- UseZstdBase64Compression `bool`: When true, telemetry is sent as base-64-encoded, zstandard-compressed strings.

### Communication
- KeepAlive `bool`: HTTP keep-alive policy (recommend `false`).
- RequestDelaySeconds `int`: Number of seconds between requests, on an IP. 
    - `DanfossLegacy` controllers always get at least 4 seconds.
    - Minimum: 1
    - Maximum: 60
- RequestRetryCount `int`: Number of retries for a given request before moving on.
    - The first retry waits at least `RequestDelaySeconds`, and the wait doubles with each further retry. All retries must fit within `RequestTimeoutSeconds`, so fewer may be made.
    - Minimum: 1
    - Maximum: 10
- RequestTimeoutSeconds `int`: Timeout for requests, including their retries.
    - A Veeder-Root console sends its answer over a serial line. With 1200 baud, that can take about 9 seconds for 16 tanks. Use 15 or more.
    - Minimum: 1
    - Maximum: 120
- PauseFailureRatio `double`: The failure:success ratio at which an IP will be paused to allow recovery time. Lower values increase sensitivity.
    - Timeouts, connection errors, incomplete responses and 4XX/5XX responses count as failures. At least 10 requests are needed before an IP can be paused.
    - Minimum: 0.01
    - Maximum: 1.00 (will only pause if every request fails)
- CircuitBreakDurationSeconds `int`: The number of seconds to pause polling on an IP after reaching the specified failure ratio.
    - Minimum: 300 (5 minutes)
    - Maximum: 14,400 (4 hours)

### Bms
- Entries `JsonArray`: BMS type and IP defintions:
    - IP `string`: A valid IPv4 IP without a port.
    - BmsType `string`: The BmsType. Must be one of:
        - `EmersonE2`
        - `EmersonE3`
        - `Danfoss`: only the 800 and 800A.
        - `DanfossLegacy`: the AK-SC 255 and 355. A 255 only answers if the file `xml.cgi` is installed on it.
        - `VeederRootTls350`: a Veeder-Root TLS-350 behind a serial device server. **Work in progress:** built from the manual and never tested with a real console. Do not use it in production yet.
    - Port `int`: Optional, only for `VeederRootTls350`. The TCP port of the serial device server. The default is 10001.
        - Minimum: 1
        - Maximum: 65535
    - SecurityCode `string`: Optional, only for `VeederRootTls350`. The RS-232 security code of the console, exactly 6 characters. A console that requires one does not answer at all if it is wrong or missing, so it looks offline.

### Runtime
- UseMaximumRuntime `bool`: When false, ignores all other features in this section.
- MaxRuntimeHours `int`: The maximum amount of time the program is allowed to run before shutting down. Only used when `NextShutdownDay` is empty.
    - Minimum: 1
    - Maximum: 1000
- NextShutdownDay `unique` `Array<int>`: The days of the month to shut down on. The program stops at the start of the next one, in local time.
    - Minimum: 1
    - Maximum: 28

### Recording
Optional, for development. See [Capturing and replaying responses](#capturing-and-replaying-responses).
- Capture `bool`: When true, saves the raw response to every command in `Data/Raw/captures.db`. The default is `false`.
- Replay `bool`: When true, answers commands with the newest saved response, and sends nothing to Azure. The default is `false`.
- MaxResponsesPerCommand `int`: The number of different responses to keep for each command. Errors are counted separately. The default is 20.
    - Minimum: 1
    - Maximum: 1000

### Example `appsettings.json`:
```json
{
  "Logger": {
    "MinimumLevel": "Information",
    "FilePath": "logs/app.log",
    "FileSizeLimitBytes": 1000000,
    "RetainedFileCountLimit": 3
  },
  "Azure": {
    "TenantId": "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEE",
    "ClientId": "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEE",
    "DeviceId": "my-iot-device-name",
    "ScopeId": "ABCEDFGHIJKL",
    "SecretName": "my-dps-enrollment-group-key",
    "VaultName": "my-azure-vault-name",
    "CertificateSubject": "my-certificate-subject",
    "UseZstdBase64Compression": true
  },
  "Communication": {
    "KeepAlive": false,
    "RequestDelaySeconds": 1,
    "RequestTimeoutSeconds": 15,
    "RequestRetryCount": 2,
    "PauseFailureRatio": 0.8,
    "CircuitBreakDurationSeconds": 1800
  },
  "Bms":{
    "Entries": [
      {
        "Ip": "127.0.0.1",
        "BmsType": "Danfoss"
      },
      {
        "Ip": "127.0.0.2",
        "BmsType": "VeederRootTls350",
        "Port": 10001,
        "SecurityCode": ""
      }
    ]
  },
  "Recording": {
    "Capture": false,
    "Replay": false,
    "MaxResponsesPerCommand": 20
  },
  "Runtime": {
    "UseMaximumRuntime": true,
    "MaxRuntimeHours": 1000,
    "NextShutdownDay": [5, 10, 15, 20, 25]
  }
}
```

## Running the program

### Requirements
1. `appsettings.json` must exist and be filled out. It is placed in the root folder.
2. A valid x509 certificate with its private key. It is looked for in this order, and the first place with a valid one is used:
    1. the file in `CertificatePath`, if set
    2. `CurrentUser\My`, for the account running the program
    3. `WINDOWS` `LocalMachine\My`

   In the stores, the subject must match `CertificateSubject`. If several are valid, the one that expires last is used.
3. A `Description.json` file must exist in the root folder.

#### Generating a PFX certificate:
To create a self-signed, passwordless PFX file with a specific subject name:
1. Generate a private key and self-signed certificate
    - NOTE: You can change the days and the certificate name.
```bash
openssl req -x509 -newkey rsa:2048 -keyout key.pem -out cert.pem -days 365 -nodes -subj "/CN=my-certificate-subject"
```
2. Bundle into a passwordless PFX (PKCS#12) file:
```bash
openssl pkcs12 -export -out my-certificate.pfx -inkey key.pem -in cert.pem -passout pass:
```
3. `WINDOWS` Importing into the certificate store:
```powershell
$pfxPath = "C:\path\to\my-certificate.pfx"
$securePassword = ConvertTo-SecureString -String "" -AsPlainText -Force

Import-PfxCertificate -FilePath $pfxPath `
                      -Password $securePassword `
                      -CertStoreLocation Cert:\LocalMachine\My `
                      -Exportable
```
Importing into `LocalMachine` requires an administrator, and the account running the program needs read access to the private key. To avoid both, import with `Cert:\CurrentUser\My` while logged in as that account.

### Stored device key
After provisioning, the Azure device key is saved encrypted in `Data/cloudpersistence.json`.
- `WINDOWS` It is encrypted with DPAPI for the account running the program. After changing that account or moving to another machine, the device is provisioned again automatically, which requires the certificate and Key Vault access.
- On other systems it is encrypted with AES-256-GCM. The encryption key is in `Data/cloudpersistence.key`, readable only by the account running the program. Do not copy or back up the two files together.

If IoT Hub rejects the stored key, the device is provisioned again automatically, at most once per hour. This also requires the certificate and Key Vault access.

If no valid certificate is found, the program logs a warning and keeps polling. It can only send to Azure while the stored key works. A certificate installed or renewed later is found without a restart.

### Capturing and replaying responses
For development: save what real controllers answer, then work with those answers without contacting them. Two settings in the `Recording` section decide what happens to each command:

| Capture | Replay | What happens to a command | Sent to Azure |
|---|---|---|---|
| `false` | `false` | Normal operation. It is sent to the controller, and nothing is saved. | Yes |
| `true` | `false` | It is sent to the controller, and the response is saved. | **Yes** |
| `true` | `true` | It is answered with the saved response. Without a usable one, it is sent to the controller and the response is saved. | No |
| `false` | `true` | It is answered with the saved response. Without one it fails. **No controller is ever contacted.** | No |

#### Typical use
1. Add the controllers to `Bms`, and set both `Capture` and `Replay` to `true`. This collects responses without sending anything to Azure, and asks for most things only once.
2. Run the program for a few minutes, then stop it with Ctrl+C. The first full round takes about `RequestDelaySeconds` per command, so a large controller may need longer. The next run continues with what is missing.
3. Set `Capture` to `false` to work offline with the same entries in `Bms`.

**While `Capture` is `true`, the program contacts the real controllers in `Bms`**, with the usual pauses and protections.

#### Where the files are
The files are in `Data/Raw`, in the folder the program runs in. With `dotnet run --project src/BmsGateway.App`, that is `src/BmsGateway.App`, and the settings are read from there too.
- `captures.db`: the saved responses.
- `replay.db`: the telemetry from a replay, used instead of `Data/database.db`. It is emptied at every start with `Replay` on.

#### Good to know
- A replay uses the newest usable response. If there are only errors, it repeats the newest error when `Capture` is `false`, and asks the controller again when it is `true`.
- Saved responses are not refreshed while `Replay` is `true`. To get new ones, set it to `false` or delete `Data/Raw`.
- A response that is the same as the previous one is not saved again. Of the others, the newest `MaxResponsesPerCommand` are kept.
- With both on, an E3 is still asked for a new session, because it would refuse a saved one. It must therefore be reachable.
- Responses are found by controller type, IP and command. To use captures from another machine, stop the program there, copy its `Data/Raw` folder, and use the same types and IPs in `Bms`.
- Not saved: timeouts and incomplete responses, errors that were followed by a retry or by a timeout while waiting for one, and sometimes the last response of a controller when the program stops.
- The security code of a Veeder-Root console is never saved.

#### Searching the captures
The `captures` command prints matching responses as JSON, newest first. It never starts polling.
```bash
dotnet run --project src/BmsGateway.App -- captures --ip 192.0.2.1 --contains "ANTISWEAT" --since 2026-12-31
```
All options are optional:
- `--ip`: only this controller.
- `--command`: only commands that contain this text, such as `read_sensors`.
- `--contains`: only responses that contain this text.
- `--since`: only responses seen since this local date or time.
- `--limit`: the number of responses. The default is 20.

`captures.db` can also be opened with any SQLite program. The view `Captures` shows the responses as text.

### Running natively (cross-platform)
To run the project natively, you must have `.NET` runtime/SDK `>=10.0`.
To run the program via CLI, run:

```bash
dotnet run --project src/BmsGateway.App
```
### Running as Windows EXE
To package this program as a windows executable file, run:

```bash
dotnet publish src/BmsGateway.App/BmsGateway.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false
```
The program can now be run as an executable file without needing .NET installed on the system explicitly. The program is also capable of running headless.