using System.Net;
using System.Text;
using BmsGateway.App.Extensions;
using BmsGateway.App.Options;
using BmsGateway.App.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BmsGateway.App.Tests;

/// <summary>
/// Invalid settings must stop the host before any worker runs, because the workers start polling at once.
/// The host contains only the settings and a stand-in worker, so nothing reaches the network.
/// </summary>
public sealed class SettingsValidationTests
{
    private const string ValidSettings = """
        {
          "Logger": { "MinimumLevel": "Information", "FilePath": "logs/app.log", "FileSizeLimitBytes": 1000000, "RetainedFileCountLimit": 3 },
          "Azure": {
            "TenantId": "tenant", "ClientId": "client", "DeviceId": "device", "ScopeId": "scope",
            "SecretName": "secret", "VaultName": "vault", "CertificateSubject": "subject", "UseZstdBase64Compression": true
          },
          "Communication": {
            "KeepAlive": false, "RequestDelaySeconds": 1, "RequestTimeoutSeconds": 15,
            "RequestRetryCount": 2, "PauseFailureRatio": 0.8, "CircuitBreakDurationSeconds": 1800
          },
          "Bms": {
            "Entries": [
              { "Ip": "192.0.2.1", "BmsType": "Danfoss" },
              { "Ip": "192.0.2.2", "BmsType": "EmersonE2" }
            ]
          },
          "Runtime": { "UseMaximumRuntime": true, "MaxRuntimeHours": 1000, "NextShutdownDay": [5, 28] }
        }
        """;

    private static async Task<(Exception? Error, bool WorkerStarted, string Log)> StartAsync(
        string json,
        params (string Key, string? Value)[] overrides)
    {
        var worker = new FakeWorker();
        var log = new CapturingLoggerProvider();

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        builder.Configuration.AddInMemoryCollection(overrides.ToDictionary(o => o.Key, o => o.Value));
        builder.Logging.AddProvider(log);
        builder.AddSettings();
        builder.Services.AddSingleton<IHostedService>(worker);

        using var host = builder.Build();
        var error = await Record.ExceptionAsync(() => host.StartAsync());

        if (error is null)
            await host.StopAsync();

        return (error, worker.Started, log.Text);
    }

    private static async Task AssertRefusedAsync(string setting, params (string Key, string? Value)[] overrides)
    {
        var (error, workerStarted, log) = await StartAsync(ValidSettings, overrides);

        Assert.IsType<OptionsValidationException>(error);
        Assert.Contains(setting, error.Message);
        Assert.False(workerStarted);

        // Program.cs does not log the exception itself, so the host has to.
        Assert.Contains(setting, log);
    }

    [Theory]
    [InlineData("Communication:RequestDelaySeconds", "0")]
    [InlineData("Communication:RequestDelaySeconds", "61")]
    [InlineData("Communication:RequestTimeoutSeconds", "0")]
    [InlineData("Communication:RequestTimeoutSeconds", "121")]
    [InlineData("Communication:RequestRetryCount", "0")]
    [InlineData("Communication:RequestRetryCount", "11")]
    [InlineData("Communication:PauseFailureRatio", "0")]
    [InlineData("Communication:PauseFailureRatio", "1.01")]
    [InlineData("Communication:CircuitBreakDurationSeconds", "299")]
    [InlineData("Communication:CircuitBreakDurationSeconds", "14401")]
    [InlineData("Logger:FilePath", "")]
    [InlineData("Logger:FileSizeLimitBytes", "99999")]
    [InlineData("Logger:FileSizeLimitBytes", "50000001")]
    [InlineData("Logger:RetainedFileCountLimit", "0")]
    [InlineData("Logger:RetainedFileCountLimit", "101")]
    [InlineData("Azure:DeviceId", "")]
    [InlineData("Recording:MaxResponsesPerCommand", "0")]
    [InlineData("Recording:MaxResponsesPerCommand", "1001")]
    [InlineData("Runtime:MaxRuntimeHours", "0")]
    [InlineData("Runtime:MaxRuntimeHours", "1001")]
    public Task A_value_outside_its_limits_is_refused(string key, string value) =>
        AssertRefusedAsync(key.Split(':')[^1], (key, value));

    [Theory]
    [InlineData("")]
    [InlineData("controller")]
    [InlineData("http://192.0.2.2")]
    [InlineData("192.0.2.2:80")]
    [InlineData("192.0.2.256")]
    [InlineData("::1")]
    [InlineData("192.0.2")] // Read as 192.0.0.2.
    [InlineData("192.0.2.010")] // Read as octal, so 192.0.2.8.
    [InlineData(" 192.0.2.1")] // Would get past the check for duplicate IPs.
    public Task An_invalid_ip_is_refused(string ip) =>
        AssertRefusedAsync("Entries[1]", ("Bms:Entries:1:Ip", ip));

    [Theory]
    [InlineData("VeederRootTls350", "Port", "0")]
    [InlineData("VeederRootTls350", "Port", "65536")]
    [InlineData("VeederRootTls350", "SecurityCode", "12345")]
    [InlineData("VeederRootTls350", "SecurityCode", "S3CRET7")]
    [InlineData("VeederRootTls350", "SecurityCode", "S3CRé7")]
    [InlineData("EmersonE2", "Port", "10001")] // Would be ignored.
    [InlineData("EmersonE2", "SecurityCode", "S3CRET")]
    public async Task An_invalid_port_or_security_code_is_refused(string type, string setting, string value)
    {
        (string, string?)[] overrides = [("Bms:Entries:1:BmsType", type), ($"Bms:Entries:1:{setting}", value)];

        await AssertRefusedAsync(setting, overrides);

        if (setting == "SecurityCode")
            Assert.DoesNotContain(value, (await StartAsync(ValidSettings, overrides)).Log);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("1", "")]
    [InlineData("65535", "12 {}~")]
    public async Task A_valid_port_and_security_code_are_accepted(string? port, string? securityCode)
    {
        var (error, workerStarted, _) = await StartAsync(
            ValidSettings,
            ("Bms:Entries:1:BmsType", "VeederRootTls350"),
            ("Bms:Entries:1:Port", port),
            ("Bms:Entries:1:SecurityCode", securityCode));

        Assert.Null(error);
        Assert.True(workerStarted);
    }

    [Fact]
    public void The_security_code_is_not_in_the_text_of_an_entry() =>
        Assert.DoesNotContain("S3CRET", new BmsRecord { SecurityCode = "S3CRET" }.ToString());

    [Theory]
    [InlineData("0")]
    [InlineData("29")]
    [InlineData("-5")]
    public Task An_invalid_shutdown_day_is_refused(string day) =>
        AssertRefusedAsync("NextShutdownDay", ("Runtime:NextShutdownDay:1", day));

    [Theory]
    [InlineData("Runtime:NextShutdownDay:1", "31")]
    [InlineData("Runtime:MaxRuntimeHours", "2147483647")]
    public async Task Runtime_limits_are_ignored_when_maximum_runtime_is_off(string key, string value)
    {
        var (error, workerStarted, _) = await StartAsync(
            ValidSettings, ("Runtime:UseMaximumRuntime", "false"), (key, value));

        Assert.Null(error);
        Assert.True(workerStarted);
    }

    [Theory]
    [InlineData(ValidSettings)]
    [InlineData("{}")]
    [InlineData("""{ "Bms": { "Entries": [] }, "Runtime": { "UseMaximumRuntime": true, "NextShutdownDay": [] } }""")]
    public async Task Valid_and_omitted_settings_are_accepted(string json)
    {
        var (error, workerStarted, _) = await StartAsync(json);

        Assert.Null(error);
        Assert.True(workerStarted);
    }

    [Theory]
    [InlineData("Runtime:MaxRuntimeHours", "1")]
    [InlineData("Runtime:NextShutdownDay:0", "1")]
    [InlineData("Logger:FileSizeLimitBytes", "100000")]
    [InlineData("Logger:FileSizeLimitBytes", "50000000")]
    [InlineData("Logger:RetainedFileCountLimit", "1")]
    [InlineData("Logger:RetainedFileCountLimit", "100")]
    public async Task A_value_at_its_limit_is_accepted(string key, string value)
    {
        var (error, _, _) = await StartAsync(ValidSettings, (key, value));

        Assert.Null(error);
    }

    /// <summary>The pipeline has limits of its own, which only show when the first request is sent.</summary>
    [Theory]
    [InlineData("1", "1", "1", "0.01", "300")]
    [InlineData("60", "120", "10", "1", "14400")]
    public async Task Requests_work_with_every_communication_setting_at_its_limit(
        string delay, string timeout, string retries, string ratio, string breakDuration)
    {
        const string ip = "192.0.2.1";
        var controller = FakeController.Returning(HttpStatusCode.OK);

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bms:Entries:0:Ip"] = ip,
            ["Communication:RequestDelaySeconds"] = delay,
            ["Communication:RequestTimeoutSeconds"] = timeout,
            ["Communication:RequestRetryCount"] = retries,
            ["Communication:PauseFailureRatio"] = ratio,
            ["Communication:CircuitBreakDurationSeconds"] = breakDuration
        });
        builder.AddSettings();
        builder.AddTransports();
        builder.Services.AddHttpClient(ip).ConfigurePrimaryHttpMessageHandler(() => controller);

        using var host = builder.Build();
        await host.StartAsync();
        using var response = await host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ip).GetAsync("");
        await host.StopAsync();

        Assert.Equal(1, controller.RequestCount);
    }

    [Fact]
    public async Task The_longest_runtime_does_not_stop_the_program()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Runtime:UseMaximumRuntime"] = "true",
            ["Runtime:MaxRuntimeHours"] = "1000"
        });
        builder.AddSettings();
        builder.Services.AddHostedService<MaximumLifetimeWorker>();

        using var host = builder.Build();
        await host.StartAsync();
        var worker = Assert.IsType<MaximumLifetimeWorker>(host.Services.GetRequiredService<IHostedService>());
        await Task.WhenAny(worker.ExecuteTask!, Task.Delay(500));

        Assert.False(worker.ExecuteTask!.IsCompleted);
        await host.StopAsync();
    }

    private sealed class FakeWorker : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        private readonly StringBuilder _text = new();

        public string Text => _text.ToString();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _text.AppendLine($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
