using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;

// Ported from zwave-js serial/src/serialapi/network-mgmt/AddNodeToNetworkRequest.ts, RemoveNodeFromNetworkRequest.ts
// and SetLearnModeMessages.ts. These are codecs only: the inclusion, exclusion and learn mode flows live in the
// controller layer. Status reports after the first callback arrive unsolicited; MessageRegistry parses them.

// ── AddNodeToNetwork (0x4A) ────────────────────────────────────────────────────

/// <summary>What <c>AddNodeToNetwork</c> should do (the low nibble of the mode byte).</summary>
/// <remarks>Ported from zwave-js <c>AddNodeType</c>.</remarks>
public enum AddNodeType : byte
{
    /// <summary>Include any node.</summary>
    Any = 1,
    /// <summary>Include a controller.</summary>
    Controller = 2,
    /// <summary>Include an end node (zwave-js <c>Slave</c>).</summary>
    EndNode = 3,
    /// <summary>Include a node that is already in the network (controller replication).</summary>
    Existing = 4,
    /// <summary>Stop inclusion.</summary>
    Stop = 5,
    /// <summary>Stop controller replication.</summary>
    StopControllerReplication = 6,
    /// <summary>Include a SmartStart node by its DSK (see <see cref="AddNodeDskToNetworkRequest"/>).</summary>
    SmartStartDsk = 8,
    /// <summary>Listen for SmartStart inclusion requests (see <see cref="EnableSmartStartListenRequest"/>).</summary>
    SmartStartListen = 9,
}

/// <summary>Status of an <c>AddNodeToNetwork</c> callback.</summary>
/// <remarks>Ported from zwave-js <c>AddNodeStatus</c>.</remarks>
public enum AddNodeStatus : byte
{
    /// <summary>The controller is ready to include (learn ready).</summary>
    Ready = 1,
    /// <summary>A node was found.</summary>
    NodeFound = 2,
    /// <summary>An end node is being added; the node information follows (zwave-js <c>AddingSlave</c>).</summary>
    AddingEndNode = 3,
    /// <summary>A controller is being added; the node information follows.</summary>
    AddingController = 4,
    /// <summary>The protocol part is done; the host should now stop inclusion.</summary>
    ProtocolDone = 5,
    /// <summary>Inclusion is done (answer to Stop); carries the new node ID.</summary>
    Done = 6,
    /// <summary>Inclusion failed.</summary>
    Failed = 7,
}

/// <summary>Bits of the <c>AddNodeToNetwork</c> mode byte above the type.</summary>
internal static class AddNodeFlags
{
    public const byte HighPower = 0x80;
    public const byte NetworkWide = 0x40;
    public const byte ProtocolLongRange = 0x20;
}

/// <summary>
/// Starts or stops classic inclusion: <c>mode | flags, callback</c>. The command's callback is the first status report:
/// <see cref="AddNodeStatus.Ready"/> (or Failed) after a start, <see cref="AddNodeStatus.Done"/> (or Failed) after a stop.
/// The reports in between (NodeFound, Adding…, ProtocolDone) arrive unsolicited.
/// </summary>
/// <remarks>Ported from zwave-js <c>AddNodeToNetworkRequest</c> and <c>testCallbackForAddNodeRequest</c>.</remarks>
public sealed class AddNodeToNetworkRequest : SerialApiRequest<AddNodeStatusReport>
{
    private readonly bool _waitForCallback;

    /// <summary>Creates the request.</summary>
    /// <param name="addNodeType">What to do. The SmartStart modes have their own requests.</param>
    /// <param name="highPower">Transmit at full power.</param>
    /// <param name="networkWide">Network-wide inclusion (NWI).</param>
    /// <param name="waitForCallback">
    /// False sends callback ID 0 and waits for nothing; zwave-js does that to stop inclusion after a failure or when
    /// leaving SmartStart listen mode. Send such a request with <c>ExecuteAsync</c>: there is no typed answer.
    /// </param>
    public AddNodeToNetworkRequest(AddNodeType addNodeType, bool highPower = true, bool networkWide = true, bool waitForCallback = true)
    {
        if (addNodeType is AddNodeType.SmartStartDsk or AddNodeType.SmartStartListen)
            throw new ArgumentException("Use AddNodeDskToNetworkRequest or EnableSmartStartListenRequest for the SmartStart modes.", nameof(addNodeType));
        AddNodeType = addNodeType;
        HighPower = highPower;
        NetworkWide = networkWide;
        _waitForCallback = waitForCallback;
    }

    /// <summary>What to do.</summary>
    public AddNodeType AddNodeType { get; }

    /// <summary>Transmit at full power.</summary>
    public bool HighPower { get; }

    /// <summary>Network-wide inclusion.</summary>
    public bool NetworkWide { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AddNodeToNetwork;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsCallback => _waitForCallback;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        var mode = (byte)AddNodeType;
        if (HighPower) mode |= AddNodeFlags.HighPower;
        if (NetworkWide) mode |= AddNodeFlags.NetworkWide;
        writer.Byte(mode).Byte(CallbackId);
    }

    /// <inheritdoc/>
    public override bool IsExpectedCallback(SerialMessage message)
    {
        if (!base.IsExpectedCallback(message)) return false;
        if (message.Payload.Length < 2) return false;
        var status = (AddNodeStatus)message.Payload.Span[1];
        return AddNodeType switch
        {
            AddNodeType.Stop or AddNodeType.StopControllerReplication => status is AddNodeStatus.Done or AddNodeStatus.Failed,
            _ => status is AddNodeStatus.Ready or AddNodeStatus.Failed,
        };
    }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => AddNodeStatusReport.Parse(message, context);
}

/// <summary>
/// Includes a SmartStart node: <c>0x08 | flags, callback, NWI home ID (4), auth home ID (4)</c>. The callback is the
/// Ready (or Failed) status report; the rest arrive unsolicited.
/// </summary>
/// <remarks>Ported from zwave-js <c>AddNodeDSKToNetworkRequest</c>.</remarks>
public sealed class AddNodeDskToNetworkRequest : SerialApiRequest<AddNodeStatusReport>
{
    private readonly byte[] _nwiHomeId;
    private readonly byte[] _authHomeId;

    /// <summary>Creates the request.</summary>
    /// <param name="nwiHomeId">The node's NWI home ID (4 bytes, see <see cref="Dsk.NwiHomeId"/>).</param>
    /// <param name="authHomeId">The node's authentication home ID (4 bytes, see <see cref="Dsk.AuthHomeId"/>).</param>
    /// <param name="highPower">Transmit at full power.</param>
    /// <param name="networkWide">Network-wide inclusion.</param>
    /// <param name="protocol">Include as classic Z-Wave or as Long Range.</param>
    public AddNodeDskToNetworkRequest(ReadOnlySpan<byte> nwiHomeId, ReadOnlySpan<byte> authHomeId, bool highPower = true, bool networkWide = true,
        ZWaveProtocol protocol = ZWaveProtocol.ZWave)
    {
        if (nwiHomeId.Length != 4) throw new ArgumentException("The NWI home ID is 4 bytes.", nameof(nwiHomeId));
        if (authHomeId.Length != 4) throw new ArgumentException("The auth home ID is 4 bytes.", nameof(authHomeId));
        _nwiHomeId = nwiHomeId.ToArray();
        _authHomeId = authHomeId.ToArray();
        HighPower = highPower;
        NetworkWide = networkWide;
        Protocol = protocol;
    }

    /// <summary>Creates the request from the node's DSK (16 bytes), deriving both home IDs.</summary>
    /// <param name="dsk">The DSK.</param>
    /// <param name="protocol">Include as classic Z-Wave or as Long Range.</param>
    /// <param name="highPower">Transmit at full power.</param>
    /// <param name="networkWide">Network-wide inclusion.</param>
    public static AddNodeDskToNetworkRequest FromDsk(ReadOnlySpan<byte> dsk, ZWaveProtocol protocol = ZWaveProtocol.ZWave, bool highPower = true,
        bool networkWide = true) =>
        new(Dsk.NwiHomeId(dsk), Dsk.AuthHomeId(dsk), highPower, networkWide, protocol);

    /// <summary>The NWI home ID.</summary>
    public ReadOnlyMemory<byte> NwiHomeId => _nwiHomeId;

    /// <summary>The auth home ID.</summary>
    public ReadOnlyMemory<byte> AuthHomeId => _authHomeId;

    /// <summary>Transmit at full power.</summary>
    public bool HighPower { get; }

    /// <summary>Network-wide inclusion.</summary>
    public bool NetworkWide { get; }

    /// <summary>Classic or Long Range.</summary>
    public ZWaveProtocol Protocol { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AddNodeToNetwork;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        var mode = (byte)AddNodeType.SmartStartDsk;
        if (HighPower) mode |= AddNodeFlags.HighPower;
        if (NetworkWide) mode |= AddNodeFlags.NetworkWide;
        if (Protocol == ZWaveProtocol.LongRange) mode |= AddNodeFlags.ProtocolLongRange;
        writer.Byte(mode).Byte(CallbackId).Bytes(_nwiHomeId).Bytes(_authHomeId);
    }

    /// <inheritdoc/>
    public override bool IsExpectedCallback(SerialMessage message) =>
        base.IsExpectedCallback(message) && message.Payload.Length >= 2
        && (AddNodeStatus)message.Payload.Span[1] is AddNodeStatus.Ready or AddNodeStatus.Failed;

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => AddNodeStatusReport.Parse(message, context);
}

/// <summary>
/// Puts the controller into SmartStart listen mode: <c>0x49, 0</c> (network-wide, no callback). Inclusion requests then
/// arrive as <c>ApplicationUpdateRequest</c> 0x85/0x87.
/// </summary>
/// <remarks>Ported from zwave-js <c>EnableSmartStartListenRequest</c>.</remarks>
public sealed class EnableSmartStartListenRequest : SerialApiRequest
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AddNodeToNetwork;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.Byte((byte)AddNodeType.SmartStartListen | AddNodeFlags.NetworkWide).Byte(0);
}

/// <summary>
/// A status report of the inclusion process: <c>callback, status[, context]</c>. <see cref="AddNodeStatus.Done"/>
/// carries the new node ID, Adding… the node information; the other statuses carry nothing.
/// </summary>
/// <remarks>Ported from zwave-js <c>AddNodeToNetworkRequestStatusReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The status.</param>
/// <param name="NodeId">The node ID: from <see cref="NodeInfo"/> while adding, the new node at Done (when the controller sends it).</param>
/// <param name="NodeInfo">The node information (only with <see cref="AddNodeStatus.AddingEndNode"/> and <see cref="AddNodeStatus.AddingController"/>).</param>
public sealed record AddNodeStatusReport(SerialMessage Raw, byte CallbackId, AddNodeStatus Status, ushort? NodeId, NodeUpdatePayload? NodeInfo)
    : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>Failed is the only status that reports failure.</summary>
    public bool IsOk => Status != AddNodeStatus.Failed;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static AddNodeStatusReport Parse(SerialMessage message, SerialApiContext context)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var reader = new PayloadReader(message.Payload.Span);
        var callbackId = reader.ReadByte();
        var status = (AddNodeStatus)reader.ReadByte();
        switch (status)
        {
            case AddNodeStatus.Done:
                // Some controllers leave the node ID out when the inclusion ended without a node.
                ushort? nodeId = reader.Remaining >= (int)context.NodeIdType ? reader.ReadNodeId(context.NodeIdType) : null;
                return new AddNodeStatusReport(message, callbackId, status, nodeId, null);
            case AddNodeStatus.AddingEndNode:
            case AddNodeStatus.AddingController:
                var info = NodeUpdatePayload.Parse(reader.ReadRest(), context.NodeIdType);
                return new AddNodeStatusReport(message, callbackId, status, info.NodeId, info);
            default:
                return new AddNodeStatusReport(message, callbackId, status, null, null);
        }
    }
}

/// <summary>Network discovery timeouts from the Silicon Labs application programmer's guide.</summary>
/// <remarks>Ported from zwave-js <c>computeNeighborDiscoveryTimeout</c> (<c>AddNodeToNetworkRequest.ts</c>).</remarks>
public static class NeighborDiscovery
{
    /// <summary>
    /// How long a node may take to discover its neighbors: 76 s + 217 ms per listening node + 3517 ms per FLiRS node,
    /// + 732 ms per node when the new node is a controller. Count only classic (non-Long Range) nodes.
    /// </summary>
    /// <param name="listeningNodes">Always-listening classic nodes in the network.</param>
    /// <param name="frequentListeningNodes">FLiRS classic nodes in the network.</param>
    /// <param name="totalNodes">All classic nodes in the network.</param>
    /// <param name="nodeType">Whether the node doing the discovery is a controller.</param>
    public static TimeSpan Timeout(int listeningNodes, int frequentListeningNodes, int totalNodes, NodeType nodeType) =>
        TimeSpan.FromMilliseconds(76000 + listeningNodes * 217 + frequentListeningNodes * 3517
            + (nodeType == NodeType.Controller ? totalNodes * 732 : 0));
}

// ── RemoveNodeFromNetwork (0x4B) ───────────────────────────────────────────────

/// <summary>What <c>RemoveNodeFromNetwork</c> should do.</summary>
/// <remarks>Ported from zwave-js <c>RemoveNodeType</c>.</remarks>
public enum RemoveNodeType : byte
{
    /// <summary>Exclude any node.</summary>
    Any = 1,
    /// <summary>Exclude a controller.</summary>
    Controller = 2,
    /// <summary>Exclude an end node (zwave-js <c>Slave</c>).</summary>
    EndNode = 3,
    /// <summary>Stop exclusion.</summary>
    Stop = 5,
}

/// <summary>Status of a <c>RemoveNodeFromNetwork</c> callback.</summary>
/// <remarks>Ported from zwave-js <c>RemoveNodeStatus</c>.</remarks>
public enum RemoveNodeStatus : byte
{
    /// <summary>The controller is ready to exclude.</summary>
    Ready = 1,
    /// <summary>A node was found.</summary>
    NodeFound = 2,
    /// <summary>An end node is being removed; its node ID follows (zwave-js <c>RemovingSlave</c>).</summary>
    RemovingEndNode = 3,
    /// <summary>A controller is being removed; its node ID follows.</summary>
    RemovingController = 4,
    /// <summary>Not in the spec, but some controllers send it when stopping a failed exclusion. Treated like Done.</summary>
    Reserved0x05 = 5,
    /// <summary>Exclusion is done (answer to Stop).</summary>
    Done = 6,
    /// <summary>Exclusion failed.</summary>
    Failed = 7,
}

/// <summary>
/// Starts or stops exclusion: <c>mode | flags, callback</c>. The callback is Ready (or Failed) after a start and
/// Done, 0x05 or Failed after a stop; the reports in between arrive unsolicited.
/// </summary>
/// <remarks>Ported from zwave-js <c>RemoveNodeFromNetworkRequest</c> and <c>testCallbackForRemoveNodeRequest</c>.</remarks>
/// <param name="removeNodeType">What to do.</param>
/// <param name="highPower">Transmit at full power.</param>
/// <param name="networkWide">Network-wide exclusion.</param>
/// <param name="waitForCallback">
/// False sends callback ID 0 and waits for nothing (zwave-js does that to stop exclusion after a failure). Send such a
/// request with <c>ExecuteAsync</c>: there is no typed answer.
/// </param>
public sealed class RemoveNodeFromNetworkRequest(RemoveNodeType removeNodeType, bool highPower = true, bool networkWide = true,
    bool waitForCallback = true) : SerialApiRequest<RemoveNodeStatusReport>
{
    /// <summary>What to do.</summary>
    public RemoveNodeType RemoveNodeType => removeNodeType;

    /// <summary>Transmit at full power.</summary>
    public bool HighPower => highPower;

    /// <summary>Network-wide exclusion.</summary>
    public bool NetworkWide => networkWide;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.RemoveNodeFromNetwork;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsCallback => waitForCallback;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        var mode = (byte)removeNodeType;
        if (highPower) mode |= AddNodeFlags.HighPower;
        if (networkWide) mode |= AddNodeFlags.NetworkWide;
        writer.Byte(mode).Byte(CallbackId);
    }

    /// <inheritdoc/>
    public override bool IsExpectedCallback(SerialMessage message)
    {
        if (!base.IsExpectedCallback(message)) return false;
        if (message.Payload.Length < 2) return false;
        var status = (RemoveNodeStatus)message.Payload.Span[1];
        return removeNodeType switch
        {
            // Some controllers answer a Stop after a failed exclusion with the undocumented 0x05.
            RemoveNodeType.Stop => status is RemoveNodeStatus.Done or RemoveNodeStatus.Reserved0x05 or RemoveNodeStatus.Failed,
            _ => status is RemoveNodeStatus.Ready or RemoveNodeStatus.Failed,
        };
    }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => RemoveNodeStatusReport.Parse(message, context);
}

/// <summary>A status report of the exclusion process: <c>callback, status[, node ID]</c>.</summary>
/// <remarks>Ported from zwave-js <c>RemoveNodeFromNetworkRequestStatusReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The status.</param>
/// <param name="NodeId">The node being removed (only with Removing…).</param>
public sealed record RemoveNodeStatusReport(SerialMessage Raw, byte CallbackId, RemoveNodeStatus Status, ushort? NodeId)
    : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>Failed is the only status that reports failure.</summary>
    public bool IsOk => Status != RemoveNodeStatus.Failed;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static RemoveNodeStatusReport Parse(SerialMessage message, SerialApiContext context)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var reader = new PayloadReader(message.Payload.Span);
        var callbackId = reader.ReadByte();
        var status = (RemoveNodeStatus)reader.ReadByte();
        ushort? nodeId = status is RemoveNodeStatus.RemovingEndNode or RemoveNodeStatus.RemovingController
            ? reader.ReadNodeId(context.NodeIdType)
            : null;
        return new RemoveNodeStatusReport(message, callbackId, status, nodeId);
    }
}

// ── SetLearnMode (0x50) ────────────────────────────────────────────────────────

/// <summary>What <c>SetLearnMode</c> should do.</summary>
/// <remarks>Ported from zwave-js <c>LearnModeIntent</c>.</remarks>
public enum LearnModeIntent : byte
{
    /// <summary>Stop (legacy API).</summary>
    LegacyStop = 0x00,
    /// <summary>Classic inclusion or exclusion (legacy API).</summary>
    LegacyInclusionExclusion = 0x01,
    /// <summary>Network-wide inclusion (legacy API).</summary>
    LegacyNetworkWideInclusion = 0x02,
    /// <summary>Network-wide exclusion (legacy API).</summary>
    LegacyNetworkWideExclusion = 0x03,
    /// <summary>Stop.</summary>
    Stop = 0x80,
    /// <summary>Inclusion: direct range first, then four network-wide attempts.</summary>
    Inclusion = 0x81,
    /// <summary>Direct-range exclusion.</summary>
    DirectExclusion = 0x82,
    /// <summary>Network-wide exclusion.</summary>
    NetworkWideExclusion = 0x83,
    /// <summary>SmartStart.</summary>
    SmartStart = 0x84,
}

/// <summary>Status of a <c>SetLearnMode</c> callback.</summary>
/// <remarks>Ported from zwave-js <c>LearnModeStatus</c>.</remarks>
public enum LearnModeStatus : byte
{
    /// <summary>Learn mode started.</summary>
    Started = 0x01,
    /// <summary>The protocol part is done (not in the spec, but sent by the firmware).</summary>
    ProtocolDone = 0x05,
    /// <summary>Learn mode completed.</summary>
    Completed = 0x06,
    /// <summary>Learn mode failed.</summary>
    Failed = 0x07,
}

/// <summary>
/// Enters or leaves learn mode, to join or leave another network: <c>intent, callback</c>. Only the response is awaited;
/// the callbacks can take 30 s or more and arrive unsolicited (<see cref="SetLearnModeCallback"/>).
/// </summary>
/// <remarks>Ported from zwave-js <c>SetLearnModeRequest</c>.</remarks>
/// <param name="intent">What to do.</param>
public sealed class SetLearnModeRequest(LearnModeIntent intent) : SerialApiRequest<SetLearnModeResponse>
{
    /// <summary>What to do.</summary>
    public LearnModeIntent Intent => intent;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetLearnMode;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool NeedsCallbackId => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte((byte)intent).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new SetLearnModeResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the controller accepted the learn mode change.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Accepted.</param>
public sealed record SetLearnModeResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}

/// <summary>A learn mode status: <c>callback, status, assigned node ID, length, status message</c>.</summary>
/// <remarks>Ported from zwave-js <c>SetLearnModeCallback</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The status.</param>
/// <param name="AssignedNodeId">The node ID the controller got (0xEF while just started).</param>
/// <param name="StatusMessage">Extra status bytes, usually empty.</param>
public sealed record SetLearnModeCallback(SerialMessage Raw, byte CallbackId, LearnModeStatus Status, ushort AssignedNodeId,
    ReadOnlyMemory<byte> StatusMessage) : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>The node ID field while learn mode has only started and no ID is assigned yet.</summary>
    public const ushort EmptyNodeId = 0xEF;

    /// <summary>Failed is the only status that reports failure.</summary>
    public bool IsOk => Status != LearnModeStatus.Failed;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static SetLearnModeCallback Parse(SerialMessage message, SerialApiContext context)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var reader = new PayloadReader(message.Payload.Span);
        var callbackId = reader.ReadByte();
        var status = (LearnModeStatus)reader.ReadByte();
        var nodeId = reader.ReadNodeId(context.NodeIdType);
        var statusMessage = ReadOnlyMemory<byte>.Empty;
        if (reader.HasMore)
        {
            var length = reader.ReadByte();
            var start = reader.Position;
            // zwave-js takes what is there (subarray clamps).
            statusMessage = message.Payload.Slice(start, Math.Min(length, reader.Remaining));
        }
        return new SetLearnModeCallback(message, callbackId, status, nodeId, statusMessage);
    }

    /// <summary>Encodes the payload (for the mock controller).</summary>
    public static byte[] Encode(byte callbackId, LearnModeStatus status, ushort assignedNodeId, ReadOnlySpan<byte> statusMessage, NodeIdType nodeIdType) =>
        new PayloadWriter().Byte(callbackId).Byte((byte)status).NodeId(assignedNodeId, nodeIdType)
            .Byte((byte)statusMessage.Length).Bytes(statusMessage).ToArray();
}
