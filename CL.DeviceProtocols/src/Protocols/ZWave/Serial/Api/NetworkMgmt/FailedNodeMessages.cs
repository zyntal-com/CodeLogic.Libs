using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;

// Ported from zwave-js serial/src/serialapi/network-mgmt/RemoveFailedNodeMessages.ts and ReplaceFailedNodeRequest.ts.
// IsFailedNode is in NodeQueryMessages.cs.

/// <summary>Why <c>RemoveFailedNode</c> did not start (response flags). <see cref="Ok"/> means it started.</summary>
/// <remarks>Ported from zwave-js <c>RemoveFailedNodeStartFlags</c>.</remarks>
[Flags]
public enum RemoveFailedNodeStartFlags : byte
{
    /// <summary>Started.</summary>
    Ok = 0,
    /// <summary>The controller is not the primary controller.</summary>
    NotPrimaryController = 1 << 1,
    /// <summary>No callback function was given.</summary>
    NoCallbackFunction = 1 << 2,
    /// <summary>The node is not in the controller's failed node list.</summary>
    NodeNotFound = 1 << 3,
    /// <summary>The remove process is busy.</summary>
    RemoveProcessBusy = 1 << 4,
    /// <summary>The remove process could not be started.</summary>
    RemoveFailed = 1 << 5,
}

/// <summary>Outcome of <c>RemoveFailedNode</c> (callback status).</summary>
/// <remarks>Ported from zwave-js <c>RemoveFailedNodeStatus</c>.</remarks>
public enum RemoveFailedNodeStatus : byte
{
    /// <summary>The node answered: it works and was taken off the failed list instead.</summary>
    NodeOk = 0,
    /// <summary>The failed node was removed.</summary>
    NodeRemoved = 1,
    /// <summary>The failed node was not removed.</summary>
    NodeNotRemoved = 2,
}

/// <summary>Removes a node the controller considers failed: <c>node, callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>RemoveFailedNodeRequest</c>.</remarks>
/// <param name="failedNodeId">The failed node.</param>
public sealed class RemoveFailedNodeRequest(ushort failedNodeId) : SerialApiRequest<RemoveFailedNodeStatusReport>
{
    /// <summary>The failed node.</summary>
    public ushort FailedNodeId => failedNodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.RemoveFailedNode;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(failedNodeId, context.NodeIdType).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new RemoveFailedNodeResponse(message, (RemoveFailedNodeStartFlags)new PayloadReader(message.Payload.Span).ReadByte());

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => RemoveFailedNodeStatusReport.Parse(message);
}

/// <summary>Whether <c>RemoveFailedNode</c> started.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="StartFlags">Why it did not start, or <see cref="RemoveFailedNodeStartFlags.Ok"/>.</param>
public sealed record RemoveFailedNodeResponse(SerialMessage Raw, RemoveFailedNodeStartFlags StartFlags) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => StartFlags == RemoveFailedNodeStartFlags.Ok;
}

/// <summary>Outcome of <c>RemoveFailedNode</c>: <c>callback, status</c>.</summary>
/// <remarks>Ported from zwave-js <c>RemoveFailedNodeRequestStatusReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The outcome.</param>
public sealed record RemoveFailedNodeStatusReport(SerialMessage Raw, byte CallbackId, RemoveFailedNodeStatus Status) : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>Only <see cref="RemoveFailedNodeStatus.NodeRemoved"/> is success.</summary>
    public bool IsOk => Status == RemoveFailedNodeStatus.NodeRemoved;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static RemoveFailedNodeStatusReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        return new RemoveFailedNodeStatusReport(message, reader.ReadByte(), (RemoveFailedNodeStatus)reader.ReadByte());
    }
}

/// <summary>Why <c>ReplaceFailedNode</c> did not start (response flags). <see cref="Ok"/> means it started.</summary>
/// <remarks>Ported from zwave-js <c>ReplaceFailedNodeStartFlags</c>.</remarks>
[Flags]
public enum ReplaceFailedNodeStartFlags : byte
{
    /// <summary>Started.</summary>
    Ok = 0,
    /// <summary>The controller is not the primary controller.</summary>
    NotPrimaryController = 1 << 1,
    /// <summary>No callback function was given.</summary>
    NoCallbackFunction = 1 << 2,
    /// <summary>The node is not in the controller's failed node list.</summary>
    NodeNotFound = 1 << 3,
    /// <summary>The replace process is busy.</summary>
    ReplaceProcessBusy = 1 << 4,
    /// <summary>The replace process could not be started.</summary>
    ReplaceFailed = 1 << 5,
}

/// <summary>Progress of <c>ReplaceFailedNode</c> (callback status).</summary>
/// <remarks>Ported from zwave-js <c>ReplaceFailedNodeStatus</c>.</remarks>
public enum ReplaceFailedNodeStatus : byte
{
    /// <summary>The node answered: it works and cannot be replaced.</summary>
    NodeOk = 0,
    /// <summary>The controller is ready to include the new node under the failed node's ID.</summary>
    FailedNodeReplace = 3,
    /// <summary>The failed node was replaced.</summary>
    FailedNodeReplaceDone = 4,
    /// <summary>The failed node was not replaced.</summary>
    FailedNodeReplaceFailed = 5,
}

/// <summary>
/// Replaces a failed node with a new one under the same node ID: <c>node, callback</c>. Only the response is awaited;
/// the status reports arrive unsolicited (<see cref="ReplaceFailedNodeStatusReport"/>), with this request's callback ID.
/// </summary>
/// <remarks>Ported from zwave-js <c>ReplaceFailedNodeRequest</c>.</remarks>
/// <param name="failedNodeId">The failed node.</param>
public sealed class ReplaceFailedNodeRequest(ushort failedNodeId) : SerialApiRequest<ReplaceFailedNodeResponse>
{
    /// <summary>The failed node.</summary>
    public ushort FailedNodeId => failedNodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ReplaceFailedNode;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool NeedsCallbackId => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(failedNodeId, context.NodeIdType).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ReplaceFailedNodeResponse(message, (ReplaceFailedNodeStartFlags)new PayloadReader(message.Payload.Span).ReadByte());
}

/// <summary>Whether <c>ReplaceFailedNode</c> started.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="StartFlags">Why it did not start, or <see cref="ReplaceFailedNodeStartFlags.Ok"/>.</param>
public sealed record ReplaceFailedNodeResponse(SerialMessage Raw, ReplaceFailedNodeStartFlags StartFlags) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => StartFlags == ReplaceFailedNodeStartFlags.Ok;
}

/// <summary>Progress of <c>ReplaceFailedNode</c>: <c>callback, status</c>.</summary>
/// <remarks>Ported from zwave-js <c>ReplaceFailedNodeRequestStatusReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The progress.</param>
public sealed record ReplaceFailedNodeStatusReport(SerialMessage Raw, byte CallbackId, ReplaceFailedNodeStatus Status) : ISerialApiMessage, ISuccessIndicator
{
    /// <summary>Only <see cref="ReplaceFailedNodeStatus.FailedNodeReplaceDone"/> is success (as in zwave-js).</summary>
    public bool IsOk => Status == ReplaceFailedNodeStatus.FailedNodeReplaceDone;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static ReplaceFailedNodeStatusReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        return new ReplaceFailedNodeStatusReport(message, reader.ReadByte(), (ReplaceFailedNodeStatus)reader.ReadByte());
    }
}
