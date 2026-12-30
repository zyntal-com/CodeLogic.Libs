using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Misc;

// Ported from zwave-js serial/src/serialapi/misc/GetBackgroundRSSIMessages.ts, misc/SetRFReceiveModeMessages.ts and
// transport/SendTestFrameMessages.ts.

/// <summary>Asks for the most recent background RSSI per channel (function 0x3B).</summary>
/// <remarks>Ported from zwave-js <c>GetBackgroundRSSIRequest</c>.</remarks>
public sealed class GetBackgroundRssiRequest : SerialApiRequest<GetBackgroundRssiResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetBackgroundRssi;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => GetBackgroundRssiResponse.Parse(message);
}

/// <summary>
/// Background RSSI per channel in dBm (signed). 125–127 are <see cref="RssiError"/> values (no signal, saturated, not
/// available). Channels 2 and 3 only exist on controllers with more channels (Long Range).
/// </summary>
/// <remarks>Ported from zwave-js <c>GetBackgroundRSSIResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="RssiChannel0">Channel 0.</param>
/// <param name="RssiChannel1">Channel 1.</param>
/// <param name="RssiChannel2">Channel 2, when reported.</param>
/// <param name="RssiChannel3">Channel 3, when reported.</param>
public sealed record GetBackgroundRssiResponse(SerialMessage Raw, sbyte RssiChannel0, sbyte RssiChannel1, sbyte? RssiChannel2, sbyte? RssiChannel3)
    : ISerialApiMessage
{
    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it has fewer than two channels.</summary>
    public static GetBackgroundRssiResponse Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var r = new PayloadReader(message.Payload.Span);
        var c0 = r.ReadSByte();
        var c1 = r.ReadSByte();
        var c2 = r.HasMore ? r.ReadSByte() : (sbyte?)null;
        var c3 = r.HasMore ? r.ReadSByte() : (sbyte?)null;
        return new GetBackgroundRssiResponse(message, c0, c1, c2, c3);
    }

    /// <summary>Whether an RSSI value is one of the <see cref="RssiError"/> markers instead of a measurement.</summary>
    public static bool IsRssiError(sbyte rssi) => rssi >= (sbyte)RssiError.NoSignalDetected;
}

/// <summary>Turns the radio receiver on or off (function 0x10).</summary>
/// <remarks>Ported from zwave-js <c>SetRFReceiveModeRequest</c>.</remarks>
/// <param name="enabled">Whether the controller should receive.</param>
public sealed class SetRFReceiveModeRequest(bool enabled) : SerialApiRequest<SetRFReceiveModeResponse>
{
    /// <summary>Whether the controller should receive.</summary>
    public bool Enabled => enabled;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetRFReceiveMode;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte(enabled ? (byte)0x01 : (byte)0x00);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new SetRFReceiveModeResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the receive mode was changed.</summary>
/// <remarks>Ported from zwave-js <c>SetRFReceiveModeResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether it worked.</param>
public sealed record SetRFReceiveModeResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}

/// <summary>Sends a NOP Power test frame to a node at a given power level (function 0xBE): <c>node, powerlevel, callback</c>.</summary>
/// <remarks>
/// Ported from zwave-js <c>SendTestFrameRequest</c>. The response is a "was sent" flag; zwave-js does not treat it as a
/// success indicator, here a "not sent" response ends the command at once instead of waiting for a callback.
/// </remarks>
/// <param name="testNodeId">The node to test.</param>
/// <param name="powerlevel">The power level to transmit with.</param>
public sealed class SendTestFrameRequest(ushort testNodeId, Powerlevel powerlevel) : SerialApiRequest<SendTestFrameTransmitReport>
{
    /// <summary>The node to test.</summary>
    public ushort TestNodeId => testNodeId;

    /// <summary>The power level.</summary>
    public Powerlevel Powerlevel => powerlevel;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SendTestFrame;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.NodeId(testNodeId, context.NodeIdType).Byte((byte)powerlevel).Byte(CallbackId);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new Api.NetworkMgmt.WasSentResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => SendTestFrameTransmitReport.Parse(message);
}

/// <summary>Outcome of a test frame: <c>callback, transmit status</c>.</summary>
/// <remarks>Ported from zwave-js <c>SendTestFrameTransmitReport</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="TransmitStatus">The transmit status.</param>
public sealed record SendTestFrameTransmitReport(SerialMessage Raw, byte CallbackId, TransmitStatus TransmitStatus) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => TransmitStatus == TransmitStatus.Ok;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static SendTestFrameTransmitReport Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var r = new PayloadReader(message.Payload.Span);
        return new SendTestFrameTransmitReport(message, r.ReadByte(), (TransmitStatus)r.ReadByte());
    }
}

/// <summary>Starts the hardware watchdog of a 700/800-series controller. No ACK, no response.</summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialapi/misc/WatchdogMessages.ts</c>.</remarks>
public sealed class StartWatchdogRequest : SerialApiRequest
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.StartWatchdog;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsAck => false;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }
}

/// <summary>Stops the hardware watchdog. No ACK, no response.</summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialapi/misc/WatchdogMessages.ts</c>.</remarks>
public sealed class StopWatchdogRequest : SerialApiRequest
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.StopWatchdog;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsAck => false;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }
}

/// <summary>Shuts the Z-Wave API down, so the power can be removed safely.</summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialapi/application/ShutdownMessages.ts</c>.</remarks>
public sealed class ShutdownRequest : SerialApiRequest<ShutdownResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.Shutdown;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ShutdownResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the Z-Wave API was shut down.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether it worked.</param>
public sealed record ShutdownResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}
