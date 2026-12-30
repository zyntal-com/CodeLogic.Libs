using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

// Ported from zwave-js misc/SoftResetRequest.ts, misc/SetSerialApiTimeoutsMessages.ts,
// capability/SetApplicationNodeInformationRequest.ts. These change controller state.

/// <summary>Restarts the Z-Wave chip. Only an ACK comes back; the controller then sends <c>SerialApiStarted</c> (500 series may not).</summary>
public sealed class SoftResetRequest : SerialApiRequest
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SoftReset;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.ControllerImmediate;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }
}

/// <summary>Sets the controller's RX ACK and byte timeouts; the response carries the old values.</summary>
/// <param name="ackTimeout">ACK timeout (10 ms steps).</param>
/// <param name="byteTimeout">Byte timeout (10 ms steps).</param>
public sealed class SetSerialApiTimeoutsRequest(TimeSpan ackTimeout, TimeSpan byteTimeout) : SerialApiRequest<SetSerialApiTimeoutsResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetSerialApiTimeouts;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.Byte((byte)Math.Round(ackTimeout.TotalMilliseconds / 10)).Byte((byte)Math.Round(byteTimeout.TotalMilliseconds / 10));

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        return new SetSerialApiTimeoutsResponse(message, TimeSpan.FromMilliseconds(reader.ReadByte() * 10), TimeSpan.FromMilliseconds(reader.ReadByte() * 10));
    }
}

/// <summary>The previous timeouts.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="OldAckTimeout">Previous ACK timeout.</param>
/// <param name="OldByteTimeout">Previous byte timeout.</param>
public sealed record SetSerialApiTimeoutsResponse(SerialMessage Raw, TimeSpan OldAckTimeout, TimeSpan OldByteTimeout) : ISerialApiMessage;

/// <summary>Sets the controller's own node information frame (what other nodes see). ACK only.</summary>
/// <param name="isListening">Advertise as listening.</param>
/// <param name="genericDeviceClass">Generic device class.</param>
/// <param name="specificDeviceClass">Specific device class.</param>
/// <param name="supportedCommandClasses">Supported CCs (at most 35 bytes encoded).</param>
public sealed class SetApplicationNodeInformationRequest(bool isListening, byte genericDeviceClass, byte specificDeviceClass,
    IReadOnlyList<CommandClasses> supportedCommandClasses) : SerialApiRequest
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetApplicationNodeInformation;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        var ccs = new CommandClassList(supportedCommandClasses, []).Encode();
        if (ccs.Length > 35) throw new ArgumentException("At most 35 bytes of command classes fit into the node information.");
        writer.Byte(isListening ? (byte)0x01 : (byte)0x00).Byte(genericDeviceClass).Byte(specificDeviceClass).Byte((byte)ccs.Length).Bytes(ccs);
    }
}
