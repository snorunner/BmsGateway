namespace BmsGateway.App.Options;

public record BmsRecord
{
    public string Ip { get; set; } = "127.0.0.1";
    public BmsType BmsType { get; set; } = BmsType.Danfoss;
}
