using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public class RuntimeOptions : IValidatableObject
{
    public const string SectionName = "Runtime";

    [Required]
    public bool UseMaximumRuntime { get; set; } = false;

    [Range(0, int.MaxValue)]
    public int MaxRuntimeHours { get; set; } = 1;

    [Required]
    public List<int> NextShutdownDay { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // The rest of this section has no effect when the maximum runtime is off.
        if (UseMaximumRuntime && NextShutdownDay.Any(day => day is < 1 or > 28))
        {
            yield return new ValidationResult(
                $"The {nameof(NextShutdownDay)} values must be between 1 and 28.",
                [nameof(NextShutdownDay)]);
        }
    }
}