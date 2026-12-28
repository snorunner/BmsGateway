using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public sealed class LoggingOptions
{
    public const string SectionName = "Logger";

    [Required]
    public string MinimumLevel { get; set; } = "Information";

    [Required]
    public string FilePath { get; set; } = "logs/app.log";

    [Range(100_000, 50_000_000)]
    public long FileSizeLimitBytes { get; set; } = 1_000_000;

    [Range(1, 100)]
    public int RetainedFileCountLimit { get; set; } = 3;
}
