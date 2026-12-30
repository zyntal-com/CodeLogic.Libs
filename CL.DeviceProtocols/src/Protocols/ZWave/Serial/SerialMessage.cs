using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>
/// A Serial API data frame: <c>SOF, length, type, function, payload…, checksum</c>. The length byte counts type,
/// function, payload and checksum; the checksum is 0xFF XOR every byte between SOF and the checksum.
/// </summary>
/// <remarks>Ported from zwave-js <c>Message</c> / <c>MessageRaw</c>.</remarks>
/// <param name="Type">Request or response.</param>
/// <param name="Function">The Serial API function.</param>
/// <param name="Payload">The bytes between the function ID and the checksum.</param>
public sealed record SerialMessage(MessageType Type, FunctionType Function, ReadOnlyMemory<byte> Payload)
{
    /// <summary>The longest payload one frame can carry: the length byte (255) minus type, function and checksum.</summary>
    public const int MaxPayloadLength = 252;

    /// <summary>Creates a request without payload.</summary>
    public static SerialMessage Request(FunctionType function) => new(MessageType.Request, function, ReadOnlyMemory<byte>.Empty);

    /// <summary>Creates a request with a payload.</summary>
    public static SerialMessage Request(FunctionType function, params byte[] payload) => new(MessageType.Request, function, payload);

    /// <summary>Number of bytes <see cref="WriteTo"/> writes.</summary>
    public int FrameLength => Payload.Length + 5;

    /// <summary>Serializes the frame, checksum included.</summary>
    public Result<byte[]> Serialize()
    {
        if (Payload.Length > MaxPayloadLength)
            return Error.Validation(ZWaveErrors.PayloadTooLong,
                $"A Serial API payload can hold at most {MaxPayloadLength} bytes, got {Payload.Length}.");
        var frame = new byte[FrameLength];
        WriteTo(frame);
        return frame;
    }

    /// <summary>Writes the frame into <paramref name="destination"/>, which must hold <see cref="FrameLength"/> bytes.</summary>
    internal void WriteTo(Span<byte> destination)
    {
        destination[0] = (byte)SerialFrameHeader.Sof;
        destination[1] = (byte)(Payload.Length + 3);
        destination[2] = (byte)Type;
        destination[3] = (byte)Function;
        Payload.Span.CopyTo(destination[4..]);
        destination[FrameLength - 1] = ComputeChecksum(destination[..FrameLength]);
    }

    /// <summary>Parses one complete data frame and checks its checksum.</summary>
    public static Result<SerialMessage> Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < SerialFrameParser.MinDataFrameLength)
            return Error.Validation(ZWaveErrors.FrameTruncated, "A Serial API data frame needs at least 5 bytes.");
        if (frame[0] != (byte)SerialFrameHeader.Sof)
            return Error.Validation(ZWaveErrors.FrameInvalid, "A Serial API data frame must start with SOF (0x01).");
        var length = frame[1] + 2;
        if (frame.Length < length)
            return Error.Validation(ZWaveErrors.FrameTruncated, $"The frame's length byte says {length} bytes, got {frame.Length}.");
        frame = frame[..length];
        var expected = ComputeChecksum(frame);
        if (frame[^1] != expected)
            return Error.Validation(ZWaveErrors.FrameInvalid, $"Checksum mismatch: got 0x{frame[^1]:X2}, expected 0x{expected:X2}.");
        return new SerialMessage((MessageType)frame[2], (FunctionType)frame[3], frame[4..^1].ToArray());
    }

    /// <summary>The Serial API checksum of a whole frame: 0xFF XOR every byte except SOF and the checksum itself.</summary>
    public static byte ComputeChecksum(ReadOnlySpan<byte> frame)
    {
        byte ret = 0xFF;
        for (var i = 1; i < frame.Length - 1; i++) ret ^= frame[i];
        return ret;
    }

    /// <inheritdoc/>
    public override string ToString() =>
        $"{(Type == MessageType.Request ? "REQ" : "RES")} {Function} [{Convert.ToHexString(Payload.Span)}]";
}
