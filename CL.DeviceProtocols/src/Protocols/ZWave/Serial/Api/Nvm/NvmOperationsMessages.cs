using System.Buffers.Binary;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;

// Ported from zwave-js serial/src/serialapi/nvm/NVMOperationsMessages.ts (16-bit offsets) and
// ExtendedNVMOperationsMessages.ts (32-bit offsets). 700/800 series: the NVM has to be opened before reading or
// writing and closed afterwards.

/// <summary>Sub-commands of <c>NVMOperations</c> and <c>ExtendedNVMOperations</c>.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsCommand</c> / <c>ExtendedNVMOperationsCommand</c> (same values).</remarks>
public enum NvmOperationsCommand : byte
{
    /// <summary>Open the NVM; the response carries its size.</summary>
    Open = 0x00,
    /// <summary>Read from the NVM.</summary>
    Read = 0x01,
    /// <summary>Write to the NVM.</summary>
    Write = 0x02,
    /// <summary>Close the NVM.</summary>
    Close = 0x03,
}

/// <summary>Status of an NVM operation.</summary>
/// <remarks>
/// Ported from zwave-js <c>NVMOperationStatus</c> / <c>ExtendedNVMOperationStatus</c>;
/// <see cref="SubCommandNotSupported"/> only comes from <c>ExtendedNVMOperations</c>.
/// </remarks>
public enum NvmOperationStatus : byte
{
    /// <summary>Success.</summary>
    Ok = 0x00,
    /// <summary>Failure.</summary>
    Error = 0x01,
    /// <summary>The wrong operation was requested (e.g. read before open).</summary>
    OperationMismatch = 0x02,
    /// <summary>A read and a write interfered.</summary>
    OperationInterference = 0x03,
    /// <summary>The sub-command is not supported (extended only).</summary>
    SubCommandNotSupported = 0x04,
    /// <summary>Success, and the end of the NVM was reached.</summary>
    EndOfFile = 0xFF,
}

/// <summary>Base of the <c>NVMOperations</c> requests (16-bit offsets): <c>command, arguments</c>.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsRequest</c>.</remarks>
public abstract class NvmOperationsRequest : SerialApiRequest<NvmOperationsResponse>
{
    /// <summary>The sub-command.</summary>
    public abstract NvmOperationsCommand Command { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.NvmOperations;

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

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => NvmOperationsResponse.Parse(message);

    /// <inheritdoc/>
    public override string ToString() => $"{Function} {Command}";
}

/// <summary>Opens the NVM; the response's <see cref="NvmOperationsResponse.OffsetOrSize"/> is the NVM size.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsOpenRequest</c>.</remarks>
public sealed class NvmOperationsOpenRequest : NvmOperationsRequest
{
    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Open;
}

/// <summary>Closes the NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsCloseRequest</c>.</remarks>
public sealed class NvmOperationsCloseRequest : NvmOperationsRequest
{
    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Close;
}

/// <summary>Reads from the NVM: <c>length, offset (16 bit)</c>.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsReadRequest</c>.</remarks>
/// <param name="offset">Start address.</param>
/// <param name="length">Bytes to read; the controller may return fewer.</param>
public sealed class NvmOperationsReadRequest(ushort offset, byte length) : NvmOperationsRequest
{
    /// <summary>Start address.</summary>
    public ushort Offset => offset;

    /// <summary>Bytes to read.</summary>
    public byte Length => length;

    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Read;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.Byte(length).UInt16(offset);
}

/// <summary>Writes to the NVM: <c>length, offset (16 bit), data</c>. Can overwrite the protocol area.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsWriteRequest</c>.</remarks>
public sealed class NvmOperationsWriteRequest : NvmOperationsRequest
{
    /// <summary>Creates the request. Throws for an empty buffer or one longer than 255 bytes.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="buffer">The data (1–255 bytes).</param>
    public NvmOperationsWriteRequest(ushort offset, ReadOnlyMemory<byte> buffer)
    {
        Offset = offset;
        Buffer = buffer.Length is >= 1 and <= 0xFF
            ? buffer
            : throw new ArgumentOutOfRangeException(nameof(buffer), "The buffer must be between 1 and 255 bytes long.");
    }

    /// <summary>Start address.</summary>
    public ushort Offset { get; }

    /// <summary>The data.</summary>
    public ReadOnlyMemory<byte> Buffer { get; }

    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Write;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.Byte((byte)Buffer.Length).UInt16(Offset).Bytes(Buffer.Span);
}

/// <summary>Answer to an <c>NVMOperations</c> request: <c>status, data length, offset or size (16 bit), data</c>.</summary>
/// <remarks>Ported from zwave-js <c>NVMOperationsResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Status">The status.</param>
/// <param name="OffsetOrSize">Open: the NVM size. Read/write: the offset.</param>
/// <param name="Buffer">Read: the data. Otherwise empty.</param>
public sealed record NvmOperationsResponse(SerialMessage Raw, NvmOperationStatus Status, ushort OffsetOrSize, ReadOnlyMemory<byte> Buffer)
    : ISerialApiMessage, ISuccessIndicator
{
    /// <summary><see cref="NvmOperationStatus.Ok"/> and <see cref="NvmOperationStatus.EndOfFile"/> are success.</summary>
    public bool IsOk => Status is NvmOperationStatus.Ok or NvmOperationStatus.EndOfFile;

    /// <summary>Whether the end of the NVM was reached.</summary>
    public bool EndOfFile => Status == NvmOperationStatus.EndOfFile;

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is shorter than 2 bytes.</summary>
    public static NvmOperationsResponse Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var p = message.Payload;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var span = p.Span;
        var offsetOrSize = p.Length >= 4 ? BinaryPrimitives.ReadUInt16BigEndian(span[2..]) : (ushort)0;
        var dataLength = span[1];
        // The write response has the offset and the written length, but no data.
        var buffer = dataLength > 0 && p.Length >= 4 + dataLength ? p.Slice(4, dataLength) : ReadOnlyMemory<byte>.Empty;
        return new NvmOperationsResponse(message, (NvmOperationStatus)span[0], offsetOrSize, buffer);
    }
}

/// <summary>Base of the <c>ExtendedNVMOperations</c> requests (32-bit offsets): <c>command, arguments</c>.</summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsRequest</c>.</remarks>
public abstract class ExtendedNvmOperationsRequest : SerialApiRequest<ExtendedNvmOperationsResponse>
{
    /// <summary>The sub-command.</summary>
    public abstract NvmOperationsCommand Command { get; }

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.ExtendedNvmOperations;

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

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => ExtendedNvmOperationsResponse.Parse(message);

    /// <inheritdoc/>
    public override string ToString() => $"{Function} {Command}";
}

/// <summary>Opens the NVM; the response carries the size and a bit mask of the supported sub-commands.</summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsOpenRequest</c>.</remarks>
public sealed class ExtendedNvmOperationsOpenRequest : ExtendedNvmOperationsRequest
{
    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Open;
}

/// <summary>Closes the NVM.</summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsCloseRequest</c>.</remarks>
public sealed class ExtendedNvmOperationsCloseRequest : ExtendedNvmOperationsRequest
{
    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Close;
}

/// <summary>Reads from the NVM: <c>length, offset (32 bit)</c>.</summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsReadRequest</c>.</remarks>
/// <param name="offset">Start address.</param>
/// <param name="length">Bytes to read; the controller may return fewer.</param>
public sealed class ExtendedNvmOperationsReadRequest(uint offset, byte length) : ExtendedNvmOperationsRequest
{
    /// <summary>Start address.</summary>
    public uint Offset => offset;

    /// <summary>Bytes to read.</summary>
    public byte Length => length;

    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Read;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.Byte(length).UInt32(offset);
}

/// <summary>Writes to the NVM: <c>length, offset (32 bit), data</c>. Can overwrite the protocol area.</summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsWriteRequest</c>.</remarks>
public sealed class ExtendedNvmOperationsWriteRequest : ExtendedNvmOperationsRequest
{
    /// <summary>Creates the request. Throws for an empty buffer or one longer than 255 bytes.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="buffer">The data (1–255 bytes).</param>
    public ExtendedNvmOperationsWriteRequest(uint offset, ReadOnlyMemory<byte> buffer)
    {
        Offset = offset;
        Buffer = buffer.Length is >= 1 and <= 0xFF
            ? buffer
            : throw new ArgumentOutOfRangeException(nameof(buffer), "The buffer must be between 1 and 255 bytes long.");
    }

    /// <summary>Start address.</summary>
    public uint Offset { get; }

    /// <summary>The data.</summary>
    public ReadOnlyMemory<byte> Buffer { get; }

    /// <inheritdoc/>
    public override NvmOperationsCommand Command => NvmOperationsCommand.Write;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer) => writer.Byte((byte)Buffer.Length).UInt32(Offset).Bytes(Buffer.Span);
}

/// <summary>
/// Answer to an <c>ExtendedNVMOperations</c> request: <c>status, data length, offset or size (32 bit), data or bit mask</c>.
/// </summary>
/// <remarks>Ported from zwave-js <c>ExtendedNVMOperationsResponse</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="Status">The status.</param>
/// <param name="OffsetOrSize">Open: the NVM size. Read/write: the offset.</param>
/// <param name="BufferOrBitmask">Read: the data. Open: bit mask of the supported sub-commands. Otherwise empty.</param>
public sealed record ExtendedNvmOperationsResponse(SerialMessage Raw, NvmOperationStatus Status, uint OffsetOrSize, ReadOnlyMemory<byte> BufferOrBitmask)
    : ISerialApiMessage, ISuccessIndicator
{
    /// <summary><see cref="NvmOperationStatus.Ok"/> and <see cref="NvmOperationStatus.EndOfFile"/> are success.</summary>
    public bool IsOk => Status is NvmOperationStatus.Ok or NvmOperationStatus.EndOfFile;

    /// <summary>Whether the end of the NVM was reached.</summary>
    public bool EndOfFile => Status == NvmOperationStatus.EndOfFile;

    /// <summary>The supported sub-commands, read from the bit mask of an Open response.</summary>
    public IReadOnlySet<NvmOperationsCommand> SupportedCommands =>
        BitMask.Parse(BufferOrBitmask.Span, (int)NvmOperationsCommand.Open).Select(c => (NvmOperationsCommand)c).ToHashSet();

    /// <summary>Parses the frame. Throws <see cref="PayloadTooShortException"/> when it is shorter than 2 bytes.</summary>
    public static ExtendedNvmOperationsResponse Parse(SerialMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var p = message.Payload;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var span = p.Span;
        var dataLength = span[1];
        var offsetOrSize = p.Length >= 6 ? BinaryPrimitives.ReadUInt32BigEndian(span[2..]) : 0u;
        var buffer = dataLength > 0 && p.Length >= 6 + dataLength ? p.Slice(6, dataLength) : ReadOnlyMemory<byte>.Empty;
        return new ExtendedNvmOperationsResponse(message, (NvmOperationStatus)span[0], offsetOrSize, buffer);
    }
}
