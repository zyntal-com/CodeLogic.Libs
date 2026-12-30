using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>What is done with the clusters of the standard on every device that has them: what is reported, and what is read once.</summary>
/// <remarks>The times and steps are those of zigbee-herdsman-converters, <c>lib/reporting.ts</c>.</remarks>
internal static class ZigbeeStandard
{
    public const ushort Power = 0x0001, Identify = 0x0003, Scenes = 0x0005, OnOff = 0x0006, Level = 0x0008, DoorLock = 0x0101, Covering = 0x0102, Thermostat = 0x0201, ThermostatUi = 0x0204,
        Color = 0x0300, Illuminance = 0x0400, Temperature = 0x0402, Pressure = 0x0403, Flow = 0x0404, Humidity = 0x0405, Occupancy = 0x0406, LeafWetness = 0x0407, SoilMoisture = 0x0408,
        CarbonMonoxide = 0x040C, CarbonDioxide = 0x040D, Pm25 = 0x042A, Formaldehyde = 0x042B, Zone = 0x0500, Warning = 0x0502, Metering = 0x0702, Electrical = 0x0B04;

    private const ushort Hour = 3600, Longest = 65000;

    /// <summary>A cluster: the reports, and what is read when the device was added.</summary>
    /// <param name="Reports">The reports.</param>
    /// <param name="Reads">Read once: factors, limits, and settings that not every device has.</param>
    public sealed record Entry(IReadOnlyList<ReportingRecord> Reports, params IReadOnlyList<ushort> Reads);

    private static ReportingRecord Report(ushort id, ZclType type, ushort min, ushort max, object? change = null) => new(id, type, min, max, change);

    public static IReadOnlyDictionary<ushort, Entry> Clusters { get; } = new Dictionary<ushort, Entry>
    {
        [Power] = new([Report(0x0021, ZclType.UInt8, Hour, Longest, 2)], 0x0020),
        [OnOff] = new([Report(0x0000, ZclType.Boolean, 0, Hour)], 0x4003),
        [Level] = new([Report(0x0000, ZclType.UInt8, 1, Hour, 1)], 0x4000, 0x0010, 0x0011),
        [DoorLock] = new([Report(0x0000, ZclType.Enum8, 0, Hour)]),
        [Covering] = new([Report(0x0008, ZclType.UInt8, 1, Longest, 1)]),
        [Thermostat] = new([Report(0x0000, ZclType.Int16, 0, Hour, 10), Report(0x0012, ZclType.Int16, 0, Hour, 10), Report(0x001C, ZclType.Enum8, 10, Hour)],
            0x0003, 0x0004, 0x0010, 0x0011, 0x0015, 0x0016, 0x001B),
        [ThermostatUi] = new([], 0x0000, 0x0001),
        // Lamps tell their colour when they are asked, and many refuse to report it.
        [Color] = new([Report(0x0003, ZclType.UInt16, 0, Hour, 100), Report(0x0004, ZclType.UInt16, 0, Hour, 100), Report(0x0007, ZclType.UInt16, 0, Hour, 1)], 0x0008, 0x400A, 0x400B, 0x400C, 0x4010),
        [Illuminance] = new([Report(0x0000, ZclType.UInt16, 10, Hour, 500)]),
        [Temperature] = new([Report(0x0000, ZclType.Int16, 10, Hour, 10)]),
        [Pressure] = new([Report(0x0000, ZclType.Int16, 10, Hour, 1)]),
        [Flow] = new([Report(0x0000, ZclType.UInt16, 10, Hour, 1)]),
        [Humidity] = new([Report(0x0000, ZclType.UInt16, 10, Hour, 100)]),
        [Occupancy] = new([Report(0x0000, ZclType.Bitmap8, 0, Hour)], 0x0010),
        [LeafWetness] = new([Report(0x0000, ZclType.UInt16, 10, Hour, 100)]),
        [SoilMoisture] = new([Report(0x0000, ZclType.UInt16, 10, Hour, 100)]),
        [CarbonMonoxide] = new([Report(0x0000, ZclType.Single, 10, Hour, 0.000001)]),
        [CarbonDioxide] = new([Report(0x0000, ZclType.Single, 10, Hour, 0.000001)]),
        [Pm25] = new([Report(0x0000, ZclType.Single, 10, Hour, 1)]),
        [Formaldehyde] = new([Report(0x0000, ZclType.Single, 10, Hour, 0.000001)]),
        [Zone] = new([], 0x0001, 0x0002),
        [Metering] = new([Report(0x0000, ZclType.UInt48, 5, Hour, 1), Report(0x0400, ZclType.Int24, 5, Hour, 1)], 0x0301, 0x0302),
        [Electrical] = new([Report(0x050B, ZclType.Int16, 5, Hour, 1), Report(0x0505, ZclType.UInt16, 5, Hour, 5), Report(0x0508, ZclType.UInt16, 5, Hour, 50)], 0x0600, 0x0601, 0x0602, 0x0603, 0x0604, 0x0605),
    };

    /// <summary>The clusters that remotes and switches use on others: bound to the stick, their commands come here.</summary>
    public static IReadOnlyList<ushort> Controls { get; } = [Scenes, OnOff, Level, Covering, Color];

    /// <summary>Settings of the standard, which a device shows when it answered with a value for them.</summary>
    public static IEnumerable<DeviceSetting> SettingsOf(ZigbeeNode node)
    {
        foreach (var e in node.Endpoints)
        {
            var several = node.Endpoints.Count(o => o.Inputs.Contains(OnOff)) > 1;
            bool Has(ushort cluster, ushort id) => e.Inputs.Contains(cluster) && node.Value(new ValueKey(e.Id, cluster, id)) is not null;
            string Name(string name) => several ? $"{name}{e.Id}" : name;
            string Label(string label) => several ? $"{label} ({e.Id})" : label;
            if (Has(OnOff, 0x4003)) yield return new DeviceSetting(Name("StateAfterPowerFailure"), new ZigbeeAttribute(OnOff, 0x4003, ZclType.Enum8, e.Id))
            {
                Group = SettingGroups.Power,
                Label = Label("After a power failure"), Description = "What it does when the power comes back.", Purpose = SettingPurpose.StateAfterPowerFailure,
                Options = new Dictionary<long, string> { [0] = "Off", [1] = "On", [2] = "The other way round", [255] = "As before" }, OnlyOptions = true,
            };
            if (Has(Level, 0x4000)) yield return new DeviceSetting(Name("LevelAfterPowerFailure"), new ZigbeeAttribute(Level, 0x4000, ZclType.UInt8, e.Id))
            {
                Group = SettingGroups.Lighting,
                Label = Label("Brightness after a power failure"), Min = 1, Max = 254, Options = new Dictionary<long, string> { [0] = "The lowest", [255] = "As before" },
            };
            if (Has(Level, 0x0010)) yield return new DeviceSetting(Name("SwitchDuration"), new ZigbeeAttribute(Level, 0x0010, ZclType.UInt16, e.Id))
            {
                Group = SettingGroups.Lighting,
                Label = Label("Time to go on and off"), Purpose = SettingPurpose.DimmingDuration, Min = 0, Max = 6000, Unit = "0.1 s",
            };
            if (Has(Level, 0x0011)) yield return new DeviceSetting(Name("LevelWhenTurnedOn"), new ZigbeeAttribute(Level, 0x0011, ZclType.UInt8, e.Id))
            {
                Group = SettingGroups.Lighting,
                Label = Label("Brightness when turned on"), Min = 1, Max = 254, Options = new Dictionary<long, string> { [255] = "As before" },
            };
            if (Has(Color, 0x4010)) yield return new DeviceSetting(Name("ColorTemperatureAfterPowerFailure"), new ZigbeeAttribute(Color, 0x4010, ZclType.UInt16, e.Id))
            {
                Group = SettingGroups.Lighting,
                Label = Label("Colour temperature after a power failure"), Description = "A higher number is warmer: 153 is cold, 370 is warm, 454 is very warm.", Unit = "mired", Min = 0, Max = 65279, Options = new Dictionary<long, string> { [65535] = "As before" },
            };
            if (Has(Occupancy, 0x0010)) yield return new DeviceSetting(Name("MotionClearDelay"), new ZigbeeAttribute(Occupancy, 0x0010, ZclType.UInt16, e.Id))
            {
                Group = SettingGroups.Motion,
                Label = Label("Time until no motion"), Description = "How long after the last motion it says that there is none.", Purpose = SettingPurpose.MotionClearDelay, Min = 0, Max = 65534, Unit = "s",
            };
            if (Has(Thermostat, 0x0010)) yield return new DeviceSetting(Name("TemperatureCalibration"), new ZigbeeAttribute(Thermostat, 0x0010, ZclType.Int8, e.Id))
            {
                Group = SettingGroups.Temperature,
                Label = Label("Correction of the temperature"), Purpose = $"{SettingPurpose.Calibration}.temperature", Min = -25, Max = 25, Unit = "0.1 °C",
            };
            if (Has(ThermostatUi, 0x0000)) yield return new DeviceSetting(Name("TemperatureUnit"), new ZigbeeAttribute(ThermostatUi, 0x0000, ZclType.Enum8, e.Id))
            {
                Group = SettingGroups.Temperature,
                Label = Label("Unit on its display"), Options = new Dictionary<long, string> { [0] = "°C", [1] = "°F" }, OnlyOptions = true,
            };
            if (Has(ThermostatUi, 0x0001)) yield return new DeviceSetting(Name("ChildLock"), new ZigbeeAttribute(ThermostatUi, 0x0001, ZclType.Enum8, e.Id))
            {
                Group = SettingGroups.Access,
                Label = Label("Child lock"), Options = new Dictionary<long, string> { [0] = "Off", [1] = "On" }, OnlyOptions = false, Min = 0, Max = 5,
            };
        }
    }
}
