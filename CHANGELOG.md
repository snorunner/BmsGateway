# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [2.7.0] - 2026-12-29

### Added
- Danfoss AK-SC 255 and 355, with the type `DanfossLegacy`: sensors, inputs, relays, variable outputs, racks, suction groups, circuits, condensers, air handlers, lighting, alarms, health and opening hours. Racks and air handlers have keys such as `equipment:COMPRESSOR:0` and `hvac:1`, because many of them have no address. The pause between requests is at least 4 seconds, even if `RequestDelaySeconds` is lower. Commands that the firmware does not know are only tried once a day. A 255 without the file `xml.cgi` answers 404 and cannot be read.
- **Work in progress:** Veeder-Root TLS-350 consoles behind a serial device server, with the type `VeederRootTls350`. Tank inventory, tank status, active alarms and liquid sensors are read once per minute, and the software version, units and product labels every 6 hours. Only commands that read are ever sent. Built from the manual and never tested with a real console, so do not use it in production yet.
- Optional `Port` and `SecurityCode` for each entry in `Bms`. They are refused for types that do not use them.
- Optional `Recording` section, for development. `Capture` saves raw responses in `Data/Raw/captures.db`, and `Replay` answers commands with them without contacting controllers or Azure. With both on, only commands without a saved response are sent.
- Danfoss leak detectors: the name, ppm value and alarm state of every zone, under keys such as `leak:n1:m3:p18:d1:z2`. The refrigerant (`refrigerant`) and, for types that report one, the error status of the detector itself (`detector_error`) are stored with each detector. `details_error` is the error number if the controller refuses that request. This takes one more request per cycle, plus one per detector, only for controllers that report having leak detectors.
- Danfoss drives (VFDs) on the field bus: all their read-only parameters, such as frequency, power, energy, running hours, temperatures and alarm words, under the name of the parameter. This takes one more request per drive and cycle, plus one per drive model and day, only for controllers that report having drives.
- Danfoss equipment details that the web interface shows: condenser fans with their VFD speed (`fans__inv_pct`, in tenths of a percent), compressors, suction and discharge pressures, cut-outs and defrost schedules, under keys such as `equipment:COND:nt2:1`. This takes one more request every 15 minutes, only for controllers with refrigeration.
- The health of Danfoss controllers under the key `system_status`: the number of nodes offline, a low battery, a cleared database, overrides, critical alarms and network failures. This takes one more request per cycle.
- The opening hours, time zone and holidays set in Danfoss controllers, under the keys `store_schedule` and `holidays`. This takes two more requests per day.
- The `captures` command, which searches the saved responses. Any other command is refused, so that a typing mistake does not start polling.

### Changed
- The pause after each request and the rest after a circuit break moved from `HttpTransport` to `PacedTransport`, so that connections other than HTTP can use them. Nothing changes for existing controllers.
- Each device type is now registered in one place, `DeviceTypeExtensions`.
- A failed request to an Emerson or Danfoss controller now logs a warning with the IP, the command and the reason: the status code, the timeout or connection error, or why the answer could not be read, with its first 200 characters. Previously the log only said that the poll step returned null.
- The health telemetry has a new field, `LastFailureReason`, with the last request that failed and the reason, for all controllers. It can contain the first 200 characters of an answer that could not be read.
- The unfinished type `Mock` is now refused before anything starts. Previously it only failed once polling was about to begin.
- The unfinished type `VeederRoot` is replaced by `VeederRootTls350`.

### Fixed
- Changes that could not be sent to Azure were missing until the next full frame, and a full frame that failed was not repeated for another hour. A message that fails is now sent once more in the next cycle, without repeating what arrived. If it fails again, it is dropped with a warning, so that it cannot hold up the rest. Its values are then sent when they change or with the next full frame.
- A value that changed while a full frame was being sent was missing until it changed again or until the next full frame. It is now in the next delta.
- The health telemetry could say `Healthy` for a controller that answered 500 or 503, or with something unreadable, and `ConsecutiveFailures` was often twice the number of failed requests. `Status`, `ConsecutiveFailures`, `LastSuccess` and `LastFailure` now come from the result of each request, counted once after its retries. Controllers with such problems now appear as `DegradedOrOpen`.
- The details of Danfoss alarms were missing when more than one alarm was active, and those of an old alarm could be requested again. Every active alarm is now read once, and again every hour while it stays active, with at most 10 per cycle. Previously a single alarm was read in every cycle.
- Most Danfoss lighting zones and all but one entry of each lighting panel were missing, because they were stored under the same key and overwrote each other. They now have the keys `lighting:zone1`, `lighting:panel1` and `lighting:breaker0`, instead of `nt255:n0:m0:p0` and `nt7:n1:m0:p0`. Relays keep their keys. The number of a breaker is its position in the controller's list, so it can change when breakers are added or removed. Each zone is now requested once per cycle instead of once per relay: fewer requests for zones with relays, but one for every zone on sites with lighting panels, where only one zone was requested before.
- `read_var_out` is no longer sent to Danfoss controllers without variable outputs, which only answered it with an error.
- Danfoss suction groups on every rack after the first, and all their circuits, were missing. They were requested with their number on the whole controller instead of their position on the rack, which the controller refuses. Sites with several racks now send more `read_circuit` requests, every 2 hours as before. On racks after the first, the keys now contain the position: the only group on rack 2 is `SuctionGroup:suctId1:rackId2`.

## [2.6.0] - 2026-12-28

### Added
- `SecureDeviceProvisioningStore`, with tests.
- `CLAUDE.md`.
- Optional `CertificatePath` setting in the `Azure` section: a PFX file without a password, used before the certificate stores. It replaces a path that was fixed in the code, so a development machine that relied on that path must now set it.

### Changed
- `CloudEdgeDeviceFactory` now receives its provisioning store from dependency injection instead of creating its own.
- An unreadable `cloudpersistence.json` now causes the device to be provisioned again instead of failing on every cycle.
- Polling now pauses for `CircuitBreakDurationSeconds` when a controller stops answering, sends incomplete responses, or returns 5XX. Previously only 4XX responses and connection errors counted as failures.
- The period over which failures are counted grows beyond 5 minutes when `RequestTimeoutSeconds` is long, so that polling can still pause.
- Retries now always wait at least `RequestDelaySeconds`. Previously random jitter could make them follow much sooner. The wait still doubles with each retry.
- The program now refuses to start, and logs the reason, when a setting is outside its documented limits, a required setting is empty, an IP is not a valid IPv4 address, or `NextShutdownDay` contains a day outside 1 to 28 while `UseMaximumRuntime` is on. Previously these limits were ignored, so a `RequestDelaySeconds` of 0 removed the pause between requests. Check the `appsettings.json` of existing sites before upgrading.
- Settings now have practical limits instead of accepting almost any number. The README lists them all.
  - `RequestDelaySeconds`: 1 to 60
  - `RequestTimeoutSeconds`: 1 to 120
  - `RequestRetryCount`: 1 to 10
  - `CircuitBreakDurationSeconds`: 300 to 14,400
  - `FileSizeLimitBytes`: 100,000 to 50,000,000
  - `RetainedFileCountLimit`: 1 to 100
  - `MaxRuntimeHours`: 1 to 1000 while `UseMaximumRuntime` is on. 0 no longer means that the setting is ignored.
- Old telemetry is now deleted per value, 3 days after a controller last reported it, instead of deleting everything every 3 days. This runs shortly after startup and before each full frame.
- Device lists that could not be read or stored are now requested again after 10 minutes, then after 20, 40 and so on, up to the normal 6 hours (Emerson) or 2 hours (Danfoss).
- A missing or expired certificate no longer stops the program. It logs a warning, keeps polling, and keeps sending to Azure if a device key is stored. A certificate installed or renewed later is found without a restart. The `E004` error file is therefore no longer written for a missing certificate.
- The certificate is now also looked for in `LocalMachine\My`, as the README describes, when `CurrentUser\My` has no valid one.

### Fixed
- Polling of most data could stop for up to 6 hours after each database cleanup, because the cleanup also deleted the device lists.
- Polling of most data could stop for up to 6 hours when a controller did not answer the first request for its device list.
- Danfoss suction groups were requested with the rack and suction IDs swapped, so groups where the two differ, and their circuits, were missing or wrong. Their device keys change: rack 1, suction 2 was stored as `SuctionGroup:suctId1:rackId2` and is now `SuctionGroup:suctId2:rackId1`. Values under the old keys expire within a week.
- Danfoss lists with exactly one item, such as a site with one HVAC unit or one sensor, were treated as empty, so that item and everything requested for it was missing.
- Nothing reached Azure anymore once IoT Hub rejected the stored device key, for example after a key rotation or after the device was moved to another hub, until `Data/cloudpersistence.json` was deleted by hand. The device is now provisioned again, at most once per hour, with the current enrollment group key. This requires the certificate and Key Vault access.
- The connection to IoT Hub is now closed after a failed send. Previously the old client was kept and could reconnect on its own, which could disconnect the new one because IoT Hub allows one connection per device.
- An expired certificate could be chosen over its replacement. Certificates that are expired, not valid yet or without a private key are now skipped, and the one that expires last is used.
- Certificate dates were compared in the wrong time zone, so a certificate file could be accepted or rejected some hours too early or too late.
- A device with more data than fits in one IoT Hub message was sent anyway and rejected, along with everything after it in the same frame. Its values are now divided over several messages. A single value that is too large by itself is skipped with a warning.

### Security
- The stored device key is now encrypted instead of scrambled with ROT13: DPAPI (current user) on Windows, AES-256-GCM with a separate key file on other systems. Existing files are upgraded when first read. Versions before this one cannot read the new format: delete `Data/cloudpersistence.json` before downgrading.

## [2.5.1] - 2026-12-16

### Added
- `e2-point-catalog.json`.

### Changed
- E2 protocol now uses `JsonSerializerOptions` with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` to read previously unobtainable information from the E2s.

## [2.4.0] - 2026-11-12

### Added
- Restart timestamp to health telemetry.
- DeviceKey is now scrambled when saving and unscrambled with loading preventing plain-text reading.
- For E2 systems, reading a `Device Absent from Network` within the last 5 minutes will attempt to throw a forced circuit break for that HTTP pipeline.

### Changed
- HTTP pipelines now consider 4XX responses to be failures (probably an anti-pattern).

## [2.3.4] - 2026-10-23

### Changed
- Always return 0 on exit.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.
- Dynamic backoff using Emerson E2 alarm data to avoid overloading.

## [2.3.3] - 2026-10-23

### Changed
- Change shutdown day to localtime instead of UTC.

## [2.3.2] - 2026-10-22

### Added
- Logging when maximum runtime is enabled, but date is not provided.

### Changed
- E2.GetMultiExpandedStatusAsync now chunks in batches of 35 properties to avoid over-packing of request payloads when large reads are required.

### Fixed
- Updated System.Security.Cryptography.Pkcs 9.0.11 to 9.0.21 to patch several moderate to severe vulnerabilities.
- Issue where default arguments in shutdown day would overwrite blank settings.

## [2.3.1] - 2026-10-21

### Fixed
- Issue where Shutdown day would always overwrite runtime hours.

## [2.3.0] - 2026-10-20

### Changed
- `health.json` only dumps when down == total.

## [2.2.0] - 2026-10-19

### Added
- Local Health/health.json dump file.
- NextShutdownDay option within "Runtime" section (Array<int> type) for specifying next shutdown day. Will fail if any day > 28. Will default to 28 if the only day provided is the current day of month.

### Changed
- Error file remove function will now also remove the Error/ folder.

## [2.1.2] - 2026-10-08

### Added
- Error file remove function.

### Changed
- Error files now removed on startup, if they exist.

## [2.1.1] - 2026-10-06

### Added
- Error files.

## [2.0.0] - 2026-10-05

### Added
- Secure persistent DPS registration storage to minimize calls to DPS.
- Azure DPS/cached results are able to retry dynamically.
- Base64-encoded, ztsd-compressed payload size reduction option.
- Dynamic and configurable request failure ratios to circuit break BMS connections.
- Duplicated IP filtering.
- Azure IoT device is now stateless compatible.
- HttpTransports are now stateless compatible.
- Health telemetry now piggybacks on iot send events, reducing message calls and billing.
- Health telemetry now hooks to pipelines via OpenTelemetry.
- Configuration for background services to stop host in the event of a rogue error.

### Changed
- Retries are now handled by native HttpClientFactory and Polly.
- Circuit breaking is now handled by native HttpClientFactory and Polly.
- appsettings.json configuration arguments overhauled.
- Retry behavior when attempting a particular request.
- Retries now have exponential backoff enabled.
- Retries now have jitter enabled.
- Ensuring database now wrapped under exit code logic.

### Removed
- Blazor WebServer and associated web componentry.
- Informational SQL logs from EntityFrameworkCore.
- Disabled experimental "list" command from Danfoss.
- Health telemetry interval (obsolete due to new piggyback logic).
- Manual lock

### To-Do
- Add error codes.