using BmsGateway.App.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BmsGateway.App.Tests;

/// <summary>
/// Builds the pipeline that <see cref="TransportExtensions.AddTransports"/> creates for real controllers,
/// with a <see cref="FakeController"/> in place of the network.
/// </summary>
internal static class PipelineHost
{
    public static IHost Create(
        TimeSpan? timeout,
        int retryCount,
        params (string Ip, FakeController Controller)[] controllers)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Communication:RequestDelaySeconds"] = "1",
            ["Communication:RequestTimeoutSeconds"] = "15",
            ["Communication:RequestRetryCount"] = retryCount.ToString(),
            ["Communication:PauseFailureRatio"] = "0.8",
            ["Communication:CircuitBreakDurationSeconds"] = "1800"
        };

        for (var i = 0; i < controllers.Length; i++)
        {
            settings[$"Bms:Entries:{i}:Ip"] = controllers[i].Ip;
            settings[$"Bms:Entries:{i}:BmsType"] = "EmersonE2";
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddTransports();

        foreach (var (ip, controller) in controllers)
        {
            var client = builder.Services.AddHttpClient(ip).ConfigurePrimaryHttpMessageHandler(() => controller);

            // Settings are in whole seconds. This only shortens the wait; the timeout works the same way.
            if (timeout is { } value)
                client.ConfigureHttpClient(c => c.Timeout = value);
        }

        return builder.Build();
    }
}
