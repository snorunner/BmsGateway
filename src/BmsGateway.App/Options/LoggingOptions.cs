using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class LoggingOptions
{
    public const string SectionName = "Logging";

    [Required]
    public string MinimumLevel { get; set; } = "Information";

    [Required]
    public string FilePath { get; set; } = "logs/app.log";

    [Range(1, long.MaxValue)]
    public long FileSizeLimitBytes { get; set; } = 1_000_000;

    [Range(1, int.MaxValue)]
    public int RetainedFileCountLimit { get; set; } = 3;
}
