using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Management;
using CL.ZWave.Core;
using CL.ZWave.Nodes;

namespace CL.ZWave.Devices;

/// <summary>What a device means with a Basic Set command (zwave-js <c>mapBasicSet</c>).</summary>
public enum BasicSetMeaning
{
    /// <summary>Its own state (default): stored as the Basic current value.</summary>
    State,
    /// <summary>A Binary Sensor report, e.g. motion.</summary>
    BinarySensor,
    /// <summary>Something that happened, such as a button press: an event, not stored.</summary>
    Event,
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

internal static class BasicSetMapper
{
    /// <summary>The values a Basic Set stands for, or null for the default handling.</summary>
    public static IReadOnlyList<ValueUpdate>? Map(ZWaveNode node, CommandClass command, BasicSetMeaning meaning)
    {
        if (command is not BasicSet set) return null;
        var ep = command.EndpointIndex;
        switch (meaning)
        {
            case BasicSetMeaning.Event:
                return [.. set.GetValues()]; // the stateless "event" value, also on nodes that can be switched
            case BasicSetMeaning.BinarySensor when node.Supports(CommandClasses.BinarySensor, ep):
                var type = SensorTypeOf(node, ep);
                return [new ValueUpdate(BinarySensorCc.State(type, ep), set.TargetValue > 0, BinarySensorCc.StateMetadata(type))];
            default:
                return null;
        }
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
