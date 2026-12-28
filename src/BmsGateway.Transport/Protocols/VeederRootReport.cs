namespace BmsGateway.Transport.Protocols;

/// <summary>
/// The reports that can be requested from a Veeder-Root console. All of them only read. The console also has
/// commands that change settings, start leak tests or erase data, and none of those may be added here.
/// </summary>
/// <remarks>The values are the function numbers from the manual, which are hexadecimal.</remarks>
public enum VeederRootReport
{
    ActiveAlarms = 0x101,
    TankInventory = 0x201,
    TankStatus = 0x205,
    LiquidSensors = 0x301,
    Units = 0x505,
    TankLabels = 0x602,
    SoftwareVersion = 0x902
}
