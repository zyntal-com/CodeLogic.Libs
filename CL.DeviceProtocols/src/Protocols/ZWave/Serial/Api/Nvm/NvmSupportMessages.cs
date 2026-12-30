using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;

// The controller command the NVM backup/restore and the 500-series OTW update need around their NVM access.

/// <summary>Turns the radio on or off: <c>enabled</c>; the response byte is non-zero on success.</summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialapi/misc/SetRFReceiveModeMessages.ts</c>.</remarks>
/// <param name="enabled">Radio on or off.</param>
internal sealed class NvmSetRfReceiveModeRequest(bool enabled) : SerialApiRequest<NvmSetRfReceiveModeResponse>
{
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
        new NvmSetRfReceiveModeResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the radio mode was changed.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether it worked.</param>
internal sealed record NvmSetRfReceiveModeResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}
