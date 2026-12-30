using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>What happened to a command for one node of a group.</summary>
public enum GroupSendStatus
{
    /// <summary>The node confirmed that it did it (Supervision).</summary>
    Confirmed,

    /// <summary>The node accepted it and is still busy with it, e.g. a blind that moves.</summary>
    Working,

    /// <summary>It was sent; the node did not say whether it did it (a plain multicast has no answer).</summary>
    Sent,

    /// <summary>It could not be delivered, or the node refused it.</summary>
    Failed,

    /// <summary>The node sleeps, so nothing was sent to it.</summary>
    Asleep,

    /// <summary>The node (endpoint) does not have the command class, or cannot take this value.</summary>
    NotSupported,
}

/// <summary>The outcome for one node of a group.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Status">What happened.</param>
/// <param name="Error">Why it was not sent or failed, when known.</param>
public sealed record GroupNodeResult(ushort NodeId, GroupSendStatus Status, Error? Error = null);

/// <summary>The outcome of a command for a group of nodes.</summary>
/// <param name="Nodes">One entry per node of the group, in the order of their IDs.</param>
public sealed record GroupSendResult(IReadOnlyList<GroupNodeResult> Nodes)
{
    /// <summary>Whether every node that can do it got it and none failed. Nodes without the command class do not count.</summary>
    public bool IsComplete => Nodes.All(n => n.Status is GroupSendStatus.Confirmed or GroupSendStatus.Working or GroupSendStatus.Sent or GroupSendStatus.NotSupported);

    /// <summary>The nodes that should have got it and did not.</summary>
    public IReadOnlyList<GroupNodeResult> Missed => [.. Nodes.Where(n => n.Status is GroupSendStatus.Failed or GroupSendStatus.Asleep)];
}

/// <summary>A value that can be set on a group.</summary>
/// <param name="Id">The value.</param>
/// <param name="CcVersion">The highest version of the command class among the nodes that have it.</param>
/// <param name="Metadata">Metadata from the node with that version; never readable, because a group has no value.</param>
public sealed record GroupValue(ValueId Id, byte CcVersion, ValueMetadata Metadata);

/// <summary>
/// Several nodes that are controlled together, with as few radio frames as possible: a broadcast or multicast for the
/// nodes that can receive one, and single frames for the others. Get one from
/// <see cref="Driver.ZWaveDriver.GetMulticastGroup"/> or <see cref="Driver.ZWaveDriver.GetBroadcastGroup"/>, and use it
/// with <see cref="Driver.ZWaveDriver.SetGroupValueAsync"/> and <see cref="Driver.ZWaveDriver.SendToGroupAsync"/>.
/// </summary>
/// <remarks>Ported from zwave-js <c>node/VirtualNode.ts</c> and <c>VirtualEndpoint.ts</c>.</remarks>
public sealed class VirtualNode
{
    internal VirtualNode(IEnumerable<ZWaveNode> nodes, bool everyNode)
    {
        Nodes = [.. nodes.DistinctBy(n => n.Id).OrderBy(n => n.Id)];
        IsBroadcast = everyNode;
    }

    /// <summary>The nodes.</summary>
    public IReadOnlyList<ZWaveNode> Nodes { get; }

    /// <summary>Whether this group is the whole network, so a broadcast may be used.</summary>
    public bool IsBroadcast { get; }

    /// <summary>The highest number of endpoints among the nodes.</summary>
    public int EndpointCount => Nodes.Count == 0 ? 0 : Nodes.Max(n => n.EndpointIndexes.Count);

    /// <summary>Whether at least one node supports the command class on this endpoint.</summary>
    public bool Supports(CommandClasses cc, byte endpoint = 0) => Nodes.Any(n => n.Supports(cc, endpoint));

    /// <summary>The lowest version of the command class among the nodes that have it; 0 when none does.</summary>
    public byte GetVersion(CommandClasses cc, byte endpoint = 0) =>
        Nodes.Where(n => n.Supports(cc, endpoint)).Select(n => n.GetVersion(cc, endpoint)).Where(v => v > 0).DefaultIfEmpty((byte)0).Min();

    /// <summary>
    /// The values that can be set on this group: the writeable values of command classes that control something, and the
    /// Basic target value, which reaches different kinds of devices with one command.
    /// </summary>
    public IReadOnlyList<GroupValue> GetValues()
    {
        var values = new Dictionary<ValueId, GroupValue>();
        foreach (var node in Nodes)
        {
            foreach (var (id, metadata) in node.Metadata)
            {
                if (!metadata.Writeable || !NodeInterview.ActuatorCcs.Contains(id.CommandClass) || !CanBeGrouped(id.CommandClass)
                    || !node.Supports(id.CommandClass, id.Endpoint)) continue;
                var version = node.GetVersion(id.CommandClass, id.Endpoint);
                if (values.TryGetValue(id, out var known) && known.CcVersion >= version) continue;
                values[id] = new GroupValue(id, version, metadata with { Readable = false });
            }
        }
        foreach (var endpoint in values.Keys.Select(v => v.Endpoint).Distinct().ToList())
        {
            var id = Cc.Management.BasicCc.TargetValue(endpoint);
            values[id] = new GroupValue(id, 1, new ValueMetadata { Kind = ValueKind.Number, Readable = false, Writeable = true, Label = "Target value", Min = 0, Max = 99 });
        }
        return [.. values.Values.OrderBy(v => v.Id.Endpoint).ThenBy(v => v.Id.CommandClass).ThenBy(v => v.Id.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>
    /// Command classes that only make sense for one node at a time: they ask for something, or hold data that belongs to
    /// one device, like its associations or its user codes (zwave-js <c>PhysicalCCAPI</c>).
    /// </summary>
    internal static bool CanBeGrouped(CommandClasses cc) => cc is not (CommandClasses.AlarmSensor or CommandClasses.Association
        or CommandClasses.AssociationGroupInformation or CommandClasses.Battery or CommandClasses.BinarySensor or CommandClasses.DoorLock
        or CommandClasses.DoorLockLogging or CommandClasses.FirmwareUpdateMetaData or CommandClasses.Lock or CommandClasses.ManufacturerSpecific
        or CommandClasses.Meter or CommandClasses.MultiChannelAssociation or CommandClasses.MultilevelSensor or CommandClasses.NodeNamingAndLocation
        or CommandClasses.NoOperation or CommandClasses.Notification or CommandClasses.Powerlevel or CommandClasses.Security or CommandClasses.Security2
        or CommandClasses.Supervision or CommandClasses.TransportService or CommandClasses.ThermostatOperatingState or CommandClasses.UserCode
        or CommandClasses.UserCredential or CommandClasses.Version or CommandClasses.ZWavePlusInfo or CommandClasses.WakeUp);

    /// <inheritdoc/>
    public override string ToString() => IsBroadcast ? $"all {Nodes.Count} nodes" : $"nodes {string.Join(", ", Nodes.Select(n => n.Id))}";
}
