using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;

// Ported from zwave-js serial/src/serialapi/network-mgmt/SetSUCNodeIDMessages.ts and capability/HardResetRequest.ts.
// GetSucNodeId is in Capability/ControllerInfoMessages.cs; SetLearnMode in InclusionMessages.cs.

/// <summary>Outcome of <c>SetSucNodeId</c> (callback status).</summary>
/// <remarks>Ported from zwave-js <c>SetSUCNodeIdStatus</c>.</remarks>
public enum SetSucNodeIdStatus : byte
{
    /// <summary>The node accepted the SUC role.</summary>
    Succeeded = 0x05,
    /// <summary>The node refused or did not answer.</summary>
    Failed = 0x06,
}

/// <summary>
/// Makes a controller the SUC (and optionally SIS), or takes the role away: <c>node, enable SUC, TX options, enable SIS,
/// callback</c>. When the node is the controller itself there is no callback, only the response, so the final answer is a
/// <see cref="SetSucNodeIdResponse"/> then and a <see cref="SetSucNodeIdStatusReport"/> otherwise.
/// </summary>
/// <remarks>Ported from zwave-js <c>SetSUCNodeIdRequest</c>.</remarks>
/// <param name="sucNodeId">The controller that gets or loses the role.</param>
/// <param name="ownNodeId">The host controller's own node ID (decides whether a callback comes).</param>
/// <param name="enableSuc">Give (true) or take (false) the SUC role.</param>
/// <param name="enableSis">Also the SIS role (node ID server).</param>
/// <param name="transmitOptions">Transmit options for the frame to another controller.</param>
public sealed class SetSucNodeIdRequest(ushort sucNodeId, ushort ownNodeId, bool enableSuc, bool enableSis,
    TransmitOptions transmitOptions = TransmitOptions.Default) : SerialApiRequest<SetSucNodeIdAnswer>
{
    /// <summary>The controller that gets or loses the role.</summary>
    public ushort SucNodeId => sucNodeId;

    /// <summary>Give or take the SUC role.</summary>
    public bool EnableSuc => enableSuc;

    /// <summary>Also the SIS role.</summary>
    public bool EnableSis => enableSis;

    /// <summary>Transmit options.</summary>
    public TransmitOptions TransmitOptions => transmitOptions;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetSucNodeId;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => sucNodeId != ownNodeId;

    /// <inheritdoc/>
    public override bool NeedsCallbackId => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(sucNodeId, context.NodeIdType).Byte(enableSuc ? (byte)0x01 : (byte)0x00).Byte((byte)transmitOptions)
            .Byte(enableSis ? (byte)0x01 : (byte)0x00).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new SetSucNodeIdResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => SetSucNodeIdStatusReport.Parse(message);
}

/// <summary>The final answer to <c>SetSucNodeId</c>: the response or the status report.</summary>
/// <param name="Raw">The frame.</param>
public abstract record SetSucNodeIdAnswer(SerialMessage Raw) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public abstract bool IsOk { get; }
}

/// <summary>Whether the controller executed <c>SetSucNodeId</c>.</summary>
/// <remarks>Ported from zwave-js <c>SetSUCNodeIdResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="WasExecuted">Executed.</param>
public sealed record SetSucNodeIdResponse(SerialMessage Raw, bool WasExecuted) : SetSucNodeIdAnswer(Raw)
{
    /// <inheritdoc/>
    public override bool IsOk => WasExecuted;
}

/// <summary>Outcome of <c>SetSucNodeId</c>: <c>callback, status</c>.</summary>
/// <remarks>Ported from zwave-js <c>SetSUCNodeIdRequestStatusReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="Status">The outcome.</param>
public sealed record SetSucNodeIdStatusReport(SerialMessage Raw, byte CallbackId, SetSucNodeIdStatus Status) : SetSucNodeIdAnswer(Raw)
{
    /// <inheritdoc/>
    public override bool IsOk => Status == SetSucNodeIdStatus.Succeeded;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static SetSucNodeIdStatusReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        return new SetSucNodeIdStatusReport(message, reader.ReadByte(), (SetSucNodeIdStatus)reader.ReadByte());
    }
}

/// <summary>
/// Resets the controller to factory defaults: <c>callback</c>. <b>Destroys the network</b>: new home ID, all nodes gone.
/// The callback confirms the reset.
/// </summary>
/// <remarks>Ported from zwave-js <c>HardResetRequest</c>.</remarks>
public sealed class HardResetRequest : SerialApiRequest<HardResetCallback>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.HardReset;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => HardResetCallback.Parse(message);
}

/// <summary>The controller finished the hard reset: <c>callback</c>.</summary>
/// <remarks>Ported from zwave-js <c>HardResetCallback</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
public sealed record HardResetCallback(SerialMessage Raw, byte CallbackId) : ISerialApiMessage
{
    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static HardResetCallback Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new HardResetCallback(message, new PayloadReader(message.Payload.Span).ReadByte());
    }
}
