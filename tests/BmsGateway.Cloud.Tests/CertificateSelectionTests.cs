using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BmsGateway.App.Extensions;
using BmsGateway.App.Options;
using BmsGateway.Cloud.Auth;
using BmsGateway.Cloud.Azure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Cloud.Tests;

/// <summary>Uses generated certificates. Nothing is added to a certificate store.</summary>
public sealed class CertificateSelectionTests : IDisposable
{
    private const string Subject = "bmsgateway-test-certificate";

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly string _folder = Directory.CreateTempSubdirectory("bmsgateway-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static X509Certificate2 Create(double fromDays, double toDays, string subject = Subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(Now.AddDays(fromDays), Now.AddDays(toDays));
    }

    private string Save(X509Certificate2 certificate)
    {
        var path = Path.Combine(_folder, "certificate.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
        return path;
    }

    private static ICertificateProvider CreateProvider(string? path)
    {
        var services = new ServiceCollection().AddLogging().AddCloudServices();
        services.Configure<AzureOptions>(o =>
        {
            o.CertificateSubject = Subject;
            o.CertificatePath = path;
        });
        return services.BuildServiceProvider().GetRequiredService<ICertificateProvider>();
    }

    [Fact]
    public void An_expired_certificate_is_not_chosen_over_its_replacement()
    {
        using var expired = Create(-400, -1);
        using var replacement = Create(-10, 300);

        Assert.Same(replacement, CertificateValidator.SelectBest([expired, replacement], Subject, Now));
    }

    [Fact]
    public void The_valid_certificate_that_expires_last_is_chosen()
    {
        using var old = Create(-300, 30);
        using var renewed = Create(-10, 300);
        using var future = Create(10, 900);

        Assert.Same(renewed, CertificateValidator.SelectBest([old, renewed, future], Subject, Now));
    }

    [Fact]
    public void Nothing_is_chosen_when_every_certificate_is_expired()
    {
        using var expired = Create(-400, -1);

        Assert.Null(CertificateValidator.SelectBest([expired], Subject, Now));
    }

    [Fact]
    public void A_certificate_without_a_private_key_is_not_chosen()
    {
        using var certificate = Create(-10, 300);
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);

        Assert.Null(CertificateValidator.SelectBest([publicOnly], Subject, Now));
    }

    // The store also returns certificates whose subject only contains the name.
    [Fact]
    public void An_exact_subject_is_preferred_over_a_newer_similar_one()
    {
        using var exact = Create(-10, 30);
        using var similar = Create(-10, 300, Subject + "-other");

        Assert.Same(exact, CertificateValidator.SelectBest([similar, exact], Subject, Now));
    }

    // Certificate dates are in local time, so this only fails in a time zone other than UTC.
    [Fact]
    public void Validity_does_not_depend_on_the_time_zone()
    {
        using var certificate = Create(-1, 1);
        var minute = TimeSpan.FromMinutes(1);

        Assert.True(CertificateValidator.IsValid(certificate, Now.AddDays(-1) + minute));
        Assert.False(CertificateValidator.IsValid(certificate, Now.AddDays(-1) - minute));
        Assert.True(CertificateValidator.IsValid(certificate, Now.AddDays(1) - minute));
        Assert.False(CertificateValidator.IsValid(certificate, Now.AddDays(1) + minute));
    }

    [Fact]
    public void The_configured_file_is_used()
    {
        using var certificate = Create(-10, 300);

        using var found = CreateProvider(Save(certificate)).GetX509Certificate2();

        Assert.Equal(certificate.Thumbprint, found.Thumbprint);
        Assert.True(found.HasPrivateKey);
    }

    [Fact]
    public void An_expired_file_is_not_used()
    {
        using var expired = Create(-400, -1);

        Assert.Throws<InvalidOperationException>(() => CreateProvider(Save(expired)).GetX509Certificate2());
    }

    [Fact]
    public void The_next_source_is_used_when_one_fails()
    {
        using var certificate = Create(-10, 300);
        var broken = Path.Combine(_folder, "broken.pfx");
        File.WriteAllText(broken, "not a certificate");

        var provider = new CertificateProvider([
            new PfxFileCertificateSource(broken, NullLogger<PfxFileCertificateSource>.Instance),
            new PfxFileCertificateSource(Save(certificate), NullLogger<PfxFileCertificateSource>.Instance)]);

        using var found = provider.GetX509Certificate2();

        Assert.Equal(certificate.Thumbprint, found.Thumbprint);
    }

    // The program runs for weeks, so the certificate can be replaced in the meantime.
    [Fact]
    public async Task The_certificate_is_looked_up_again_for_each_key_vault_request()
    {
        using var certificate = Create(-10, 300);
        var source = new ChangingSource { Current = certificate };
        var keyVault = new KeyVaultService(
            new CertificateProvider([source]), "vault", "tenant", "client", "secret", NullLogger<KeyVaultService>.Instance);

        // Fails before anything is sent.
        source.Current = null;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => keyVault.GetDeviceProvisioningEnrollmentGroupKeyAsync(new CancellationToken(canceled: true)));
    }

    private sealed class ChangingSource : ICertificateSource
    {
        public X509Certificate2? Current { get; set; }

        public X509Certificate2? LoadX509Certificate2() => Current;
    }
}
