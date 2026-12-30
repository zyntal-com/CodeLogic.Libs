using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;

// Ported from zwave-js network-mgmt/GetNodeProtocolInfoMessages.ts, RequestNodeInfoMessages.ts, IsFailedNodeMessages.ts.

/// <summary>Asks the controller what it stored about a node (no radio traffic).</summary>
/// <param name="nodeId">The node.</param>
public sealed class GetNodeProtocolInfoRequest(ushort nodeId) : SerialApiRequest<GetNodeProtocolInfoResponse>
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetNodeProtocolInfo;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.NodeId(nodeId, context.NodeIdType);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context)
    {
        // The bits mean different things for Long Range nodes; we know which node we asked for.
        var (info, _) = NodeProtocolInfoAndDeviceClass.Parse(message.Payload.Span, NodeIds.IsLongRange(nodeId));
        return new GetNodeProtocolInfoResponse(message, nodeId, info.Protocol, info.DeviceClass);
    }
}

/// <summary>Protocol info and device class of a node, as the controller stored it.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="NodeId">The node asked for.</param>
/// <param name="Protocol">Protocol info.</param>
/// <param name="DeviceClass">Device class. Basic class 0 means the controller knows no such node.</param>
public sealed record GetNodeProtocolInfoResponse(SerialMessage Raw, ushort NodeId, NodeProtocolInfo Protocol, DeviceClass DeviceClass) : ISerialApiMessage;

/// <summary>
/// Asks a node for its node information frame (goes over the air). The response says whether the request was sent;
/// the answer arrives as <c>ApplicationUpdateRequest</c> NodeInfoReceived (or NodeInfoRequestFailed). No callback ID.
/// </summary>
/// <param name="nodeId">The node.</param>
public sealed class RequestNodeInfoRequest(ushort nodeId) : SerialApiRequest<ApplicationUpdateRequest>
{
    /// <summary>The node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.RequestNodeInfo;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.NodeQuery;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    public override bool NeedsCallbackId => false;

    private NodeIdType _nodeIdType = NodeIdType.Short;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        _nodeIdType = context.NodeIdType;
        writer.NodeId(nodeId, context.NodeIdType);
    }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new WasSentResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);

    /// <inheritdoc/>
    public override bool IsExpectedCallback(SerialMessage message)
    {
        if (message.Type != MessageType.Request || message.Function != FunctionType.ApplicationUpdateRequest) return false;
        var payload = message.Payload.Span;
        if (payload.Length == 0) return false;
        if (payload[0] == (byte)ApplicationUpdateType.NodeInfoRequestFailed) return true;
        if (payload[0] != (byte)ApplicationUpdateType.NodeInfoReceived) return false;
        // The node ID follows the update type, in the width this request was sent with.
        if (_nodeIdType == NodeIdType.Long) return payload.Length >= 3 && ((payload[1] << 8) | payload[2]) == nodeId;
        return payload.Length >= 2 && payload[1] == nodeId;
    }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => ApplicationUpdateRequest.Parse(message, context);
}

/// <summary>A response that only says whether the controller accepted the command.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="WasSent">Accepted.</param>
public sealed record WasSentResponse(SerialMessage Raw, bool WasSent) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => WasSent;
}

/// <summary>Asks whether the controller has marked a node as failed (no radio traffic).</summary>
/// <param name="nodeId">The node.</param>
public sealed class IsFailedNodeRequest(ushort nodeId) : SerialApiRequest<IsFailedNodeResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.IsFailedNode;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.NodeId(nodeId, context.NodeIdType);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new IsFailedNodeResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the node is marked failed.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="IsFailed">Marked failed.</param>
public sealed record IsFailedNodeResponse(SerialMessage Raw, bool IsFailed) : ISerialApiMessage;
