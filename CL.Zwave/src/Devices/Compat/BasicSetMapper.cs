using CL.Zwave.Cc;
using CL.Zwave.Cc.Application;
using CL.Zwave.Cc.Management;
using CL.Zwave.Core;
using CL.Zwave.Nodes;

namespace CL.Zwave.Devices.Compat;

/// <summary>
/// Reads Basic Set commands from devices that use them for something else than their own state
/// (<see cref="DeviceCompat.BasicSet"/>; zwave-js <c>mapBasicSet</c> in its Basic CC handler).
/// </summary>
public static class BasicSetMapper
{
    /// <summary>
    /// The values a Basic Set stands for, or null when the command is not a Basic Set, the mapping is the default, or
    /// the node lacks the target CC (the default handling then applies).
    /// </summary>
    /// <param name="node">The node that sent the command.</param>
    /// <param name="command">The received command.</param>
    /// <param name="mapping">The mapping from the device file.</param>
    public static IReadOnlyList<ValueUpdate>? Map(ZwaveNode node, CommandClass command, BasicSetMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(command);
        if (command is not BasicSet set) return null;
        var ep = command.EndpointIndex;
        switch (mapping)
        {
            case BasicSetMapping.Event:
                return [.. set.GetValues()]; // the stateless "event" value, also on nodes with an actuator CC
            case BasicSetMapping.BinarySensor when node.Supports(CommandClasses.BinarySensor, ep):
                var type = SensorTypeOf(node, ep);
                return [new ValueUpdate(BinarySensorCc.State(type, ep), set.TargetValue > 0, BinarySensorCc.StateMetadata(type))];
            default:
                return null;
        }
    }

    /// <summary>
    /// The sensor type to store under: the first supported type, else the lowest one already stored, else "Any"
    /// (zwave-js <c>BinarySensorCC.setMappedBasicValue</c>).
    /// </summary>
    private static int SensorTypeOf(ZwaveNode node, byte endpoint)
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
