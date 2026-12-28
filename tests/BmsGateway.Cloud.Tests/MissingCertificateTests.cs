using System.Security.Cryptography.X509Certificates;
using BmsGateway.Cloud.Abstractions;
using BmsGateway.Cloud.Auth;
using BmsGateway.Cloud.Azure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Cloud.Tests;

/// <summary>The certificate is only needed to provision the device, not to use a stored key.</summary>
public sealed class MissingCertificateTests
{
    private static readonly DeviceProvisioningResult Stored =
        new("device", "device", "hub.example.test", "stored-key", DateTimeOffset.UnixEpoch);

    private readonly MissingCertificate _certificates = new();
    private readonly WarningCounter _logger = new();

    private DeviceProvisioningService CreateProvisioning(DeviceProvisioningResult? stored) =>
        new(
            new KeyVaultService(_certificates, "vault", "tenant", "client", "secret", _logger),
            new FixedStore(stored),
            "device",
            "scope",
            NullLogger<DeviceProvisioningService>.Instance);

    [Fact]
    public async Task The_stored_key_is_used_without_a_certificate()
    {
        var provisioning = CreateProvisioning(Stored);

        Assert.Equal(Stored, await provisioning.GetOrProvisionAsync());
    }

    [Fact]
    public void A_missing_certificate_is_logged_as_a_warning_at_startup()
    {
        CreateProvisioning(Stored);

        Assert.Equal(1, _logger.Warnings);
    }

    // So that installing the certificate is enough, without a restart.
    [Fact]
    public async Task Provisioning_without_a_certificate_fails_and_looks_for_it_again_each_time()
    {
        var provisioning = CreateProvisioning(stored: null);
        var searchesAtStartup = _certificates.Searches;

        await Assert.ThrowsAsync<InvalidOperationException>(() => provisioning.GetOrProvisionAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => provisioning.GetOrProvisionAsync());

        Assert.Equal(searchesAtStartup + 2, _certificates.Searches);
    }

    private sealed class MissingCertificate : ICertificateProvider
    {
        public int Searches { get; private set; }

        public X509Certificate2 GetX509Certificate2()
        {
            Searches++;
            throw new InvalidOperationException("No valid certificates were found");
        }
    }

    private sealed class FixedStore(DeviceProvisioningResult? stored) : IDeviceProvisioningStore
    {
        public Task<DeviceProvisioningResult?> GetAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(stored);

        public Task SaveAsync(DeviceProvisioningResult result, CancellationToken ct = default) =>
            throw new InvalidOperationException("Nothing should be provisioned.");
    }

    private sealed class WarningCounter : ILogger<KeyVaultService>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings++;
        }
    }
}
