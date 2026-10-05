namespace BmsGateway.App.Options;

public sealed class BmsOptions
{
    public const string SectionName = "Bms";

    public List<BmsRecord> Entries { get; set; } = [];
}
