using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;

// Ported from zwave-js serial/src/serialapi/nvm/FirmwareUpdateNVMMessages.ts. 500-series controllers keep a new
// firmware image in a region of the external NVM; the bootloader installs it after a restart when the NEWIMAGE
// marker is set. Every request and response starts with the sub-command.

/// <summary>Sub-commands of <c>FirmwareUpdateNVM</c>.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVMCommand</c>.</remarks>
public enum FirmwareUpdateNvmCommand : byte
{
    /// <summary>Initialize; the response says whether OTW updates are supported.</summary>
    Init = 0x00,
    /// <summary>Set the NEWIMAGE marker.</summary>
    SetNewImage = 0x01,
    /// <summary>Read the NEWIMAGE marker.</summary>
    GetNewImage = 0x02,
    /// <summary>Compute the CRC-16 of a block in the update region.</summary>
    UpdateCrc16 = 0x03,
    /// <summary>Check the CRC-16 of the image in the update region.</summary>
    IsValidCrc16 = 0x04,
    /// <summary>Write into the update region.</summary>
    Write = 0x05,
}

/// <summary>Base of the <c>FirmwareUpdateNVM</c> requests: <c>command, arguments</c>; the response echoes the command.</summary>
/// <typeparam name="TResponse">The typed response.</typeparam>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVMRequest</c> and <c>testResponseForFirmwareUpdateNVMRequest</c>.</remarks>
public abstract class FirmwareUpdateNvmRequest<TResponse> : SerialApiRequest<TResponse> where TResponse : class, ISerialApiMessage
{
    /// <summary>The sub-command.</summary>
    public abstract FirmwareUpdateNvmCommand Command { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.FirmwareUpdateNvm;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected sealed override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.Byte((byte)Command);
        WriteArguments(writer);
    }

    /// <summary>Writes the arguments after the sub-command.</summary>
    protected virtual void WriteArguments(PayloadWriter writer) { }

    /// <summary>A response only matches when it carries the same sub-command.</summary>
    public override bool IsExpectedResponse(SerialMessage message) =>
        base.IsExpectedResponse(message) && message.Payload.Length > 0 && message.Payload.Span[0] == (byte)Command;

    /// <inheritdoc/>
    public sealed override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        reader.ReadByte();
        return Parse(message, ref reader);
    }

    /// <summary>Parses the response after the sub-command byte.</summary>
    protected abstract TResponse Parse(SerialMessage message, ref PayloadReader reader);

    /// <inheritdoc/>
    public override string ToString() => $"{Function} {Command}";
}

/// <summary>Initializes the firmware update functionality. No arguments.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_InitRequest</c>.</remarks>
public sealed class FirmwareUpdateNvmInitRequest : FirmwareUpdateNvmRequest<FirmwareUpdateNvmInitResponse>
{
    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.Init;

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmInitResponse Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadByte() != 0);
}

/// <summary>Whether the controller's firmware can be updated this way.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_InitResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Supported">Whether OTW updates are supported.</param>
public sealed record FirmwareUpdateNvmInitResponse(SerialMessage Raw, bool Supported) : ISerialApiMessage;

/// <summary>Sets the NEWIMAGE marker, which tells the bootloader that a new image is present: <c>value</c>.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_SetNewImageRequest</c>.</remarks>
/// <param name="newImage">The marker value.</param>
public sealed class FirmwareUpdateNvmSetNewImageRequest(bool newImage) : FirmwareUpdateNvmRequest<FirmwareUpdateNvmSetNewImageResponse>
{
    /// <summary>The marker value.</summary>
    public bool NewImage => newImage;

    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.SetNewImage;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.Byte(newImage ? (byte)1 : (byte)0);

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmSetNewImageResponse Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadByte() != 0);
}

/// <summary>Whether the marker changed.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_SetNewImageResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Changed">Whether the marker changed.</param>
public sealed record FirmwareUpdateNvmSetNewImageResponse(SerialMessage Raw, bool Changed) : ISerialApiMessage;

/// <summary>Reads the NEWIMAGE marker. No arguments.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_GetNewImageRequest</c>.</remarks>
public sealed class FirmwareUpdateNvmGetNewImageRequest : FirmwareUpdateNvmRequest<FirmwareUpdateNvmGetNewImageResponse>
{
    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.GetNewImage;

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmGetNewImageResponse Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadByte() != 0);
}

/// <summary>The NEWIMAGE marker.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_GetNewImageResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="NewImage">The marker value.</param>
public sealed record FirmwareUpdateNvmGetNewImageResponse(SerialMessage Raw, bool NewImage) : ISerialApiMessage;

/// <summary>Computes the CRC-16 of a block in the update region: <c>offset (24 bit), block length (16 bit), seed (16 bit)</c>.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_UpdateCRC16Request</c>.</remarks>
public sealed class FirmwareUpdateNvmUpdateCrc16Request : FirmwareUpdateNvmRequest<FirmwareUpdateNvmUpdateCrc16Response>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits.</summary>
    /// <param name="offset">Start of the block.</param>
    /// <param name="blockLength">Length of the block.</param>
    /// <param name="crcSeed">CRC seed (the previous block's CRC, or the initial value).</param>
    public FirmwareUpdateNvmUpdateCrc16Request(uint offset, ushort blockLength, ushort crcSeed)
    {
        Offset = offset <= 0xFF_FFFF ? offset : throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be a 24-bit number.");
        BlockLength = blockLength;
        CrcSeed = crcSeed;
    }

    /// <summary>Start of the block.</summary>
    public uint Offset { get; }

    /// <summary>Length of the block.</summary>
    public ushort BlockLength { get; }

    /// <summary>CRC seed.</summary>
    public ushort CrcSeed { get; }

    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.UpdateCrc16;

    /// <summary>Computing the CRC of a few hundred KB takes a while on slow sticks: 30 s.</summary>
    public override TimeSpan? ResponseTimeout => TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.UInt24(Offset).UInt16(BlockLength).UInt16(CrcSeed);

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmUpdateCrc16Response Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadUInt16());
}

/// <summary>The CRC-16 of the block.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_UpdateCRC16Response</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Crc16">The CRC.</param>
public sealed record FirmwareUpdateNvmUpdateCrc16Response(SerialMessage Raw, ushort Crc16) : ISerialApiMessage;

/// <summary>Checks the CRC-16 of the image in the update region. No arguments.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_IsValidCRC16Request</c>.</remarks>
public sealed class FirmwareUpdateNvmIsValidCrc16Request : FirmwareUpdateNvmRequest<FirmwareUpdateNvmIsValidCrc16Response>
{
    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.IsValidCrc16;

    /// <summary>Computing the CRC of a few hundred KB takes a while on slow sticks: 30 s.</summary>
    public override TimeSpan? ResponseTimeout => TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmIsValidCrc16Response Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadByte() != 0);
}

/// <summary>Whether the image is valid. Two more bytes hold the computed CRC; zwave-js ignores them, and so do we.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_IsValidCRC16Response</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="IsValid">Whether the CRC is valid.</param>
public sealed record FirmwareUpdateNvmIsValidCrc16Response(SerialMessage Raw, bool IsValid) : ISerialApiMessage;

/// <summary>Writes into the update region: <c>offset (24 bit), length (16 bit), data</c>.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_WriteRequest</c>.</remarks>
public sealed class FirmwareUpdateNvmWriteRequest : FirmwareUpdateNvmRequest<FirmwareUpdateNvmWriteResponse>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits or a buffer longer than 65535 bytes.</summary>
    /// <param name="offset">Offset in the update region.</param>
    /// <param name="buffer">The data.</param>
    public FirmwareUpdateNvmWriteRequest(uint offset, ReadOnlyMemory<byte> buffer)
    {
        Offset = offset <= 0xFF_FFFF ? offset : throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be a 24-bit number.");
        Buffer = buffer.Length <= 0xFFFF ? buffer : throw new ArgumentOutOfRangeException(nameof(buffer), "The buffer must be at most 65535 bytes long.");
    }

    /// <summary>Offset in the update region.</summary>
    public uint Offset { get; }

    /// <summary>The data.</summary>
    public ReadOnlyMemory<byte> Buffer { get; }

    /// <inheritdoc/>
    public override FirmwareUpdateNvmCommand Command => FirmwareUpdateNvmCommand.Write;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.UInt24(Offset).UInt16((ushort)Buffer.Length).Bytes(Buffer.Span);

    /// <inheritdoc/>
    protected override FirmwareUpdateNvmWriteResponse Parse(SerialMessage message, ref PayloadReader reader) => new(message, reader.ReadByte() != 0);
}

/// <summary>Whether existing data was overwritten.</summary>
/// <remarks>Ported from zwave-js <c>FirmwareUpdateNVM_WriteResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Overwritten">Whether existing data was overwritten.</param>
public sealed record FirmwareUpdateNvmWriteResponse(SerialMessage Raw, bool Overwritten) : ISerialApiMessage;
