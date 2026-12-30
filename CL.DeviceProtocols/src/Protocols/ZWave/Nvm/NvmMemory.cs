using System.Buffers.Binary;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

// Why reading or writing an NVM failed. The migration tells the NVM series apart by it, as zwave-js does by its error codes.
internal enum NvmFault
{
    // Not an NVM of this series (zwave-js NVM_InvalidFormat).
    InvalidFormat,
    // A known kind of NVM in a version that is not supported (NVM_NotSupported).
    NotSupported,
    // A file or value is missing (NVM_ObjectNotFound).
    ObjectNotFound,
    // The NVM is full (NVM_NoSpace).
    NoSpace,
    // The model to write is invalid (NVM_InvalidJSON, Argument_Invalid).
    InvalidModel,
    // A file in the NVM does not have the expected content (any other error in zwave-js).
    Corrupt,
}

// Only used inside this folder; the public methods turn it into an Error.
internal sealed class NvmException(NvmFault fault, string message, int? protocolFileFormat = null) : Exception(message)
{
    public NvmFault Fault { get; } = fault;

    // Set when the protocol file format is newer than supported.
    public int? ProtocolFileFormat { get; } = protocolFileFormat;

    public Error ToError() => Fault switch
    {
        NvmFault.InvalidFormat or NvmFault.Corrupt => Error.Validation(ZWaveErrors.NvmInvalid, Message),
        NvmFault.NotSupported => Error.Validation(ZWaveErrors.NvmNotSupported, Message),
        NvmFault.ObjectNotFound => Error.NotFound(ZWaveErrors.NvmObjectNotFound, Message),
        NvmFault.NoSpace => Error.Conflict(ZWaveErrors.NvmNoSpace, Message),
        _ => Error.Validation(ZWaveErrors.NvmModelInvalid, Message),
    };

    // Runs a parser or writer and turns the ways it fails on bad input into an Error.
    public static Result<T> Guard<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (NvmException ex)
        {
            return ex.ToError();
        }
        catch (PayloadTooShortException ex)
        {
            return Error.Validation(ZWaveErrors.NvmInvalid, $"The NVM has a truncated entry: {ex.Message}");
        }
    }
}

// An NVM image in memory. Every access is checked against its size, and writes can be recorded to repeat them on a controller.
internal sealed class NvmMemory(byte[] data, bool recordWrites = false)
{
    public byte[] Data { get; } = data;
    public int Size => Data.Length;
    public List<(int Offset, byte[] Data)> Writes { get; } = [];

    public ReadOnlySpan<byte> Read(int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > Data.Length)
            throw new NvmException(NvmFault.InvalidFormat, $"The NVM ends before offset 0x{(long)offset + length:x} ({Data.Length} bytes).");
        return Data.AsSpan(offset, length);
    }

    public uint ReadUInt32LittleEndian(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Read(offset, 4));

    public ushort ReadUInt16BigEndian(int offset) => BinaryPrimitives.ReadUInt16BigEndian(Read(offset, 2));

    public void Write(int offset, ReadOnlySpan<byte> bytes)
    {
        if (offset < 0 || (long)offset + bytes.Length > Data.Length)
            throw new NvmException(NvmFault.NoSpace, "The write would exceed the NVM size.");
        bytes.CopyTo(Data.AsSpan(offset));
        if (recordWrites && bytes.Length > 0) Writes.Add((offset, bytes.ToArray()));
    }
}
