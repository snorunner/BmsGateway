using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public class RuntimeOptions
{
    public const string SectionName = "Runtime";

    [Required]
    public bool UseMaximumRuntime { get; set; } = false;

    [Range(0, int.MaxValue)]
    public int MaxRuntimeHours { get; set; } = 1;

    [Required]
    public List<int> NextShutdownDay { get; set; } = [28];
}