# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [2.3.1] - 2026-10-21

### Fixed
- Issue where Shutdown day would always overwrite runtime hours.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.

## [2.3.0] - 2026-10-20

### Changed
- `health.json` only dumps when down == total.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.

## [2.2.0] - 2026-10-19

### Added
- Local Health/health.json dump file.
- NextShutdownDay option within "Runtime" section (Array<int> type) for specifying next shutdown day. Will fail if any day > 28. Will default to 28 if the only day provided is the current day of month.

### Changed
- Error file remove function will now also remove the Error/ folder.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.

## [2.1.2] - 2026-10-08

### Added
- Error file remove function.

### Changed
- Error files now removed on startup, if they exist.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.

## [2.1.1] - 2026-10-06

### Added
- Error files.

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.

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

### Future
- Add VFD information from Danfoss.
- Verify/add modbus lighting data from Danfoss.
- Determine use and exact function of "list" command.