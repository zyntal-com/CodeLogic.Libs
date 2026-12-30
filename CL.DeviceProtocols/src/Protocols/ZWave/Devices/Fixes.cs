using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>What a device means with a Basic Set command (zwave-js <c>mapBasicSet</c>).</summary>
public enum BasicSetMeaning
{
    /// <summary>Its own state (default): stored as the Basic current value.</summary>
    State,
    /// <summary>A Binary Sensor report, e.g. motion.</summary>
    BinarySensor,
    /// <summary>Something that happened, such as a button press: an event, not stored.</summary>
    Event,
    /// <summary>A report of what its device class stands for: a switch, a dimmer or a binary sensor.</summary>
    Mapped,
}

/// <summary>What a device means with a Basic Report (zwave-js <c>mapBasicReport</c>).</summary>
public enum BasicReportMeaning
{
    /// <summary>A report of what its device class stands for: a switch, a dimmer or a binary sensor (default).</summary>
    Mapped,
    /// <summary>Only a Basic value.</summary>
    Plain,
    /// <summary>A Binary Sensor report, e.g. motion.</summary>
    BinarySensor,
}

/// <summary>
/// The one number encoding a device accepts (zwave-js <c>overrideFloatEncoding</c>), e.g. thermostats that ignore a setpoint of
/// "21" unless it is sent as "21.0" in two bytes.
/// </summary>
/// <param name="Precision">Decimal places, or null for as few as the value needs.</param>
/// <param name="Size">Least number of value bytes (1, 2 or 4), or null for the smallest that fits.</param>
public sealed record NumberEncoding(int? Precision, int? Size)
{
    /// <summary>Applies it to a command that carries such a number; other commands stay as they are.</summary>
    /// <param name="command">The command about to be sent.</param>
    public void Apply(CommandClass command)
    {
        if (command is not IFloatEncoded encoded) return;
        if (Precision is { } p) encoded.Precision = p;
        if (Size is { } s) encoded.Size = s;
    }
}

// What commands of a device mean according to its quirks.
internal static class QuirkMapper
{
    /// <summary>The values a command stands for, or null for the default handling.</summary>
    public static IReadOnlyList<ValueUpdate>? Map(ZWaveNode node, CommandClass command, DeviceQuirks quirks)
    {
        var ep = command.EndpointIndex;
        switch (command)
        {
            case BasicSet set when quirks.BasicSet == BasicSetMeaning.Event:
                return [.. set.GetValues()]; // the stateless "event" value, also on nodes that can be switched
            case BasicSet set when quirks.BasicSet == BasicSetMeaning.BinarySensor && node.Supports(CommandClasses.BinarySensor, ep):
                return AsSensor(node, ep, set.TargetValue);
            case BasicReport { CurrentValue: { } level } when quirks.BasicReport == BasicReportMeaning.BinarySensor && node.Supports(CommandClasses.BinarySensor, ep):
                return AsSensor(node, ep, level);
            case BasicReport report when quirks.BasicReport == BasicReportMeaning.Plain:
                return [.. report.GetValues()];
            case BinarySwitchSet set when quirks.SetsAreReports.Contains(CommandClasses.BinarySwitch):
                return [new ValueUpdate(BinarySwitchCc.CurrentValue(ep), set.TargetValue)];
            case Cc.Specialized.ThermostatModeSet mode when quirks.SetsAreReports.Contains(CommandClasses.ThermostatMode):
                return [new ValueUpdate(Cc.Specialized.ThermostatModeCc.Mode(ep), (int)mode.Mode)];
            case MultilevelSwitchSet set when quirks.LevelSetIsEvent:
                return [new ValueUpdate(MultilevelSwitchCc.EventValue(ep), (int)set.TargetValue, null, IsEvent: true)];
            default:
                return null;
        }
    }

    private static IReadOnlyList<ValueUpdate> AsSensor(ZWaveNode node, byte endpoint, int level)
    {
        var type = SensorTypeOf(node, endpoint);
        return [new ValueUpdate(BinarySensorCc.State(type, endpoint), level > 0, BinarySensorCc.StateMetadata(type))];
    }

    // The first supported type, else the lowest one that is stored, else "Any" (zwave-js BinarySensorCC.setMappedBasicValue).
    private static int SensorTypeOf(ZWaveNode node, byte endpoint)
    {
        if (node.GetValue(BinarySensorCc.SupportedSensorTypes(endpoint)) is IEnumerable<int> supported
            && supported.Where(t => t is > 0 and < BinarySensorCc.AnyType).Order().ToList() is [var first, ..])
            return first;
        if (node.Values.ContainsKey(BinarySensorCc.State(BinarySensorCc.AnyType, endpoint))) return BinarySensorCc.AnyType;
        foreach (var type in BinarySensorCc.SensorTypes.Keys.Order())
        {
            if (node.Values.ContainsKey(BinarySensorCc.State(type, endpoint))) return type;
        }
        return BinarySensorCc.AnyType;
    }
}
