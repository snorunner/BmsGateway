namespace BmsGateway.Cloud.Persistence.Sqlite;

public sealed class DeviceProvisioningEntity
{
    public required string RegistrationId { get; set; }
    public required string DeviceId { get; set; }
    public required string AssignedHub { get; set; }
    public DateTimeOffset ProvisionedAt { get; set; }
}
