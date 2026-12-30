using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ZWaveProtocolCC.ts and ZWaveLongRangeCC.ts (implemented version 1).

/// <summary>
/// Z-Wave Protocol CC (0x01): the frames controllers and nodes use for inclusion, routes and neighbour discovery. They
/// show up in sniffer traces; an application never sends them, so there is no interview, value or setter.
/// </summary>
public static class ZWaveProtocolCc
{
    /// <summary>Node Information Frame.</summary>
    public const byte NodeInformationFrame = 0x01;
    /// <summary>Request Node Information Frame.</summary>
    public const byte RequestNodeInformationFrame = 0x02;
    /// <summary>Assign Ids.</summary>
    public const byte AssignIds = 0x03;
    /// <summary>Find Nodes In Range.</summary>
    public const byte FindNodesInRange = 0x04;
    /// <summary>Get Nodes In Range.</summary>
    public const byte GetNodesInRange = 0x05;
    /// <summary>Range Info.</summary>
    public const byte RangeInfo = 0x06;
    /// <summary>Command Complete.</summary>
    public const byte CommandComplete = 0x07;
    /// <summary>Transfer Presentation.</summary>
    public const byte TransferPresentation = 0x08;
    /// <summary>Transfer Node Information.</summary>
    public const byte TransferNodeInformation = 0x09;
    /// <summary>Transfer Range Information.</summary>
    public const byte TransferRangeInformation = 0x0A;
    /// <summary>Transfer End.</summary>
    public const byte TransferEnd = 0x0B;
    /// <summary>Assign Return Route.</summary>
    public const byte AssignReturnRoute = 0x0C;
    /// <summary>New Node Registered.</summary>
    public const byte NewNodeRegistered = 0x0D;
    /// <summary>New Range Registered.</summary>
    public const byte NewRangeRegistered = 0x0E;
    /// <summary>Transfer New Primary Controller Complete.</summary>
    public const byte TransferNewPrimaryControllerComplete = 0x0F;
    /// <summary>Automatic Controller Update Start.</summary>
    public const byte AutomaticControllerUpdateStart = 0x10;
    /// <summary>SUC Node Id.</summary>
    public const byte SucNodeId = 0x11;
    /// <summary>Set SUC.</summary>
    public const byte SetSuc = 0x12;
    /// <summary>Set SUC Ack.</summary>
    public const byte SetSucAck = 0x13;
    /// <summary>Assign SUC Return Route.</summary>
    public const byte AssignSucReturnRoute = 0x14;
    /// <summary>Static Route Request.</summary>
    public const byte StaticRouteRequest = 0x15;
    /// <summary>Lost.</summary>
    public const byte Lost = 0x16;
    /// <summary>Accept Lost.</summary>
    public const byte AcceptLost = 0x17;
    /// <summary>NOP Power.</summary>
    public const byte NopPower = 0x18;
    /// <summary>Reserve Node Ids.</summary>
    public const byte ReserveNodeIds = 0x19;
    /// <summary>Reserved Ids.</summary>
    public const byte ReservedIds = 0x1A;
    /// <summary>Nodes Exist.</summary>
    public const byte NodesExist = 0x1F;
    /// <summary>Nodes Exist Reply.</summary>
    public const byte NodesExistReply = 0x20;
    /// <summary>Set NWI Mode.</summary>
    public const byte SetNwiMode = 0x22;
    /// <summary>Exclude Request.</summary>
    public const byte ExcludeRequest = 0x23;
    /// <summary>Assign Return Route Priority.</summary>
    public const byte AssignReturnRoutePriority = 0x24;
    /// <summary>Assign SUC Return Route Priority.</summary>
    public const byte AssignSucReturnRoutePriority = 0x25;
    /// <summary>SmartStart Included Node Information.</summary>
    public const byte SmartStartIncludedNodeInformation = 0x26;
    /// <summary>SmartStart Prime.</summary>
    public const byte SmartStartPrime = 0x27;
    /// <summary>SmartStart Inclusion Request.</summary>
    public const byte SmartStartInclusionRequest = 0x28;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ZWaveProtocol, 1, new Dictionary<byte, CcParser>
    {
        [NodeInformationFrame] = ZWaveProtocolNodeInformationFrame.Parse,
        [RequestNodeInformationFrame] = (_, _) => new ZWaveProtocolRequestNodeInformationFrame(),
        [AssignIds] = ZWaveProtocolAssignIds.Parse,
        [FindNodesInRange] = ZWaveProtocolFindNodesInRange.Parse,
        [GetNodesInRange] = (_, _) => new ZWaveProtocolGetNodesInRange(),
        [RangeInfo] = ZWaveProtocolRangeInfo.Parse,
        [CommandComplete] = ZWaveProtocolCommandComplete.Parse,
        [TransferPresentation] = ZWaveProtocolTransferPresentation.Parse,
        [TransferNodeInformation] = ZWaveProtocolTransferNodeInformation.Parse,
        [TransferRangeInformation] = ZWaveProtocolTransferRangeInformation.Parse,
        [TransferEnd] = ZWaveProtocolTransferEnd.Parse,
        [AssignReturnRoute] = ZWaveProtocolAssignReturnRoute.Parse,
        [NewNodeRegistered] = ZWaveProtocolNewNodeRegistered.Parse,
        [NewRangeRegistered] = ZWaveProtocolNewRangeRegistered.Parse,
        [TransferNewPrimaryControllerComplete] = ZWaveProtocolTransferNewPrimaryControllerComplete.Parse,
        [AutomaticControllerUpdateStart] = (_, _) => new ZWaveProtocolAutomaticControllerUpdateStart(),
        [SucNodeId] = ZWaveProtocolSucNodeId.Parse,
        [SetSuc] = ZWaveProtocolSetSuc.Parse,
        [SetSucAck] = ZWaveProtocolSetSucAck.Parse,
        [AssignSucReturnRoute] = ZWaveProtocolAssignSucReturnRoute.Parse,
        [StaticRouteRequest] = ZWaveProtocolStaticRouteRequest.Parse,
        [Lost] = ZWaveProtocolLost.Parse,
        [AcceptLost] = ZWaveProtocolAcceptLost.Parse,
        [NopPower] = ZWaveProtocolNopPower.Parse,
        [ReserveNodeIds] = ZWaveProtocolReserveNodeIds.Parse,
        [ReservedIds] = ZWaveProtocolReservedIds.Parse,
        [NodesExist] = ZWaveProtocolNodesExist.Parse,
        [NodesExistReply] = ZWaveProtocolNodesExistReply.Parse,
        [SetNwiMode] = ZWaveProtocolSetNwiMode.Parse,
        [ExcludeRequest] = ZWaveProtocolExcludeRequest.Parse,
        [AssignReturnRoutePriority] = ZWaveProtocolAssignReturnRoutePriority.Parse,
        [AssignSucReturnRoutePriority] = ZWaveProtocolAssignSucReturnRoutePriority.Parse,
        [SmartStartIncludedNodeInformation] = ZWaveProtocolSmartStartIncludedNodeInformation.Parse,
        [SmartStartPrime] = ZWaveProtocolSmartStartPrime.Parse,
        [SmartStartInclusionRequest] = ZWaveProtocolSmartStartInclusionRequest.Parse,
    });

    // A node bitmask of the given number of bytes.
    internal static List<int> ReadMask(ref PayloadReader reader, int length) => BitMask.Parse(reader.ReadBytes(length));

    // The bitmask of all 232 classic nodes (29 bytes).
    internal static byte[] Mask(IReadOnlyList<int> nodeIds) => BitMask.Encode(nodeIds, NodeIds.MaxClassic);

    // A list of node IDs, one byte each.
    internal static byte[] Ids(IReadOnlyList<int> nodeIds) => [.. nodeIds.Select(n => (byte)n)];

    internal static List<int> ReadIds(ref PayloadReader reader, int count)
    {
        List<int> ret = [];
        foreach (var b in reader.ReadBytes(count)) ret.Add(b);
        return ret;
    }

    // 0-2; anything else counts as "none" (zwave-js parseWakeUpTime).
    internal static ProtocolWakeUpTime WakeUpTime(byte b) => b <= 2 ? (ProtocolWakeUpTime)b : ProtocolWakeUpTime.None;

    // Protocol bytes and device class; the specific class is always written (zwave-js encodeNodeProtocolInfoAndDeviceClass).
    internal static PayloadWriter WriteInfo(PayloadWriter writer, NodeProtocolInfo protocol, DeviceClass deviceClass) => writer
        .Bytes((protocol with { HasSpecificDeviceClass = true }).Encode())
        .Byte(deviceClass.Basic).Byte(deviceClass.Generic).Byte(deviceClass.Specific);

    internal static PayloadWriter WriteFrame(PayloadWriter writer, NodeInformationFrame info) =>
        WriteInfo(writer, info.Protocol, info.DeviceClass).Bytes(info.CommandClasses.Encode());
}

/// <summary>How a node must be woken up with a beam, as the protocol commands encode it.</summary>
/// <remarks>Ported from zwave-js <c>WakeUpTime</c>.</remarks>
public enum ProtocolWakeUpTime : byte
{
    /// <summary>No beam needed.</summary>
    None = 0,
    /// <summary>A 1000 ms beam.</summary>
    Beam1000Ms = 1,
    /// <summary>A 250 ms beam.</summary>
    Beam250Ms = 2,
}

/// <summary>The result of a network transfer to another controller.</summary>
/// <remarks>Ported from zwave-js <c>NetworkTransferStatus</c>.</remarks>
public enum NetworkTransferStatus : byte
{
    /// <summary>Failed.</summary>
    Failed = 0,
    /// <summary>Success.</summary>
    Success = 1,
    /// <summary>The update is done.</summary>
    UpdateDone = 2,
    /// <summary>The update was aborted.</summary>
    UpdateAborted = 3,
    /// <summary>The controller must wait.</summary>
    UpdateWait = 4,
    /// <summary>Updates are disabled.</summary>
    UpdateDisabled = 5,
    /// <summary>Too many changes; a full replication is needed.</summary>
    UpdateOverflow = 6,
}

/// <summary>A protocol command that carries a whole node information frame.</summary>
/// <param name="info">The node information.</param>
public abstract class ZWaveProtocolNodeInformation(NodeInformationFrame info) : CommandClass
{
    /// <summary>The node information.</summary>
    public NodeInformationFrame Info => info;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => ZWaveProtocolCc.WriteFrame(writer, info);
}

/// <summary>A node announces what it is and supports.</summary>
/// <param name="info">The node information.</param>
public sealed class ZWaveProtocolNodeInformationFrame(NodeInformationFrame info) : ZWaveProtocolNodeInformation(info)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NodeInformationFrame;

    internal static ZWaveProtocolNodeInformationFrame Parse(CcFrame frame, CcContext context) => new(NodeInformationFrame.Parse(frame.Payload.Span));
}

/// <summary>A node asks to be excluded.</summary>
/// <param name="info">The node information.</param>
public sealed class ZWaveProtocolExcludeRequest(NodeInformationFrame info) : ZWaveProtocolNodeInformation(info)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.ExcludeRequest;

    internal static ZWaveProtocolExcludeRequest Parse(CcFrame frame, CcContext context) => new(NodeInformationFrame.Parse(frame.Payload.Span));
}

/// <summary>A SmartStart node announces itself, before it asks for inclusion.</summary>
/// <param name="info">The node information.</param>
public sealed class ZWaveProtocolSmartStartPrime(NodeInformationFrame info) : ZWaveProtocolNodeInformation(info)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SmartStartPrime;

    internal static ZWaveProtocolSmartStartPrime Parse(CcFrame frame, CcContext context) => new(NodeInformationFrame.Parse(frame.Payload.Span));
}

/// <summary>A SmartStart node asks to be included.</summary>
/// <param name="info">The node information.</param>
public sealed class ZWaveProtocolSmartStartInclusionRequest(NodeInformationFrame info) : ZWaveProtocolNodeInformation(info)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SmartStartInclusionRequest;

    internal static ZWaveProtocolSmartStartInclusionRequest Parse(CcFrame frame, CcContext context) => new(NodeInformationFrame.Parse(frame.Payload.Span));
}

/// <summary>Asks a node for its node information frame.</summary>
public sealed class ZWaveProtocolRequestNodeInformationFrame : CcGet<ZWaveProtocolNodeInformationFrame>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.RequestNodeInformationFrame;
}

/// <summary>Gives a node its node ID and home ID (node ID 0 when it is excluded).</summary>
/// <param name="assignedNodeId">The node ID.</param>
/// <param name="homeId">The home ID.</param>
public sealed class ZWaveProtocolAssignIds(byte assignedNodeId, uint homeId) : CommandClass
{
    /// <summary>The node ID.</summary>
    public byte AssignedNodeId => assignedNodeId;

    /// <summary>The home ID.</summary>
    public uint HomeId => homeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AssignIds;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(assignedNodeId).UInt32(homeId);

    internal static ZWaveProtocolAssignIds Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolAssignIds(r.ReadByte(), r.ReadUInt32());
    }
}

/// <summary>Asks a node which of the given nodes it can reach.</summary>
/// <param name="candidateNodeIds">The nodes to look for.</param>
/// <param name="wakeUpTime">The beam the nodes need.</param>
/// <param name="dataRate">The data rate to test.</param>
public sealed class ZWaveProtocolFindNodesInRange(IReadOnlyList<int> candidateNodeIds, ProtocolWakeUpTime wakeUpTime, ZWaveDataRate dataRate = ZWaveDataRate.Rate9k6) : CommandClass
{
    /// <summary>The nodes to look for.</summary>
    public IReadOnlyList<int> CandidateNodeIds => candidateNodeIds;

    /// <summary>The beam the nodes need.</summary>
    public ProtocolWakeUpTime WakeUpTime => wakeUpTime;

    /// <summary>The data rate to test.</summary>
    public ZWaveDataRate DataRate => dataRate;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.FindNodesInRange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = ZWaveProtocolCc.Mask(candidateNodeIds);
        writer.Byte((byte)(0x80 | mask.Length)).Bytes(mask).Byte((byte)wakeUpTime).Byte((byte)dataRate);
    }

    internal static ZWaveProtocolFindNodesInRange Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadByte();
        var nodes = ZWaveProtocolCc.ReadMask(ref r, first & 0x1F);
        if ((first & 0x80) == 0) // no speed byte: 9.6 kbit/s, with an optional wake-up time
            return new ZWaveProtocolFindNodesInRange(nodes, ZWaveProtocolCc.WakeUpTime(r.TryReadByte() ?? 0));
        if (r.Remaining is < 1 or > 2) throw new ArgumentException("Invalid payload length");
        var wakeUp = r.Remaining == 2 ? ZWaveProtocolCc.WakeUpTime(r.ReadByte()) : ProtocolWakeUpTime.None;
        return new ZWaveProtocolFindNodesInRange(nodes, wakeUp, (ZWaveDataRate)(r.ReadByte() & 0x07));
    }
}

/// <summary>Asks a node for the result of its last search for nodes in range.</summary>
public sealed class ZWaveProtocolGetNodesInRange : CcGet<ZWaveProtocolRangeInfo>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.GetNodesInRange;
}

/// <summary>The nodes a node can reach.</summary>
/// <param name="neighborNodeIds">The nodes in range.</param>
/// <param name="wakeUpTime">The beam that was used, when reported.</param>
public sealed class ZWaveProtocolRangeInfo(IReadOnlyList<int> neighborNodeIds, ProtocolWakeUpTime? wakeUpTime = null) : CommandClass
{
    /// <summary>The nodes in range.</summary>
    public IReadOnlyList<int> NeighborNodeIds => neighborNodeIds;

    /// <summary>The beam that was used, when reported.</summary>
    public ProtocolWakeUpTime? WakeUpTime => wakeUpTime;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.RangeInfo;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = ZWaveProtocolCc.Mask(neighborNodeIds);
        writer.Byte((byte)mask.Length).Bytes(mask);
        if (wakeUpTime is { } w) writer.Byte((byte)w);
    }

    internal static ZWaveProtocolRangeInfo Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var nodes = ZWaveProtocolCc.ReadMask(ref r, r.ReadByte() & 0x1F);
        return new ZWaveProtocolRangeInfo(nodes, r.TryReadByte() is { } w ? ZWaveProtocolCc.WakeUpTime(w) : null);
    }
}

/// <summary>Confirms a command of a network transfer.</summary>
/// <param name="sequenceNumber">The sequence number of the command.</param>
public sealed class ZWaveProtocolCommandComplete(byte sequenceNumber) : CommandClass
{
    /// <summary>The sequence number of the command.</summary>
    public byte SequenceNumber => sequenceNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.CommandComplete;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(sequenceNumber);

    internal static ZWaveProtocolCommandComplete Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolCommandComplete(r.ReadByte());
    }
}

/// <summary>A controller announces that it includes or excludes nodes.</summary>
public sealed class ZWaveProtocolTransferPresentation : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="supportsNwi">Whether it supports network-wide inclusion.</param>
    /// <param name="includeNode">It includes a node.</param>
    /// <param name="excludeNode">It excludes a node.</param>
    public ZWaveProtocolTransferPresentation(bool supportsNwi, bool includeNode, bool excludeNode)
    {
        if (includeNode && excludeNode) throw new ArgumentException("includeNode and excludeNode cannot both be true.");
        SupportsNwi = supportsNwi;
        IncludeNode = includeNode;
        ExcludeNode = excludeNode;
    }

    /// <summary>Whether it supports network-wide inclusion.</summary>
    public bool SupportsNwi { get; }

    /// <summary>It includes a node.</summary>
    public bool IncludeNode { get; }

    /// <summary>It excludes a node.</summary>
    public bool ExcludeNode { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.TransferPresentation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((SupportsNwi ? 0x01 : 0) | (ExcludeNode ? 0x02 : 0) | (IncludeNode ? 0x04 : 0)));

    internal static ZWaveProtocolTransferPresentation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var option = r.ReadByte();
        return new ZWaveProtocolTransferPresentation((option & 0x01) != 0, (option & 0x04) != 0, (option & 0x02) != 0);
    }
}

/// <summary>A controller tells another one about a node.</summary>
/// <param name="sequenceNumber">The sequence number.</param>
/// <param name="sourceNodeId">The node that is described.</param>
/// <param name="info">Its protocol info and device class.</param>
public sealed class ZWaveProtocolTransferNodeInformation(byte sequenceNumber, byte sourceNodeId, NodeProtocolInfoAndDeviceClass info) : CommandClass
{
    /// <summary>The sequence number.</summary>
    public byte SequenceNumber => sequenceNumber;

    /// <summary>The node that is described.</summary>
    public byte SourceNodeId => sourceNodeId;

    /// <summary>Its protocol info and device class.</summary>
    public NodeProtocolInfoAndDeviceClass Info => info;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.TransferNodeInformation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        ZWaveProtocolCc.WriteInfo(writer.Byte(sequenceNumber).Byte(sourceNodeId), info.Protocol, info.DeviceClass);

    internal static ZWaveProtocolTransferNodeInformation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolTransferNodeInformation(r.ReadByte(), r.ReadByte(), NodeProtocolInfoAndDeviceClass.Parse(r.ReadRest()).Info);
    }
}

/// <summary>A controller tells another one about the neighbours of a node.</summary>
/// <param name="sequenceNumber">The sequence number.</param>
/// <param name="testedNodeId">The node.</param>
/// <param name="neighborNodeIds">Its neighbours.</param>
public sealed class ZWaveProtocolTransferRangeInformation(byte sequenceNumber, byte testedNodeId, IReadOnlyList<int> neighborNodeIds) : CommandClass
{
    /// <summary>The sequence number.</summary>
    public byte SequenceNumber => sequenceNumber;

    /// <summary>The node.</summary>
    public byte TestedNodeId => testedNodeId;

    /// <summary>Its neighbours.</summary>
    public IReadOnlyList<int> NeighborNodeIds => neighborNodeIds;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.TransferRangeInformation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = ZWaveProtocolCc.Mask(neighborNodeIds);
        writer.Byte(sequenceNumber).Byte(testedNodeId).Byte((byte)mask.Length).Bytes(mask);
    }

    internal static ZWaveProtocolTransferRangeInformation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var sequenceNumber = r.ReadByte();
        var testedNodeId = r.ReadByte();
        return new ZWaveProtocolTransferRangeInformation(sequenceNumber, testedNodeId, ZWaveProtocolCc.ReadMask(ref r, r.ReadByte()));
    }
}

/// <summary>Ends a network transfer.</summary>
/// <param name="status">The result.</param>
public sealed class ZWaveProtocolTransferEnd(NetworkTransferStatus status) : CommandClass
{
    /// <summary>The result.</summary>
    public NetworkTransferStatus Status => status;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.TransferEnd;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)status);

    internal static ZWaveProtocolTransferEnd Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolTransferEnd((NetworkTransferStatus)r.ReadByte());
    }
}

/// <summary>A protocol command that gives a node a route to a destination.</summary>
public abstract class ZWaveProtocolReturnRoute : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="destinationNodeId">Where the route leads.</param>
    /// <param name="routeIndex">Which of the node's routes to the destination this is.</param>
    /// <param name="repeaters">At most <see cref="Routes.MaxRepeaters"/> repeaters.</param>
    /// <param name="destinationWakeUp">The beam the destination needs.</param>
    /// <param name="destinationSpeed">The data rate to the destination.</param>
    protected ZWaveProtocolReturnRoute(byte destinationNodeId, byte routeIndex, IReadOnlyList<int> repeaters, ProtocolWakeUpTime destinationWakeUp,
        ZWaveDataRate destinationSpeed)
    {
        if (repeaters.Count > Routes.MaxRepeaters) throw new ArgumentException("Too many repeaters.");
        DestinationNodeId = destinationNodeId;
        RouteIndex = routeIndex;
        Repeaters = repeaters;
        DestinationWakeUp = destinationWakeUp;
        DestinationSpeed = destinationSpeed;
    }

    /// <summary>Where the route leads.</summary>
    public byte DestinationNodeId { get; }

    /// <summary>Which of the node's routes to the destination this is.</summary>
    public byte RouteIndex { get; }

    /// <summary>The repeaters.</summary>
    public IReadOnlyList<int> Repeaters { get; }

    /// <summary>The beam the destination needs.</summary>
    public ProtocolWakeUpTime DestinationWakeUp { get; }

    /// <summary>The data rate to the destination.</summary>
    public ZWaveDataRate DestinationSpeed { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var speed = DestinationSpeed switch { ZWaveDataRate.Rate100k => 0b100, ZWaveDataRate.Rate40k => 0b010, _ => 0b001 };
        writer.Byte(DestinationNodeId).Byte((byte)((RouteIndex << 4) | Repeaters.Count)).Bytes(ZWaveProtocolCc.Ids(Repeaters))
            .Byte((byte)((speed << 3) | ((byte)DestinationWakeUp << 1)));
    }

    // zwave-js asks for 7 bytes, the length with 4 repeaters, and so rejects the shorter routes it writes itself. Here the
    // length follows from the number of repeaters.
    internal static (byte Destination, byte Index, List<int> Repeaters, ProtocolWakeUpTime WakeUp, ZWaveDataRate Speed) Read(CcFrame frame)
    {
        var r = frame.Reader();
        var destination = r.ReadByte();
        var route = r.ReadByte();
        var repeaters = ZWaveProtocolCc.ReadIds(ref r, route & 0x0F);
        var last = r.ReadByte();
        var speed = ((last >> 3) & 0x07) switch { 0b100 => ZWaveDataRate.Rate100k, 0b010 => ZWaveDataRate.Rate40k, _ => ZWaveDataRate.Rate9k6 };
        return (destination, (byte)(route >> 4), repeaters, (ProtocolWakeUpTime)((last >> 1) & 0x03), speed);
    }
}

/// <summary>Gives a node a route to another node.</summary>
/// <param name="destinationNodeId">Where the route leads.</param>
/// <param name="routeIndex">Which of the node's routes to the destination this is.</param>
/// <param name="repeaters">At most <see cref="Routes.MaxRepeaters"/> repeaters.</param>
/// <param name="destinationWakeUp">The beam the destination needs.</param>
/// <param name="destinationSpeed">The data rate to the destination.</param>
public sealed class ZWaveProtocolAssignReturnRoute(byte destinationNodeId, byte routeIndex, IReadOnlyList<int> repeaters,
    ProtocolWakeUpTime destinationWakeUp, ZWaveDataRate destinationSpeed)
    : ZWaveProtocolReturnRoute(destinationNodeId, routeIndex, repeaters, destinationWakeUp, destinationSpeed)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AssignReturnRoute;

    internal static ZWaveProtocolAssignReturnRoute Parse(CcFrame frame, CcContext context)
    {
        var route = Read(frame);
        return new ZWaveProtocolAssignReturnRoute(route.Destination, route.Index, route.Repeaters, route.WakeUp, route.Speed);
    }
}

/// <summary>Gives a node a route to the SUC.</summary>
/// <param name="destinationNodeId">Where the route leads.</param>
/// <param name="routeIndex">Which of the node's routes to the destination this is.</param>
/// <param name="repeaters">At most <see cref="Routes.MaxRepeaters"/> repeaters.</param>
/// <param name="destinationWakeUp">The beam the destination needs.</param>
/// <param name="destinationSpeed">The data rate to the destination.</param>
public sealed class ZWaveProtocolAssignSucReturnRoute(byte destinationNodeId, byte routeIndex, IReadOnlyList<int> repeaters,
    ProtocolWakeUpTime destinationWakeUp, ZWaveDataRate destinationSpeed)
    : ZWaveProtocolReturnRoute(destinationNodeId, routeIndex, repeaters, destinationWakeUp, destinationSpeed)
{
    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AssignSucReturnRoute;

    internal static ZWaveProtocolAssignSucReturnRoute Parse(CcFrame frame, CcContext context)
    {
        var route = Read(frame);
        return new ZWaveProtocolAssignSucReturnRoute(route.Destination, route.Index, route.Repeaters, route.WakeUp, route.Speed);
    }
}

/// <summary>A controller tells the SUC about a new node.</summary>
/// <param name="newNodeId">The new node.</param>
/// <param name="info">Its node information.</param>
public sealed class ZWaveProtocolNewNodeRegistered(byte newNodeId, NodeInformationFrame info) : CommandClass
{
    /// <summary>The new node.</summary>
    public byte NewNodeId => newNodeId;

    /// <summary>Its node information.</summary>
    public NodeInformationFrame Info => info;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NewNodeRegistered;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        ZWaveProtocolCc.WriteFrame(writer.Byte(newNodeId), info);

    internal static ZWaveProtocolNewNodeRegistered Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolNewNodeRegistered(r.ReadByte(), NodeInformationFrame.Parse(r.ReadRest()));
    }
}

/// <summary>A controller tells the SUC about the neighbours of a node.</summary>
/// <remarks>
/// The neighbours are a bitmask. zwave-js writes one too, but reads the bytes as a list of node IDs, so it does not
/// understand its own command.
/// </remarks>
/// <param name="testedNodeId">The node.</param>
/// <param name="neighborNodeIds">Its neighbours.</param>
public sealed class ZWaveProtocolNewRangeRegistered(byte testedNodeId, IReadOnlyList<int> neighborNodeIds) : CommandClass
{
    /// <summary>The node.</summary>
    public byte TestedNodeId => testedNodeId;

    /// <summary>Its neighbours.</summary>
    public IReadOnlyList<int> NeighborNodeIds => neighborNodeIds;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NewRangeRegistered;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = ZWaveProtocolCc.Mask(neighborNodeIds);
        writer.Byte(testedNodeId).Byte((byte)mask.Length).Bytes(mask);
    }

    internal static ZWaveProtocolNewRangeRegistered Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var testedNodeId = r.ReadByte();
        return new ZWaveProtocolNewRangeRegistered(testedNodeId, ZWaveProtocolCc.ReadMask(ref r, r.ReadByte()));
    }
}

/// <summary>Ends the transfer of the primary role to another controller.</summary>
/// <param name="genericDeviceClass">The generic device class of the sender.</param>
public sealed class ZWaveProtocolTransferNewPrimaryControllerComplete(byte genericDeviceClass) : CommandClass
{
    /// <summary>The generic device class of the sender.</summary>
    public byte GenericDeviceClass => genericDeviceClass;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.TransferNewPrimaryControllerComplete;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(genericDeviceClass);

    internal static ZWaveProtocolTransferNewPrimaryControllerComplete Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolTransferNewPrimaryControllerComplete(r.ReadByte());
    }
}

/// <summary>Asks the SUC for the network changes since the last update.</summary>
public sealed class ZWaveProtocolAutomaticControllerUpdateStart : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AutomaticControllerUpdateStart;
}

/// <summary>Tells a node which node is the SUC.</summary>
/// <param name="sucNodeId">The node ID of the SUC.</param>
/// <param name="isSis">Whether it is also the SIS.</param>
public sealed class ZWaveProtocolSucNodeId(byte sucNodeId, bool isSis) : CommandClass
{
    /// <summary>The node ID of the SUC.</summary>
    public byte NodeIdOfSuc => sucNodeId;

    /// <summary>Whether it is also the SIS.</summary>
    public bool IsSis => isSis;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SucNodeId;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(sucNodeId).Byte(isSis ? (byte)1 : (byte)0);

    internal static ZWaveProtocolSucNodeId Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolSucNodeId(r.ReadByte(), ((r.TryReadByte() ?? 0) & 0x01) != 0);
    }
}

/// <summary>Makes a controller the SUC.</summary>
/// <param name="enableSis">Whether it also becomes the SIS.</param>
public sealed class ZWaveProtocolSetSuc(bool enableSis) : CommandClass
{
    /// <summary>Whether it also becomes the SIS.</summary>
    public bool EnableSis => enableSis;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SetSuc;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(0x01).Byte(enableSis ? (byte)1 : (byte)0);

    internal static ZWaveProtocolSetSuc Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        r.ReadByte(); // always 0x01, to be ignored
        return new ZWaveProtocolSetSuc((r.ReadByte() & 0x01) != 0);
    }
}

/// <summary>The answer to Set SUC.</summary>
/// <param name="accepted">Whether the controller took the role.</param>
/// <param name="isSis">Whether it is also the SIS.</param>
public sealed class ZWaveProtocolSetSucAck(bool accepted, bool isSis) : CommandClass
{
    /// <summary>Whether the controller took the role.</summary>
    public bool Accepted => accepted;

    /// <summary>Whether it is also the SIS.</summary>
    public bool IsSis => isSis;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SetSucAck;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(accepted ? (byte)1 : (byte)0).Byte(isSis ? (byte)1 : (byte)0);

    internal static ZWaveProtocolSetSucAck Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolSetSucAck(r.ReadByte() == 0x01, (r.ReadByte() & 0x01) != 0);
    }
}

/// <summary>A node asks for return routes to other nodes.</summary>
public sealed class ZWaveProtocolStaticRouteRequest : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="requestedNodeIds">The destinations (1-232); at most 5 are sent.</param>
    public ZWaveProtocolStaticRouteRequest(IReadOnlyList<int> requestedNodeIds)
    {
        if (requestedNodeIds.Any(n => n is < 1 or > NodeIds.MaxClassic)) throw new ArgumentException($"All node IDs must be between 1 and {NodeIds.MaxClassic}.");
        RequestedNodeIds = requestedNodeIds;
    }

    /// <summary>The destinations (1-232); at most 5 are sent.</summary>
    public IReadOnlyList<int> RequestedNodeIds { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.StaticRouteRequest;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        for (var i = 0; i < 5; i++) writer.Byte(i < RequestedNodeIds.Count ? (byte)RequestedNodeIds[i] : (byte)0);
    }

    internal static ZWaveProtocolStaticRouteRequest Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolStaticRouteRequest(ZWaveProtocolCc.ReadIds(ref r, 5).FindAll(n => n is > 0 and <= NodeIds.MaxClassic));
    }
}

/// <summary>A node cannot reach the network any more and asks for help.</summary>
/// <param name="lostNodeId">The lost node.</param>
public sealed class ZWaveProtocolLost(byte lostNodeId) : CommandClass
{
    /// <summary>The lost node.</summary>
    public byte LostNodeId => lostNodeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.Lost;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(lostNodeId);

    internal static ZWaveProtocolLost Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolLost(r.ReadByte());
    }
}

/// <summary>The answer to Lost.</summary>
/// <param name="accepted">Whether the lost node will be helped.</param>
public sealed class ZWaveProtocolAcceptLost(bool accepted) : CommandClass
{
    /// <summary>Whether the lost node will be helped.</summary>
    public bool Accepted => accepted;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AcceptLost;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(accepted ? (byte)0x05 : (byte)0x04);

    internal static ZWaveProtocolAcceptLost Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return r.ReadByte() switch
        {
            0x04 => new ZWaveProtocolAcceptLost(false),
            0x05 => new ZWaveProtocolAcceptLost(true),
            var other => throw new ArgumentException($"Unexpected value 0x{other:X2}."),
        };
    }
}

/// <summary>A test frame sent with reduced power.</summary>
public sealed class ZWaveProtocolNopPower : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="powerDampening">How much the power is reduced, in dBm (0-14).</param>
    public ZWaveProtocolNopPower(byte powerDampening)
    {
        if (powerDampening > 14) throw new ArgumentException("The power dampening must be between 0 and 14 dBm.");
        PowerDampening = powerDampening;
    }

    /// <summary>How much the power is reduced, in dBm (0-14).</summary>
    public byte PowerDampening { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NopPower;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(0).Byte(PowerDampening);

    // The one-byte form carries a register value of old radio chips; its index is the dampening.
    private static ReadOnlySpan<byte> OldPowerLevels => [0xF0, 0xC8, 0xA7, 0x91, 0x77, 0x67, 0x60, 0x46, 0x38, 0x35, 0x32, 0x30, 0x24, 0x22, 0x20];

    internal static ZWaveProtocolNopPower Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadByte();
        if (r.TryReadByte() is { } dampening) return new ZWaveProtocolNopPower(dampening); // byte 0 is ignored
        return new ZWaveProtocolNopPower((byte)Math.Max(0, OldPowerLevels.IndexOf(first)));
    }
}

/// <summary>A controller asks the SIS for free node IDs.</summary>
/// <param name="count">How many.</param>
public sealed class ZWaveProtocolReserveNodeIds(byte count) : CcGet<ZWaveProtocolReservedIds>
{
    /// <summary>How many.</summary>
    public byte Count => count;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.ReserveNodeIds;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(count);

    internal static ZWaveProtocolReserveNodeIds Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolReserveNodeIds(r.ReadByte());
    }
}

/// <summary>The node IDs reserved for a controller.</summary>
/// <param name="reservedNodeIds">The node IDs.</param>
public sealed class ZWaveProtocolReservedIds(IReadOnlyList<int> reservedNodeIds) : CommandClass
{
    /// <summary>The node IDs.</summary>
    public IReadOnlyList<int> ReservedNodeIds => reservedNodeIds;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.ReservedIds;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)reservedNodeIds.Count).Bytes(ZWaveProtocolCc.Ids(reservedNodeIds));

    internal static ZWaveProtocolReservedIds Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolReservedIds(ZWaveProtocolCc.ReadIds(ref r, r.ReadByte()));
    }
}

/// <summary>The SUC tells a controller which nodes exist.</summary>
/// <param name="nodeMaskType">The kind of list.</param>
/// <param name="existingNodeIds">The node IDs.</param>
public sealed class ZWaveProtocolNodesExist(byte nodeMaskType, IReadOnlyList<int> existingNodeIds) : CcGet<ZWaveProtocolNodesExistReply>
{
    /// <summary>The kind of list.</summary>
    public byte NodeMaskType => nodeMaskType;

    /// <summary>The node IDs.</summary>
    public IReadOnlyList<int> ExistingNodeIds => existingNodeIds;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NodesExist;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(nodeMaskType).Byte((byte)existingNodeIds.Count).Bytes(ZWaveProtocolCc.Ids(existingNodeIds));

    /// <inheritdoc/>
    protected override bool Matches(ZWaveProtocolNodesExistReply report) => report.NodeMaskType == nodeMaskType;

    internal static ZWaveProtocolNodesExist Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var nodeMaskType = r.ReadByte();
        return new ZWaveProtocolNodesExist(nodeMaskType, ZWaveProtocolCc.ReadIds(ref r, r.ReadByte()));
    }
}

/// <summary>The answer to Nodes Exist.</summary>
/// <param name="nodeMaskType">The kind of list.</param>
/// <param name="nodeListUpdated">Whether the controller updated its list.</param>
public sealed class ZWaveProtocolNodesExistReply(byte nodeMaskType, bool nodeListUpdated) : CommandClass
{
    /// <summary>The kind of list.</summary>
    public byte NodeMaskType => nodeMaskType;

    /// <summary>Whether the controller updated its list.</summary>
    public bool NodeListUpdated => nodeListUpdated;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.NodesExistReply;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(nodeMaskType).Byte(nodeListUpdated ? (byte)1 : (byte)0);

    internal static ZWaveProtocolNodesExistReply Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolNodesExistReply(r.ReadByte(), r.ReadByte() == 0x01);
    }
}

/// <summary>Switches the repeating of network-wide inclusion frames on or off.</summary>
/// <param name="enabled">On or off.</param>
/// <param name="timeoutMinutes">Minutes until it ends, when limited.</param>
public sealed class ZWaveProtocolSetNwiMode(bool enabled, byte? timeoutMinutes = null) : CommandClass
{
    /// <summary>On or off.</summary>
    public bool Enabled => enabled;

    /// <summary>Minutes until it ends, when limited.</summary>
    public byte? TimeoutMinutes => timeoutMinutes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SetNwiMode;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(enabled ? (byte)1 : (byte)0).Byte(timeoutMinutes ?? 0);

    internal static ZWaveProtocolSetNwiMode Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var enabled = r.ReadByte() == 0x01;
        var timeout = r.ReadByte();
        return new ZWaveProtocolSetNwiMode(enabled, timeout == 0 ? null : timeout);
    }
}

/// <summary>Marks which return route to a node is used first.</summary>
/// <param name="targetNodeId">The destination.</param>
/// <param name="routeNumber">The route.</param>
public sealed class ZWaveProtocolAssignReturnRoutePriority(byte targetNodeId, byte routeNumber) : CommandClass
{
    /// <summary>The destination.</summary>
    public byte TargetNodeId => targetNodeId;

    /// <summary>The route.</summary>
    public byte RouteNumber => routeNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AssignReturnRoutePriority;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(targetNodeId).Byte(routeNumber);

    internal static ZWaveProtocolAssignReturnRoutePriority Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolAssignReturnRoutePriority(r.ReadByte(), r.ReadByte());
    }
}

/// <summary>Marks which return route to the SUC is used first.</summary>
/// <param name="targetNodeId">The destination.</param>
/// <param name="routeNumber">The route.</param>
public sealed class ZWaveProtocolAssignSucReturnRoutePriority(byte targetNodeId, byte routeNumber) : CommandClass
{
    /// <summary>The destination.</summary>
    public byte TargetNodeId => targetNodeId;

    /// <summary>The route.</summary>
    public byte RouteNumber => routeNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.AssignSucReturnRoutePriority;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(targetNodeId).Byte(routeNumber);

    internal static ZWaveProtocolAssignSucReturnRoutePriority Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolAssignSucReturnRoutePriority(r.ReadByte(), r.ReadByte());
    }
}

/// <summary>A SmartStart node that is already included announces itself after it was powered on.</summary>
/// <param name="nwiHomeId">Its home ID for network-wide inclusion (from its DSK).</param>
public sealed class ZWaveProtocolSmartStartIncludedNodeInformation(uint nwiHomeId) : CommandClass
{
    /// <summary>Its home ID for network-wide inclusion (from its DSK).</summary>
    public uint NwiHomeId => nwiHomeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveProtocol;

    /// <inheritdoc/>
    public override byte Command => ZWaveProtocolCc.SmartStartIncludedNodeInformation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt32(nwiHomeId);

    internal static ZWaveProtocolSmartStartIncludedNodeInformation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWaveProtocolSmartStartIncludedNodeInformation(r.ReadUInt32());
    }
}

/// <summary>
/// Z-Wave Long Range CC (0x04): the protocol frames of Long Range. zwave-js knows the CC but none of its commands, so every
/// command is a <see cref="ZWaveLongRangeCommand"/> with its raw data.
/// </summary>
public static class ZWaveLongRangeCc
{
    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ZWaveLongRange, 1,
        Enumerable.Range(0, 256).ToDictionary(c => (byte)c, _ => (CcParser)ZWaveLongRangeCommand.Parse));
}

/// <summary>A Z-Wave Long Range protocol command.</summary>
/// <param name="command">The command.</param>
/// <param name="data">The bytes after the command.</param>
public sealed class ZWaveLongRangeCommand(byte command, ReadOnlyMemory<byte> data = default) : CommandClass
{
    /// <summary>The bytes after the command.</summary>
    public ReadOnlyMemory<byte> Data => data;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWaveLongRange;

    /// <inheritdoc/>
    public override byte Command => command;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(data.Span);

    internal static ZWaveLongRangeCommand Parse(CcFrame frame, CcContext context) => new(frame.Command, frame.Payload);
}
