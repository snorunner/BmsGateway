using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class CommunicationOptions
{
    public const string SectionName = "Communication";

    public bool KeepAlive { get; set; } = false;

    [Range(1, 60)]
    public int RequestDelaySeconds { get; set; } = 2;

    [Range(1, 120)]
    public int RequestTimeoutSeconds { get; set; } = 5;

    [Range(1, 10)]
    public int RequestRetryCount { get; set; } = 5;

    [Range(0.01, 1.00)]
    public double PauseFailureRatio { get; set; } = 0.8;

    [Range(300, 14_400)]
    public int CircuitBreakDurationSeconds { get; set; } = 1800;

    /// <summary>The same settings, but with at least the given pause. For types that need a longer one.</summary>
    internal CommunicationOptions WithMinimumDelay(int seconds)
    {
        var copy = (CommunicationOptions)MemberwiseClone();
        copy.RequestDelaySeconds = Math.Max(RequestDelaySeconds, seconds);
        return copy;
    }
}