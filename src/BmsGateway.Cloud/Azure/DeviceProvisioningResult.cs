namespace BmsGateway.Cloud.Azure;

public sealed record DeviceProvisioningResult
(
    string DeviceId,
    string AssignedHub
);
