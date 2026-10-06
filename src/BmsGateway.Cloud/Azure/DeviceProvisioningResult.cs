using static System.Runtime.InteropServices.JavaScript.JSType;
namespace BmsGateway.Cloud.Azure;

public sealed record DeviceProvisioningResult
(
    string RegistrationId,
    string DeviceId,
    string AssignedHub,
    string DeviceKey,
    DateTimeOffset ProvisionedAt
);
