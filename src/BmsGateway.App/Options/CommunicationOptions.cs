using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class CommunicationOptions
{
    public const string SectionName = "Communication";

    [Range(1, int.MaxValue)]
    public int RequestDelaySeconds { get; set; } = 2;

    [Range(1, int.MaxValue)]
    public int RequestTimeoutSeconds { get; set; } = 5;

    [Range(1, int.MaxValue)]
    public int MaxConsecutiveFaultsPauseThreshold { get; set; } = 5;

    [Range(1, int.MaxValue)]
    public int MaxConsecutiveFaultsStopThreshold { get; set; } = 10;
}