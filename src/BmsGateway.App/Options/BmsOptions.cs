using Microsoft.Extensions.Options;

namespace BmsGateway.App.Options;

public sealed class BmsOptions
{
    public const string SectionName = "Bms";

    [ValidateEnumeratedItems]
    public List<BmsRecord> Entries { get; set; } = [];
}
