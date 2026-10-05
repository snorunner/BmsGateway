# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [2.0.0] - 2026-10-05

### Added
- Secure persistent DPS registration storage to minimize calls to DPS
- Base64-encoded, ztsd-compressed payload size reduction
- Dynamic and configurable request failure ratios to circuit break BMS connections

### Changed
- Retries are now handled by native HttpClientFactory and Polly
- Circuit breaking is now handled by native HttpClientFactory and Polly
- appsettings.json configuration arguments
- Retry behavior when attempting a particular request
- Now only sends compressed payloads
- Retries now have exponential backoff enabled

### Removed
- Blazor WebServer and associated WebUI componentry
- Informational SQL logs from EntityFrameworkCore

### To-Do
- Add compression

### Gemini Summary
🏗️ 1. Understanding of the ProjectCore Objective: Build a resilient, transport-agnostic Gateway application to poll and communicate with multiple Building Management System (BMS) edge devices (Danfoss, Emerson E2, and Emerson E3 controllers) distributed across $N$ distinct IP endpoints.Architecture Pattern: A layered, stack-based composition model:$$\text{Background Polling Worker} \rightarrow \text{Protocol (Payload Builder)} \rightarrow \text{Transport (State \& Cooldown Wrapper)} \rightarrow \text{HttpClientFactory + Polly (Resilience / Sockets)}$$Workflow Goal: Read a JSON settings file, dynamically configure endpoints, manage continuous polling loops with rate-limiting cooldowns, record outcomes to a database, and handle edge cases gracefully without socket exhaustion.✅ 2. What We Accomplished & VerifiedDynamic Transport Extensions (TransportExtensions.cs):Built modular configuration extensions to parse vendor types (Danfoss, E2, E3) and dynamically register named HttpClient instances paired with low-level SocketsHttpHandler settings (Keep-Alives, compression, connection limits).Resilient Polly Pipeline Configuration:Configured explicit Polly v8 resilience pipelines with Exponential Backoff, Jitter, and Circuit Breakers.Verified transparent state transition logging (OnOpened, OnClosed, OnHalfOpened, and retry attempts) to ensure transparency over device health.Refactored HttpTransport Wrapper:Integrated IHttpClientFactory resolution via string names (httpClientName).Added a thread-safe SemaphoreSlim around state machine transitions using Stateless.Built-in mandatory post-request Cooldown Delay (_requestDelay) inside the finally block to enforce polling rate limits regardless of request success or failure.🚀 3. What We Need to Do Next (The Roadmap)When you return to this project, here are the logical next steps to finish the pipeline:Implement the Protocol Layer (IBmsProtocol):Create a protocol abstraction interface (IBmsProtocol) with implementations for Danfoss (XML endpoints), Emerson E2 (JSON-RPC), and Emerson E3 to construct bespoke HttpRequestMessage bodies dynamically.Build the Background Polling Coordinator / Worker:Wire up the background service that iterates over your configured BMS records, instantiates your protocol builders and HttpTransport stacks, and executes the continuous polling loops safely with cancellation token support.Database Integration:Wire up a scoped database context (IDbContext / Entity Framework Core) inside the worker loop to persist telemetry and communication results.