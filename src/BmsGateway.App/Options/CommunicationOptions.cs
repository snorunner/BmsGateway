using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class CommunicationOptions
{
    public const string SectionName = "Communication";

    public bool KeepAlive { get; set; } = false;

    [Range(1, int.MaxValue)]
    public int RequestDelaySeconds { get; set; } = 2;

    [Range(1, int.MaxValue)]
    public int RequestTimeoutSeconds { get; set; } = 5;

    [Range(1, int.MaxValue)]
    public int RequestRetryCount { get; set; } = 5;

    [Range(0.01, 1.00)]
    public double PauseFailureRatio { get; set; } = 0.8;

    [Range(1, int.MaxValue)]
    public int CircuitBreakDurationSeconds { get; set; } = 1800;
}