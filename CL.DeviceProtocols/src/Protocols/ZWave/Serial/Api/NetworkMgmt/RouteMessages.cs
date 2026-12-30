using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;

// Ported from zwave-js serial/src/serialapi/network-mgmt/RequestNodeNeighborUpdateMessages.ts, GetRoutingInfoMessages.ts,
// AssignReturnRouteMessages.ts, DeleteReturnRouteMessages.ts, AssignSUCReturnRouteMessages.ts,
// DeleteSUCReturnRouteMessages.ts, AssignPriorityReturnRouteMessages.ts, AssignPrioritySUCReturnRouteMessages.ts,
// GetPriorityRouteMessages.ts and SetPriorityRouteMessages.ts.

// ── RequestNodeNeighborUpdate (0x48) ───────────────────────────────────────────

/// <summary>Progress of a neighbor update.</summary>
/// <remarks>Ported from zwave-js <c>NodeNeighborUpdateStatus</c>.</remarks>
public enum NodeNeighborUpdateStatus : byte
{
    /// <summary>The node started its neighbor discovery.</summary>
    UpdateStarted = 0x21,
    /// <summary>Done.</summary>
    UpdateDone = 0x22,
    /// <summary>Failed.</summary>
    UpdateFailed = 0x23,
}

/// <summary>
/// Asks a node to rediscover its neighbors: <c>node, callback</c>. The callback comes in stages: Started, then Done or
/// Failed (<see cref="IMultiStageCallback"/>).
/// </summary>
/// <remarks>Ported from zwave-js <c>RequestNodeNeighborUpdateRequest</c>.</remarks>
/// <param name="nodeId">The node.</param>
/// <param name="discoveryTimeout">How long to wait for each stage; compute it with <see cref="NeighborDiscovery.Timeout"/>.</param>
public sealed class RequestNodeNeighborUpdateRequest(ushort nodeId, TimeSpan discoveryTimeout) : SerialApiRequest<NodeNeighborUpdateReport>
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.RequestNodeNeighborUpdate;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    public override TimeSpan? CallbackTimeout => discoveryTimeout;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(nodeId, context.NodeIdType).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => NodeNeighborUpdateReport.Parse(message);
}

/// <summary>One stage of a neighbor update: <c>callback, status</c>.</summary>
/// <remarks>Ported from zwave-js <c>RequestNodeNeighborUpdateReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The stage.</param>
public sealed record NodeNeighborUpdateReport(SerialMessage Raw, byte CallbackId, NodeNeighborUpdateStatus Status)
    : ISerialApiMessage, ISuccessIndicator, IMultiStageCallback
{
    /// <inheritdoc/>
    public bool IsOk => Status != NodeNeighborUpdateStatus.UpdateFailed;

    /// <inheritdoc/>
    public bool IsFinal => Status == NodeNeighborUpdateStatus.UpdateDone;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static NodeNeighborUpdateReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        return new NodeNeighborUpdateReport(message, reader.ReadByte(), (NodeNeighborUpdateStatus)reader.ReadByte());
    }
}

// ── GetRoutingInfo (0x80) ──────────────────────────────────────────────────────

/// <summary>Asks for a node's neighbor table (no radio traffic): <c>node, options, 0</c>.</summary>
/// <remarks>Ported from zwave-js <c>GetRoutingInfoRequest</c>.</remarks>
/// <param name="nodeId">The node.</param>
/// <param name="removeNonRepeaters">Leave out neighbors that cannot repeat.</param>
/// <param name="removeBadLinks">Leave out bad links.</param>
public sealed class GetRoutingInfoRequest(ushort nodeId, bool removeNonRepeaters = false, bool removeBadLinks = false)
    : SerialApiRequest<GetRoutingInfoResponse>
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetRoutingInfo;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        var options = (byte)((removeBadLinks ? 0x80 : 0) | (removeNonRepeaters ? 0x40 : 0));
        // The callback ID byte must be 0 according to the Host API.
        writer.NodeId(nodeId, context.NodeIdType).Byte(options).Byte(0);
    }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new GetRoutingInfoResponse(message, message.Payload.Length == NodeIds.NodeMaskBytes
            ? [.. BitMask.Parse(message.Payload.Span).Select(n => (ushort)n)]
            : []);
}

/// <summary>The neighbors of a node.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="NodeIds">The neighbors. Empty when the answer is not a 29-byte node mask.</param>
public sealed record GetRoutingInfoResponse(SerialMessage Raw, IReadOnlyList<ushort> NodeIds) : ISerialApiMessage;

// ── Return routes ──────────────────────────────────────────────────────────────

/// <summary>Base of the return route commands: response "started", then a callback with the transmit status.</summary>
public abstract class ReturnRouteRequestBase : SerialApiRequest<RouteTransmitReport>
{
    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new WasSentResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => RouteTransmitReport.Parse(message);
}

/// <summary>Outcome of a return route command: <c>callback, transmit status</c>.</summary>
/// <remarks>Ported from zwave-js <c>AssignReturnRouteRequestTransmitReport</c> and its siblings.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="TransmitStatus">The transmit status.</param>
public sealed record RouteTransmitReport(SerialMessage Raw, byte CallbackId, TransmitStatus TransmitStatus) : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>
    /// Only <see cref="TransmitStatus.NoAck"/> counts as failure, as in zwave-js: the other failures mean the node could
    /// not be reached, and that should not mark the node dead.
    /// </summary>
    public bool IsOk => TransmitStatus != TransmitStatus.NoAck;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static RouteTransmitReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        return new RouteTransmitReport(message, reader.ReadByte(), (TransmitStatus)reader.ReadByte());
    }
}

/// <summary>Assigns a node a return route to another node: <c>node, destination, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>AssignReturnRouteRequest</c>.</remarks>
public sealed class AssignReturnRouteRequest : ReturnRouteRequestBase
{
    /// <summary>Creates the request.</summary>
    /// <param name="nodeId">The node that gets the route.</param>
    /// <param name="destinationNodeId">Where the route leads. Must differ from <paramref name="nodeId"/>.</param>
    public AssignReturnRouteRequest(ushort nodeId, ushort destinationNodeId)
    {
        if (nodeId == destinationNodeId) throw new ArgumentException("The source and destination node must not be identical.", nameof(destinationNodeId));
        NodeId = nodeId;
        DestinationNodeId = destinationNodeId;
    }

    /// <summary>The node that gets the route.</summary>
    public ushort NodeId { get; }

    /// <summary>Where the route leads.</summary>
    public ushort DestinationNodeId { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AssignReturnRoute;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(NodeId, context.NodeIdType).NodeId(DestinationNodeId, context.NodeIdType).Byte(CallbackId);
}

/// <summary>Deletes all return routes of a node: <c>node, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>DeleteReturnRouteRequest</c>.</remarks>
/// <param name="nodeId">The node.</param>
public sealed class DeleteReturnRouteRequest(ushort nodeId) : ReturnRouteRequestBase
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.DeleteReturnRoute;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.NodeId(nodeId, context.NodeIdType).Byte(CallbackId);
}

/// <summary>Base of the SUC return route commands, with the zwave-js workaround for controllers that answer with the wrong function.</summary>
public abstract class SucReturnRouteRequestBase(ushort nodeId, bool disableCallbackFunctionTypeCheck) : ReturnRouteRequestBase
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <summary>
    /// Accept the callback with either SUC return route function. Some controllers answer <c>AssignSucReturnRoute</c>
    /// with a <c>DeleteSucReturnRoute</c> callback and the other way round.
    /// </summary>
    public bool DisableCallbackFunctionTypeCheck => disableCallbackFunctionTypeCheck;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.NodeId(nodeId, context.NodeIdType).Byte(CallbackId);

    /// <inheritdoc/>
    /// <remarks>
    /// zwave-js accepts any callback with the right callback ID when the check is off; here the function must still be
    /// one of the two SUC return route functions, so unrelated requests are not mistaken for the callback.
    /// </remarks>
    public override bool IsExpectedCallback(SerialMessage message)
    {
        if (base.IsExpectedCallback(message)) return true;
        return disableCallbackFunctionTypeCheck && message.Type == MessageType.Request
            && message.Function is FunctionType.AssignSucReturnRoute or FunctionType.DeleteSucReturnRoute
            && message.Payload.Length > 0 && message.Payload.Span[0] == CallbackId;
    }
}

/// <summary>Assigns a node a return route to the SUC: <c>node, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>AssignSUCReturnRouteRequest</c>.</remarks>
/// <param name="nodeId">The node.</param>
/// <param name="disableCallbackFunctionTypeCheck">See <see cref="SucReturnRouteRequestBase.DisableCallbackFunctionTypeCheck"/>.</param>
public sealed class AssignSucReturnRouteRequest(ushort nodeId, bool disableCallbackFunctionTypeCheck = false)
    : SucReturnRouteRequestBase(nodeId, disableCallbackFunctionTypeCheck)
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AssignSucReturnRoute;
}

/// <summary>Deletes a node's return routes to the SUC: <c>node, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>DeleteSUCReturnRouteRequest</c>.</remarks>
/// <param name="nodeId">The node.</param>
/// <param name="disableCallbackFunctionTypeCheck">See <see cref="SucReturnRouteRequestBase.DisableCallbackFunctionTypeCheck"/>.</param>
public sealed class DeleteSucReturnRouteRequest(ushort nodeId, bool disableCallbackFunctionTypeCheck = false)
    : SucReturnRouteRequestBase(nodeId, disableCallbackFunctionTypeCheck)
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.DeleteSucReturnRoute;
}

/// <summary>
/// Assigns a node a fixed (priority) return route to another node: <c>node, destination, repeater ×4, speed, callback</c>.
/// </summary>
/// <remarks>Ported from zwave-js <c>AssignPriorityReturnRouteRequest</c>.</remarks>
public sealed class AssignPriorityReturnRouteRequest : ReturnRouteRequestBase
{
    private readonly byte[] _repeaters;

    /// <summary>Creates the request.</summary>
    /// <param name="nodeId">The node that gets the route.</param>
    /// <param name="destinationNodeId">Where the route leads. Must differ from <paramref name="nodeId"/>.</param>
    /// <param name="repeaters">Up to four repeaters (classic node IDs); empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    public AssignPriorityReturnRouteRequest(ushort nodeId, ushort destinationNodeId, IEnumerable<ushort> repeaters, ZWaveDataRate routeSpeed)
    {
        if (nodeId == destinationNodeId) throw new ArgumentException("The source and destination node must not be identical.", nameof(destinationNodeId));
        _repeaters = Routes.ValidateRepeaters(repeaters, nameof(repeaters));
        NodeId = nodeId;
        DestinationNodeId = destinationNodeId;
        RouteSpeed = routeSpeed;
    }

    /// <summary>The node that gets the route.</summary>
    public ushort NodeId { get; }

    /// <summary>Where the route leads.</summary>
    public ushort DestinationNodeId { get; }

    /// <summary>The repeaters (without the zero padding).</summary>
    public IReadOnlyList<byte> Repeaters => [.. _repeaters.Where(r => r != 0)];

    /// <summary>The data rate.</summary>
    public ZWaveDataRate RouteSpeed { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AssignPriorityReturnRoute;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(NodeId, context.NodeIdType).NodeId(DestinationNodeId, context.NodeIdType)
            .Bytes(_repeaters).Byte((byte)RouteSpeed).Byte(CallbackId);
}

/// <summary>Assigns a node a fixed (priority) return route to the SUC: <c>node, repeater ×4, speed, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>AssignPrioritySUCReturnRouteRequest</c>.</remarks>
public sealed class AssignPrioritySucReturnRouteRequest : ReturnRouteRequestBase
{
    private readonly byte[] _repeaters;

    /// <summary>Creates the request.</summary>
    /// <param name="nodeId">The node that gets the route.</param>
    /// <param name="repeaters">Up to four repeaters (classic node IDs); empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    public AssignPrioritySucReturnRouteRequest(ushort nodeId, IEnumerable<ushort> repeaters, ZWaveDataRate routeSpeed)
    {
        _repeaters = Routes.ValidateRepeaters(repeaters, nameof(repeaters));
        NodeId = nodeId;
        RouteSpeed = routeSpeed;
    }

    /// <summary>The node that gets the route.</summary>
    public ushort NodeId { get; }

    /// <summary>The repeaters (without the zero padding).</summary>
    public IReadOnlyList<byte> Repeaters => [.. _repeaters.Where(r => r != 0)];

    /// <summary>The data rate.</summary>
    public ZWaveDataRate RouteSpeed { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.AssignPrioritySucReturnRoute;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(NodeId, context.NodeIdType).Bytes(_repeaters).Byte((byte)RouteSpeed).Byte(CallbackId);
}

// ── Priority routes (0x92, 0x93) ───────────────────────────────────────────────

/// <summary>
/// Sets the route the controller tries first for a node: <c>node, repeater ×4, speed</c>; or clears it: <c>node</c>.
/// </summary>
/// <remarks>Ported from zwave-js <c>SetPriorityRouteRequest</c>.</remarks>
public sealed class SetPriorityRouteRequest : SerialApiRequest<SetPriorityRouteResponse>
{
    private readonly byte[]? _repeaters;

    /// <summary>Creates a request that clears the priority route.</summary>
    /// <param name="destinationNodeId">The node.</param>
    public SetPriorityRouteRequest(ushort destinationNodeId) => DestinationNodeId = destinationNodeId;

    /// <summary>Creates a request that sets the priority route.</summary>
    /// <param name="destinationNodeId">The node.</param>
    /// <param name="repeaters">Up to four repeaters (classic node IDs); empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    public SetPriorityRouteRequest(ushort destinationNodeId, IEnumerable<ushort> repeaters, ZWaveDataRate routeSpeed)
    {
        DestinationNodeId = destinationNodeId;
        _repeaters = Routes.ValidateRepeaters(repeaters, nameof(repeaters));
        RouteSpeed = routeSpeed;
    }

    /// <summary>The node.</summary>
    public ushort DestinationNodeId { get; }

    /// <summary>The repeaters (without the zero padding), or null when the request clears the route.</summary>
    public IReadOnlyList<byte>? Repeaters => _repeaters is null ? null : [.. _repeaters.Where(r => r != 0)];

    /// <summary>The data rate, or null when the request clears the route.</summary>
    public ZWaveDataRate? RouteSpeed { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetPriorityRoute;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.NodeId(DestinationNodeId, context.NodeIdType);
        if (_repeaters is not null) writer.Bytes(_repeaters).Byte((byte)RouteSpeed!.Value);
    }

    /// <inheritdoc/>
    /// <remarks>The response starts with the node ID, which the Host API specification does not mention.</remarks>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var nodeId = reader.ReadNodeId(context.NodeIdType);
        return new SetPriorityRouteResponse(message, nodeId, reader.ReadByte() != 0);
    }
}

/// <summary>Whether the priority route was set.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="NodeId">The node, echoed by the controller.</param>
/// <param name="Success">Set.</param>
public sealed record SetPriorityRouteResponse(SerialMessage Raw, ushort NodeId, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}

/// <summary>Asks which route the controller tries first for a node: <c>node</c>.</summary>
/// <remarks>Ported from zwave-js <c>GetPriorityRouteRequest</c>.</remarks>
/// <param name="destinationNodeId">The node.</param>
public sealed class GetPriorityRouteRequest(ushort destinationNodeId) : SerialApiRequest<GetPriorityRouteResponse>
{
    /// <summary>The node.</summary>
    public ushort DestinationNodeId => destinationNodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetPriorityRoute;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.NodeId(destinationNodeId, context.NodeIdType);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => GetPriorityRouteResponse.Parse(message, context);
}

/// <summary>The route the controller tries first: <c>node, kind[, repeater ×4, speed]</c>.</summary>
/// <remarks>Ported from zwave-js <c>GetPriorityRouteResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="DestinationNodeId">The node.</param>
/// <param name="RouteKind">Which route it is; <see cref="Core.RouteKind.None"/> when there is none.</param>
/// <param name="Repeaters">The repeaters (empty for a direct route), or null when there is no route.</param>
/// <param name="RouteSpeed">The data rate, or null when there is no route.</param>
public sealed record GetPriorityRouteResponse(SerialMessage Raw, ushort DestinationNodeId, RouteKind RouteKind, IReadOnlyList<byte>? Repeaters,
    ZWaveDataRate? RouteSpeed) : ISerialApiMessage
{
    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static GetPriorityRouteResponse Parse(SerialMessage message, SerialApiContext context)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var reader = new PayloadReader(message.Payload.Span);
        var nodeId = reader.ReadNodeId(context.NodeIdType);
        var kind = (RouteKind)reader.ReadByte();
        if (kind == RouteKind.None) return new GetPriorityRouteResponse(message, nodeId, kind, null, null);
        IReadOnlyList<byte> repeaters = [.. reader.ReadBytes(Routes.MaxRepeaters).ToArray().Where(r => r != 0)];
        return new GetPriorityRouteResponse(message, nodeId, kind, repeaters, (ZWaveDataRate)reader.ReadByte());
    }
}
