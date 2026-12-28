namespace BmsGateway.Transport.Protocols;

/// <summary>
/// The names of alarms by category and type, from the serial interface manual (576013-635 Rev. U, p. 41-46).
/// </summary>
internal static class VeederRootAlarmCatalog
{
    private const string TankCategory = "02";

    /// <summary>The name of a tank alarm, such as "Tank Low Product Alarm".</summary>
    public static string GetTankAlarm(string type) => GetName(TankCategory, type);

    /// <summary>The name of an alarm. Codes that are not in the manual are included in the name instead.</summary>
    public static string GetName(string category, string type)
    {
        var categoryName = Categories.GetValueOrDefault(category) ?? $"Category {category} Alarm";

        if (!Types.TryGetValue(category, out var types) || !types.TryGetValue(type, out var name))
            return $"{categoryName} {type}";

        // The manual lists these once for all kinds of sensors, so the name does not say which kind it is.
        return ReferenceEquals(types, SensorTypes)
            ? categoryName.Replace("Sensor Alarm", name)
            : name;
    }

    private static readonly Dictionary<string, string> Categories = new()
    {
        ["01"] = "System Alarm",
        ["02"] = "Tank Alarm",
        ["03"] = "Liquid Sensor Alarm",
        ["04"] = "Vapor Sensor Alarm",
        ["05"] = "Input Alarm",
        ["06"] = "Volumetric Line Leak Alarm",
        ["07"] = "Groundwater Sensor Alarm",
        ["08"] = "Type A Sensor Alarm",
        ["12"] = "Type B Sensor Alarm",
        ["13"] = "Universal Sensor Alarm",
        ["14"] = "Auto-Dial Fax Alarm",
        ["18"] = "Mechanical Dispenser Interface Alarm",
        ["19"] = "Electronic Dispenser Interface Alarm",
        ["20"] = "Product Alarm",
        ["21"] = "Pressure Line Leak Alarm",
        ["26"] = "Wireless PLLD Alarm",
        ["28"] = "Smart Sensor Alarm",
        ["29"] = "Modbus Alarm",
        ["30"] = "ISD Site Alarm",
        ["31"] = "ISD Hose Alarm",
        ["32"] = "ISD Vapor Flow Meter Alarm",
        ["33"] = "PMC Alarm",
        ["34"] = "Pump Relay Monitor Alarm",
        ["35"] = "VMCI Dispenser Interface Alarm",
        ["36"] = "VMC Alarm",
        ["99"] = "Externally Detected Alarm",
    };

    private static readonly Dictionary<string, string> SensorTypes = new()
    {
        ["02"] = "Sensor Setup Data Warning",
        ["03"] = "Sensor Fuel Alarm",
        ["04"] = "Sensor Out Alarm",
        ["05"] = "Sensor Short Alarm",
        ["06"] = "Sensor Water Alarm",
        ["07"] = "Sensor Water Out Alarm",
        ["08"] = "Sensor High Liquid Alarm",
        ["09"] = "Sensor Low Liquid Alarm",
        ["10"] = "Sensor Liquid Warning",
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Types = new()
    {
        ["01"] = new()
        {
            ["01"] = "Printer out of Paper",
            ["02"] = "Printer Error",
            ["03"] = "EEPROM Configuration Error",
            ["04"] = "Battery Off",
            ["05"] = "Too Many Tanks",
            ["06"] = "System Security Warning",
            ["07"] = "ROM Revision Warning",
            ["08"] = "Remote Display Communications Error",
            ["09"] = "Autodial Error",
            ["10"] = "Software Module Warning",
            ["11"] = "Tank Test Shutdown Warning",
            ["12"] = "Protective Cover Alarm",
            ["13"] = "BIR Shift Close Pending",
            ["14"] = "BIR Daily Close Pending",
            ["15"] = "PC(H8) Revision Warning",
            ["16"] = "System Self Test Error",
            ["17"] = "System Clock Incorrect Warning",
            ["18"] = "System Device Poll Timeout",
            ["19"] = "Maintenance Tracker NVMem Removed",
            ["20"] = "Maintenance Tracker Communication Module Removed",
        },
        ["02"] = new()
        {
            ["01"] = "Tank Setup Data Warning",
            ["02"] = "Tank Leak Alarm",
            ["03"] = "Tank High Water Alarm",
            ["04"] = "Tank Overfill Alarm",
            ["05"] = "Tank Low Product Alarm",
            ["06"] = "Tank Sudden Loss Alarm",
            ["07"] = "Tank High Product Alarm",
            ["08"] = "Tank Invalid Fuel Level Alarm",
            ["09"] = "Tank Probe Out Alarm",
            ["10"] = "Tank High Water Warning",
            ["11"] = "Tank Delivery Needed Warning",
            ["12"] = "Tank Maximum Product Alarm",
            ["13"] = "Tank Gross Leak Test Fail Alarm",
            ["14"] = "Tank Periodic Leak Test Fail Alarm",
            ["15"] = "Tank Annual Leak Test Fail Alarm",
            ["16"] = "Tank Periodic Test Needed Warning",
            ["17"] = "Tank Annual Test Needed Warning",
            ["18"] = "Tank Periodic Test Needed Alarm",
            ["19"] = "Tank Annual Test Needed Alarm",
            ["20"] = "Tank Leak Test Active",
            ["21"] = "Tank No CSLD Idle Time Warning",
            ["22"] = "Tank Siphon Break Active Warning",
            ["23"] = "Tank CSLD Rate Increase Warning",
            ["24"] = "Tank AccuChart Calibration Warning",
            ["25"] = "Tank HRM Reconciliation Warning",
            ["26"] = "Tank HRM Reconciliation Alarm",
            ["27"] = "Tank Cold Temperature Warning",
            ["28"] = "Tank Missing Delivery Ticket Warning",
            ["29"] = "Tank/Line Gross Leak Alarm",
            ["30"] = "Delivery Density Warning",
        },
        ["03"] = SensorTypes,
        ["04"] = SensorTypes,
        ["05"] = new()
        {
            ["01"] = "Input Setup Data Warning",
            ["02"] = "Input Normal",
            ["03"] = "Input Alarm",
        },
        ["06"] = new()
        {
            ["01"] = "VLLD Setup Data Warning",
            ["02"] = "VLLD Self Test Alarm",
            ["03"] = "VLLD Shutdown Alarm",
            ["04"] = "VLLD Leak Test Fail Alarm",
            ["05"] = "VLLD Selftest Invalid Warning",
            ["06"] = "VLLD Continuous Handle On Warning",
            ["07"] = "VLLD Gross Line Test Fail Alarm",
            ["08"] = "VLLD Gross Line Selftest Fail Alarm",
            ["09"] = "VLLD Gross Pump Test Fail Alarm",
            ["10"] = "VLLD Gross Pump Selftest Fail Alarm",
            ["11"] = "VLLD Periodic Test Needed Warning",
            ["12"] = "VLLD Annual Test Needed Warning",
            ["13"] = "VLLD Periodic Test Needed Alarm",
            ["14"] = "VLLD Annual Test Needed Alarm",
            ["15"] = "VLLD Periodic Line Test Fail Alarm",
            ["16"] = "VLLD Periodic Line Selftest Fail Alarm",
            ["17"] = "VLLD Periodic Pump Test Fail Alarm",
            ["18"] = "VLLD Periodic Pump Selftest Fail Alarm",
            ["19"] = "VLLD Annual Line Test Fail Alarm",
            ["20"] = "VLLD Annual Line Selftest Fail Alarm",
            ["21"] = "VLLD Annual Pump Test Fail Alarm",
            ["22"] = "VLLD Annual Pump Selftest Fail Alarm",
            ["23"] = "VLLD Pressure Warning",
            ["24"] = "VLLD Pressure Alarm",
            ["25"] = "VLLD Gross Test Fault Alarm",
            ["26"] = "VLLD Periodic Test Fault Alarm",
            ["27"] = "VLLD Annual Test Fault Alarm",
            ["28"] = "VLLD Fuel Out Alarm",
        },
        ["07"] = SensorTypes,
        ["08"] = SensorTypes,
        ["12"] = SensorTypes,
        ["13"] = SensorTypes,
        ["14"] = new()
        {
            ["01"] = "Autodial Setup Data Warning",
            ["02"] = "Autodial Failed Alarm",
            ["03"] = "Autodial Service Report Warning",
            ["04"] = "Autodial Alarm Clear Warning",
            ["05"] = "Autodial Delivery Report Warning",
        },
        ["18"] = new()
        {
            ["02"] = "DIM Disabled Alarm",
            ["03"] = "DIM Communication Failure Alarm",
            ["04"] = "DIM Transaction Alarm",
        },
        ["19"] = new()
        {
            ["02"] = "DIM Disabled Alarm",
            ["03"] = "DIM Communication Failure Alarm",
            ["04"] = "DIM Transaction Alarm",
        },
        ["20"] = new()
        {
            ["01"] = "BIR Setup Data Warning",
            ["02"] = "BIR Threshold Alarm",
            ["03"] = "BIR Close Shift Warning",
            ["04"] = "BIR Close Daily Warning",
        },
        ["21"] = new()
        {
            ["01"] = "PLLD Setup Data Warning",
            ["02"] = "PLLD Gross Test Fail Alarm",
            ["03"] = "PLLD Annual Test Fail Alarm",
            ["04"] = "PLLD Periodic Test Needed Warning",
            ["05"] = "PLLD Periodic Test Needed Alarm",
            ["06"] = "PLLD Sensor Open Alarm",
            ["07"] = "PLLD High Pressure Alarm",
            ["08"] = "PLLD Shutdown Alarm",
            ["09"] = "PLLD High Pressure Warning",
            ["10"] = "PLLD Continuous Handle On Warning",
            ["11"] = "PLLD Periodic Test Fail Alarm",
            ["12"] = "PLLD Annual Test Needed Warning",
            ["13"] = "PLLD Annual Test Needed Alarm",
            ["14"] = "PLLD Low Pressure Alarm",
            ["15"] = "PLLD Sensor Short Alarm",
            ["16"] = "PLLD Continuous Handle On Alarm",
            ["17"] = "PLLD Fuel Out Alarm",
            ["18"] = "PLLD Line Equipment Alarm",
        },
        ["26"] = new()
        {
            ["01"] = "WPLLD Setup Data Warning",
            ["02"] = "WPLLD Gross Test Fail Alarm",
            ["03"] = "WPLLD Periodic Test Fail Alarm",
            ["04"] = "WPLLD Periodic Test Needed Warning",
            ["05"] = "WPLLD Periodic Test Needed Alarm",
            ["06"] = "WPLLD Sensor Open Alarm",
            ["07"] = "WPLLD Communications Alarm",
            ["08"] = "WPLLD Shutdown Alarm",
            ["09"] = "WPLLD Continuous Handle On Warning",
            ["10"] = "WPLLD Annual Test Fail Alarm",
            ["11"] = "WPLLD Annual Test Needed Warning",
            ["12"] = "WPLLD Annual Test Needed Alarm",
            ["13"] = "WPLLD High Pressure Warning",
            ["14"] = "WPLLD High Pressure Alarm",
            ["15"] = "WPLLD Sensor Short Alarm",
            ["16"] = "WPLLD Continuous Handle On Alarm",
            ["17"] = "WPLLD Fuel Out Alarm",
            ["18"] = "WPLLD Line Equipment Alarm",
        },
        ["28"] = new()
        {
            ["01"] = "Smart Sensor Setup Data Warning",
            ["02"] = "Smart Sensor Communication Alarm",
            ["03"] = "Smart Sensor Fault Alarm",
            ["04"] = "Smart Sensor Fuel Warning",
            ["05"] = "Smart Sensor Fuel Alarm",
            ["06"] = "Smart Sensor Water Warning",
            ["07"] = "Smart Sensor Water Alarm",
            ["08"] = "Smart Sensor High Liquid Warning",
            ["09"] = "Smart Sensor High Liquid Alarm",
            ["10"] = "Smart Sensor Low Liquid Warning",
            ["11"] = "Smart Sensor Low Liquid Alarm",
            ["12"] = "Smart Sensor Temperature Warning",
            ["13"] = "Smart Sensor Relay Active",
            ["14"] = "Smart Sensor Install Alarm",
            ["15"] = "Smart Sensor Sensor Fault Warning",
            ["16"] = "Smart Sensor Vacuum Warning",
            ["17"] = "Smart Sensor No Vacuum Warning",
        },
        ["29"] = new()
        {
            ["01"] = "Improper Setup alarm",
            ["02"] = "Communication Loss alarm",
        },
        ["30"] = new()
        {
            ["01"] = "Stage 1 Transfer Monitoring Failure warning",
            ["02"] = "Containment Monitoring Gross Failure warning",
            ["03"] = "Containment Monitoring Gross Failure alarm",
            ["04"] = "Containment Monitoring Degradation Failure warning",
            ["05"] = "Containment Monitoring Degradation Failure alarm",
            ["06"] = "Containment Monitoring CVLD Failure warning",
            ["07"] = "Containment Monitoring CVLD Failure alarm",
            ["08"] = "Vapor Processor Over Pressure Failure warning",
            ["09"] = "Vapor Processor Over Pressure Failure alarm",
            ["10"] = "Vapor Processor Status Test warning",
            ["11"] = "Vapor Processor Status Test alarm",
            ["12"] = "Missing Relay Setup alarm",
            ["13"] = "Missing Hose Setup alarm",
            ["14"] = "Missing Tank Setup alarm",
            ["15"] = "Missing Vapor Flow Meter alarm",
            ["16"] = "Missing Vapor Pressure Sensor alarm",
            ["17"] = "Missing Vapor Pressure Input alarm",
            ["18"] = "Setup Fail warning",
            ["19"] = "Setup Fail alarm",
            ["20"] = "Sensor Out warning",
            ["21"] = "Sensor Out alarm",
            ["22"] = "PC-ISD Offline",
        },
        ["31"] = new()
        {
            ["01"] = "Collection Monitoring Gross Failure warning",
            ["02"] = "Collection Monitoring Gross Failure alarm",
            ["03"] = "Collection Monitoring Degradation Failure warning",
            ["04"] = "Collection Monitoring Degradation Failure alarm",
            ["05"] = "Flow Performance Hose Blockage Failure warning",
            ["06"] = "Flow Performance Hose Blockage Failure alarm",
            ["07"] = "Vapor Flow Meter Setup alarm",
        },
        ["32"] = new()
        {
            ["01"] = "Locked rotor alarm",
        },
        ["33"] = new()
        {
            ["01"] = "Vapor Processor Run Time Fault warning",
            ["02"] = "Processor Monitoring Effluent Emissions Failure warning",
            ["03"] = "Processor Monitoring Effluent Emissions Failure alarm",
            ["04"] = "Processor Monitoring Over Pressure Failure warning",
            ["05"] = "Processor Monitoring Over Pressure Failure alarm",
            ["06"] = "Processor Monitoring Duty Cycle Failure warning",
            ["07"] = "Processor Monitoring Duty Cycle Failure alarm",
            ["08"] = "PMC Setup warning",
        },
        ["34"] = new()
        {
            ["01"] = "Setup Data Warning",
            ["02"] = "Pump Relay Alarm",
        },
        ["35"] = new()
        {
            ["01"] = "Setup Data Warning",
            ["02"] = "Disabled VMCI Alarm",
        },
        ["36"] = new()
        {
            ["01"] = "VMC Comm timeout",
            ["02"] = "Meter Not Connected",
            ["03"] = "FP Shutdown Warning",
            ["04"] = "FP Shutdown Alarm",
        },
        ["99"] = new()
        {
            ["01"] = "Externally Detected Communication Alarm",
            ["02"] = "Communications - Data Reception Timeout",
            ["03"] = "Communications - Failed Checksum",
            ["04"] = "Communications - Parity Error",
            ["05"] = "Modem - Line Busy",
            ["06"] = "Modem - No Answer",
            ["07"] = "Modem - No Carrier",
            ["08"] = "Modem - No Dial Tone",
            ["09"] = "Modem - Modem Error",
            ["10"] = "Modem - Modem Not Responding",
            ["11"] = "Modem - Port Not Available",
            ["12"] = "Polling - Could Not Update Queue",
            ["13"] = "Polling - Invalid Data Type Requested",
        },
    };
}
