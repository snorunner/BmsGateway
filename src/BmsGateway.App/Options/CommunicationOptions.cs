using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class CommunicationOptions
{
    public const string SectionName = "Communication";

    public bool KeepAlive { get; set; } = false;

    [Range(1, 60)]
    public int RequestDelaySeconds { get; set; } = 2;

    // Giving up too early only sends the next request to a controller that is still busy with this one.
    [Range(5, 120)]
    public int RequestTimeoutSeconds { get; set; } = 5;

    [Range(1, 5)]
    public int RequestRetryCount { get; set; } = 5;

    // At 1.00, a single success would keep a failing controller from being paused.
    [Range(0.1, 0.9)]
    public double PauseFailureRatio { get; set; } = 0.8;

    [Range(300, 14_400)]
    public int CircuitBreakDurationSeconds { get; set; } = 1800;
}