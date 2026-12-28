using System.ComponentModel.DataAnnotations;
namespace BmsGateway.App.Options;

public class RuntimeOptions : IValidatableObject
{
    public const string SectionName = "Runtime";

    // Just under 50 days, the longest that Task.Delay supports.
    internal const int LongestRuntimeHours = 1193;

    [Required]
    public bool UseMaximumRuntime { get; set; } = false;

    public int MaxRuntimeHours { get; set; } = 1;

    [Required]
    public List<int> NextShutdownDay { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // The rest of this section has no effect when the maximum runtime is off.
        if (!UseMaximumRuntime)
        {
            yield break;
        }

        if (MaxRuntimeHours is < 0 or > LongestRuntimeHours)
        {
            yield return new ValidationResult(
                $"The field {nameof(MaxRuntimeHours)} must be between 0 and {LongestRuntimeHours}.",
                [nameof(MaxRuntimeHours)]);
        }

        if (NextShutdownDay.Any(day => day is < 1 or > 28))
        {
            yield return new ValidationResult(
                $"The {nameof(NextShutdownDay)} values must be between 1 and 28.",
                [nameof(NextShutdownDay)]);
        }
    }
}