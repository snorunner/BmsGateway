using System.ComponentModel.DataAnnotations;

namespace BmsGateway.App.Options;

/// <summary>For development: saves the raw responses of controllers, and answers commands with them.</summary>
public sealed class RecordingOptions
{
    public const string SectionName = "Recording";

    /// <summary>Saves every response.</summary>
    public bool Capture { get; set; } = false;

    /// <summary>
    /// Answers commands with saved responses, and sends nothing to Azure. A command without one is only sent to the
    /// controller if <see cref="Capture"/> is on too.
    /// </summary>
    public bool Replay { get; set; } = false;

    [Range(1, 1000)]
    public int MaxResponsesPerCommand { get; set; } = 20;
}
