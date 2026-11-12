namespace BmsGateway.Cloud.Azure;

public sealed record DeviceProvisioningResult
(
    string RegistrationId,
    string DeviceId,
    string AssignedHub,
    string DeviceKey,
    DateTimeOffset ProvisionedAt
);
