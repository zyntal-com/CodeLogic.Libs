using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

// Ported from zwave-js serial/src/serialapi/capability/SerialAPISetupMessages.ts (the basic sub-commands; power,
// region info and LR TX power come with the special tier).

/// <summary>Sub-commands of <c>SerialApiSetup</c> (function 0x0B).</summary>
public enum SerialApiSetupCommand : byte
{
    /// <summary>The controller's answer to an unsupported sub-command.</summary>
    Unsupported = 0x00,
    /// <summary>Which sub-commands are supported.</summary>
    GetSupportedCommands = 0x01,
    /// <summary>Turn TX status reports in SendData callbacks on or off.</summary>
    SetTxStatusReport = 0x02,
    /// <summary>Set the Long Range maximum TX power.</summary>
    SetLongRangeMaximumTxPower = 0x03,
    /// <summary>Set the TX power.</summary>
    SetPowerlevel = 0x04,
    /// <summary>Get the Long Range maximum TX power.</summary>
    GetLongRangeMaximumTxPower = 0x05,
    /// <summary>Get the TX power.</summary>
    GetPowerlevel = 0x08,
    /// <summary>Largest payload for classic Z-Wave.</summary>
    GetMaximumPayloadSize = 0x10,
    /// <summary>Largest payload for Long Range.</summary>
    GetLongRangeMaximumPayloadSize = 0x11,
    /// <summary>Set the TX power (16-bit values).</summary>
    SetPowerlevel16Bit = 0x12,
    /// <summary>Get the TX power (16-bit values).</summary>
    GetPowerlevel16Bit = 0x13,
    /// <summary>Supported RF regions.</summary>
    GetSupportedRegions = 0x15,
    /// <summary>Details of an RF region.</summary>
    GetRegionInfo = 0x16,
    /// <summary>Current RF region.</summary>
    GetRFRegion = 0x20,
    /// <summary>Set the RF region.</summary>
    SetRFRegion = 0x40,
    /// <summary>Use 8- or 16-bit node IDs in frames.</summary>
    SetNodeIdType = 0x80,
}

/// <summary>RF region.</summary>
public enum RFRegion : byte
{
    /// <summary>Europe.</summary>
    Europe = 0x00,
    /// <summary>USA.</summary>
    Usa = 0x01,
    /// <summary>Australia / New Zealand.</summary>
    AustraliaNewZealand = 0x02,
    /// <summary>Hong Kong.</summary>
    HongKong = 0x03,
    /// <summary>India.</summary>
    India = 0x05,
    /// <summary>Israel.</summary>
    Israel = 0x06,
    /// <summary>Russia.</summary>
    Russia = 0x07,
    /// <summary>China.</summary>
    China = 0x08,
    /// <summary>USA with Long Range.</summary>
    UsaLongRange = 0x09,
    /// <summary>Europe with Long Range.</summary>
    EuropeLongRange = 0x0B,
    /// <summary>Japan.</summary>
    Japan = 0x20,
    /// <summary>Korea.</summary>
    Korea = 0x21,
    /// <summary>Unknown.</summary>
    Unknown = 0xFE,
    /// <summary>Default (Europe).</summary>
    DefaultEu = 0xFF,
}

/// <summary>Base of the SerialApiSetup sub-commands: the payload starts with the sub-command.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public abstract class SerialApiSetupRequest<TResponse> : SerialApiRequest<TResponse> where TResponse : class, ISerialApiMessage
{
    /// <summary>The sub-command.</summary>
    public abstract SerialApiSetupCommand Command { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SerialApiSetup;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected sealed override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.Byte((byte)Command);
        WriteArguments(writer, context);
    }

    /// <summary>Writes the bytes after the sub-command.</summary>
    protected virtual void WriteArguments(PayloadWriter writer, SerialApiContext context) { }

    /// <summary>
    /// Matches a response with the same sub-command, and also the controller's "unsupported" answer (sub-command 0).
    /// zwave-js only matches the same sub-command and lets the unsupported answer time out; accepting it reports the
    /// failure at once.
    /// </summary>
    public override bool IsExpectedResponse(SerialMessage message) =>
        base.IsExpectedResponse(message) && message.Payload.Length > 0 &&
        (message.Payload.Span[0] == (byte)Command || message.Payload.Span[0] == (byte)SerialApiSetupCommand.Unsupported);

    /// <inheritdoc/>
    public sealed override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context)
    {
        var payload = message.Payload.Span;
        if (payload[0] == (byte)SerialApiSetupCommand.Unsupported) return new SerialApiSetupUnsupportedResponse(message, Command);
        return Parse(message, payload[1..], context);
    }

    /// <summary>Parses the bytes after the sub-command.</summary>
    protected abstract TResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context);
}

/// <summary>The controller does not support the sub-command. Reported as a failed response.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Command">The sub-command that was sent.</param>
public sealed record SerialApiSetupUnsupportedResponse(SerialMessage Raw, SerialApiSetupCommand Command) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => false;
}

/// <summary>A SerialApiSetup response that is just a success byte.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether the setting was applied.</param>
public sealed record SerialApiSetupSuccessResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}

/// <summary>Asks which SerialApiSetup sub-commands the controller supports.</summary>
public sealed class SerialApiSetupGetSupportedCommandsRequest : SerialApiSetupRequest<SerialApiSetupGetSupportedCommandsResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetSupportedCommands;

    /// <inheritdoc/>
    protected override SerialApiSetupGetSupportedCommandsResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        if (data.Length < 1) throw new PayloadTooShortException(2, message.Payload.Length);
        HashSet<SerialApiSetupCommand> commands = [];
        if (data.Length > 1)
        {
            // Extended bitmask. Bit 0 should be GetSupportedCommands, but SDK < 7.19.1 shifts the mask by one bit.
            var start = context.SdkAtLeast(new Version(7, 19, 1)) ? 1 : 0;
            foreach (var c in BitMask.Parse(data[1..], start)) commands.Add((SerialApiSetupCommand)c);
        }
        else
        {
            // Single byte with power-of-two command values.
            foreach (var c in (ReadOnlySpan<SerialApiSetupCommand>)[
                SerialApiSetupCommand.GetSupportedCommands, SerialApiSetupCommand.SetTxStatusReport, SerialApiSetupCommand.SetPowerlevel,
                SerialApiSetupCommand.GetPowerlevel, SerialApiSetupCommand.GetMaximumPayloadSize, SerialApiSetupCommand.GetRFRegion,
                SerialApiSetupCommand.SetRFRegion, SerialApiSetupCommand.SetNodeIdType])
            {
                if ((data[0] & (byte)c) != 0) commands.Add(c);
            }
        }
        // We just got an answer to it, so it is supported even when the mask says otherwise.
        commands.Add(SerialApiSetupCommand.GetSupportedCommands);
        return new SerialApiSetupGetSupportedCommandsResponse(message, commands);
    }
}

/// <summary>Supported SerialApiSetup sub-commands.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="SupportedCommands">The sub-commands.</param>
public sealed record SerialApiSetupGetSupportedCommandsResponse(SerialMessage Raw, IReadOnlySet<SerialApiSetupCommand> SupportedCommands) : ISerialApiMessage;

/// <summary>Asks for the RF region.</summary>
public sealed class SerialApiSetupGetRFRegionRequest : SerialApiSetupRequest<SerialApiSetupGetRFRegionResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetRFRegion;

    /// <inheritdoc/>
    protected override SerialApiSetupGetRFRegionResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, (RFRegion)new PayloadReader(data).ReadByte());
}

/// <summary>The RF region.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Region">The region.</param>
public sealed record SerialApiSetupGetRFRegionResponse(SerialMessage Raw, RFRegion Region) : ISerialApiMessage;

/// <summary>Asks for the largest classic (or Long Range) payload.</summary>
/// <param name="longRange">Ask for the Long Range limit.</param>
public sealed class SerialApiSetupGetMaximumPayloadSizeRequest(bool longRange = false) : SerialApiSetupRequest<SerialApiSetupGetMaximumPayloadSizeResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command =>
        longRange ? SerialApiSetupCommand.GetLongRangeMaximumPayloadSize : SerialApiSetupCommand.GetMaximumPayloadSize;

    /// <inheritdoc/>
    protected override SerialApiSetupGetMaximumPayloadSizeResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte());
}

/// <summary>The largest payload in bytes.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="MaxPayloadSize">Bytes.</param>
public sealed record SerialApiSetupGetMaximumPayloadSizeResponse(SerialMessage Raw, byte MaxPayloadSize) : ISerialApiMessage;

/// <summary>Turns TX status reports in SendData callbacks on or off. Changes a controller setting.</summary>
/// <param name="enabled">On or off.</param>
public sealed class SerialApiSetupSetTxStatusReportRequest(bool enabled) : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetTxStatusReport;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) => writer.Byte(enabled ? (byte)0xFF : (byte)0x00);

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}

/// <summary>Switches node IDs in frames to 8 or 16 bits. Changes a controller setting (reset by every restart).</summary>
/// <param name="type">The width.</param>
public sealed class SerialApiSetupSetNodeIdTypeRequest(NodeIdType type) : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <summary>The requested width.</summary>
    public NodeIdType Type => type;

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetNodeIdType;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) => writer.Byte((byte)type);

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}
