using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;

// Ported from zwave-js serial/src/serialapi/nvm/GetNVMIdMessages.ts, ExtNVMReadLongBufferMessages.ts,
// ExtNVMReadLongByteMessages.ts, ExtNVMWriteLongBufferMessages.ts and ExtNVMWriteLongByteMessages.ts.
// These are the 500-series external NVM commands (24-bit offsets). They read and write the whole NVM address space,
// protocol area included.

/// <summary>Kind of external NVM chip.</summary>
/// <remarks>Ported from zwave-js <c>NVMType</c>.</remarks>
public enum NvmType : byte
{
    /// <summary>Flash.</summary>
    Flash = 0x80,
    /// <summary>Data flash.</summary>
    DataFlash = 0x81,
    /// <summary>EEPROM (probably; zwave-js is not sure either).</summary>
    Eeprom = 0xFF,
}

/// <summary>Size code of the external NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVMSize</c>.</remarks>
public enum NvmSize : byte
{
    /// <summary>16 KiB.</summary>
    Size16KB = 0x0E,
    /// <summary>32 KiB.</summary>
    Size32KB = 0x0F,
    /// <summary>64 KiB.</summary>
    Size64KB = 0x10,
    /// <summary>128 KiB.</summary>
    Size128KB = 0x11,
    /// <summary>256 KiB.</summary>
    Size256KB = 0x12,
    /// <summary>512 KiB.</summary>
    Size512KB = 0x13,
    /// <summary>1 MiB.</summary>
    Size1MB = 0x14,
    /// <summary>2 MiB.</summary>
    Size2MB = 0x15,
    /// <summary>4 MiB.</summary>
    Size4MB = 0x16,
    /// <summary>8 MiB.</summary>
    Size8MB = 0x17,
    /// <summary>16 MiB.</summary>
    Size16MB = 0x18,
    /// <summary>The controller could not determine the size.</summary>
    Unknown = 0xFF,
}

/// <summary>Helpers for <see cref="NvmSize"/>.</summary>
/// <remarks>Ported from zwave-js <c>nvmSizeToBufferSize</c>.</remarks>
public static class NvmSizes
{
    /// <summary>The size in bytes, or null for <see cref="NvmSize.Unknown"/> and unknown codes.</summary>
    public static int? ToByteCount(NvmSize size) =>
        size is >= NvmSize.Size16KB and <= NvmSize.Size16MB ? 16 * 1024 << (size - NvmSize.Size16KB) : null;
}

/// <summary>Asks for information about the external NVM (500 series). No payload.</summary>
/// <remarks>Ported from zwave-js <c>GetNVMIdRequest</c>.</remarks>
public sealed class GetNvmIdRequest : SerialApiRequest<GetNvmIdResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetNvmId;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => GetNvmIdResponse.Parse(message);
}

/// <summary>The external NVM: <c>(reserved), manufacturer, type, size</c>.</summary>
/// <remarks>Ported from zwave-js <c>GetNVMIdResponse</c>, which skips the first byte too.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="NvmManufacturerId">Manufacturer of the NVM chip.</param>
/// <param name="MemoryType">Kind of chip.</param>
/// <param name="MemorySize">Size code.</param>
public sealed record GetNvmIdResponse(SerialMessage Raw, byte NvmManufacturerId, NvmType MemoryType, NvmSize MemorySize) : ISerialApiMessage
{
    /// <summary>The size in bytes, or null when the controller does not know it.</summary>
    public int? ByteCount => NvmSizes.ToByteCount(MemorySize);

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is malformed.</summary>
    public static GetNvmIdResponse Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var reader = new PayloadReader(message.Payload.Span);
        reader.ReadByte();
        return new GetNvmIdResponse(message, reader.ReadByte(), (NvmType)reader.ReadByte(), (NvmSize)reader.ReadByte());
    }
}

/// <summary>Base of the 500-series external NVM commands: controller priority, response only.</summary>
/// <typeparam name="TResponse">The typed response.</typeparam>
public abstract class ExtNvmRequest<TResponse> : SerialApiRequest<TResponse> where TResponse : class, ISerialApiMessage
{
    /// <summary>Largest offset (24 bits).</summary>
    public const uint MaxOffset = 0xFF_FFFF;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <summary>Throws when <paramref name="offset"/> does not fit into 24 bits.</summary>
    protected static uint CheckOffset(uint offset) =>
        offset <= MaxOffset ? offset : throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be a 24-bit number.");
}

/// <summary>Reads a buffer from the external NVM: <c>offset (24 bit), length (16 bit)</c>.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMReadLongBufferRequest</c>.</remarks>
public sealed class ExtNvmReadLongBufferRequest : ExtNvmRequest<ExtNvmReadLongBufferResponse>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits or a length of 0.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="length">Bytes to read (1–65535). The controller may return fewer.</param>
    public ExtNvmReadLongBufferRequest(uint offset, ushort length)
    {
        Offset = CheckOffset(offset);
        Length = length > 0 ? length : throw new ArgumentOutOfRangeException(nameof(length), "The length must be between 1 and 65535.");
    }

    /// <summary>Start address.</summary>
    public uint Offset { get; }

    /// <summary>Bytes to read.</summary>
    public ushort Length { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ExtNvmReadLongBuffer;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.UInt24(Offset).UInt16(Length);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ExtNvmReadLongBufferResponse(message, message.Payload);
}

/// <summary>The bytes read: the whole payload.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMReadLongBufferResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Buffer">The data; may be shorter than requested, or empty when the length was too large.</param>
public sealed record ExtNvmReadLongBufferResponse(SerialMessage Raw, ReadOnlyMemory<byte> Buffer) : ISerialApiMessage;

/// <summary>Reads one byte from the external NVM: <c>offset (24 bit)</c>.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMReadLongByteRequest</c>.</remarks>
public sealed class ExtNvmReadLongByteRequest : ExtNvmRequest<ExtNvmReadLongByteResponse>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits.</summary>
    /// <param name="offset">Address.</param>
    public ExtNvmReadLongByteRequest(uint offset) => Offset = CheckOffset(offset);

    /// <summary>Address.</summary>
    public uint Offset { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ExtNvmReadLongByte;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.UInt24(Offset);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ExtNvmReadLongByteResponse(message, new PayloadReader(message.Payload.Span).ReadByte());
}

/// <summary>The byte read.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMReadLongByteResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Value">The byte.</param>
public sealed record ExtNvmReadLongByteResponse(SerialMessage Raw, byte Value) : ISerialApiMessage;

/// <summary>
/// Writes a buffer to the external NVM: <c>offset (24 bit), length (16 bit), data</c>. Can overwrite the protocol area.
/// </summary>
/// <remarks>Ported from zwave-js <c>ExtNVMWriteLongBufferRequest</c>.</remarks>
public sealed class ExtNvmWriteLongBufferRequest : ExtNvmRequest<ExtNvmWriteLongBufferResponse>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits or an empty or too long buffer.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="buffer">The data (1–65535 bytes; a frame holds far less, so keep it under ~240 bytes).</param>
    public ExtNvmWriteLongBufferRequest(uint offset, ReadOnlyMemory<byte> buffer)
    {
        Offset = CheckOffset(offset);
        Buffer = buffer.Length is >= 1 and <= 0xFFFF
            ? buffer
            : throw new ArgumentOutOfRangeException(nameof(buffer), "The buffer must be between 1 and 65535 bytes long.");
    }

    /// <summary>Start address.</summary>
    public uint Offset { get; }

    /// <summary>The data.</summary>
    public ReadOnlyMemory<byte> Buffer { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ExtNvmWriteLongBuffer;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) =>
        writer.UInt24(Offset).UInt16((ushort)Buffer.Length).Bytes(Buffer.Span);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ExtNvmWriteLongBufferResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the write succeeded.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMWriteLongBufferResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether the data was written.</param>
public sealed record ExtNvmWriteLongBufferResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}

/// <summary>Writes one byte to the external NVM: <c>offset (24 bit), byte</c>. Can overwrite the protocol area.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMWriteLongByteRequest</c>.</remarks>
public sealed class ExtNvmWriteLongByteRequest : ExtNvmRequest<ExtNvmWriteLongByteResponse>
{
    /// <summary>Creates the request. Throws for an offset above 24 bits.</summary>
    /// <param name="offset">Address.</param>
    /// <param name="value">The byte.</param>
    public ExtNvmWriteLongByteRequest(uint offset, byte value)
    {
        Offset = CheckOffset(offset);
        Value = value;
    }

    /// <summary>Address.</summary>
    public uint Offset { get; }

    /// <summary>The byte.</summary>
    public byte Value { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ExtNvmWriteLongByte;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.UInt24(Offset).Byte(Value);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new ExtNvmWriteLongByteResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the write succeeded.</summary>
/// <remarks>Ported from zwave-js <c>ExtNVMWriteLongByteResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether the byte was written.</param>
public sealed record ExtNvmWriteLongByteResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}
