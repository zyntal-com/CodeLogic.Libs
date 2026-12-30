namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>What a <see cref="SerialFrame"/> is.</summary>
public enum SerialFrameKind
{
    /// <summary>A complete data frame (SOF … checksum). Its checksum has not been checked yet.</summary>
    Data,

    /// <summary>A single ACK byte.</summary>
    Ack,

    /// <summary>A single NAK byte.</summary>
    Nak,

    /// <summary>A single CAN byte.</summary>
    Can,

    /// <summary>Bytes that are not part of any frame and were skipped.</summary>
    Discarded,
}

/// <summary>One frame cut from the serial byte stream by <see cref="SerialFrameParser"/>.</summary>
/// <param name="Kind">What the frame is.</param>
/// <param name="Bytes">The raw bytes: the whole data frame, the single control byte, or the discarded bytes.</param>
public readonly record struct SerialFrame(SerialFrameKind Kind, ReadOnlyMemory<byte> Bytes)
{
    internal static readonly SerialFrame AckFrame = new(SerialFrameKind.Ack, new byte[] { (byte)SerialFrameHeader.Ack });
    internal static readonly SerialFrame NakFrame = new(SerialFrameKind.Nak, new byte[] { (byte)SerialFrameHeader.Nak });
    internal static readonly SerialFrame CanFrame = new(SerialFrameKind.Can, new byte[] { (byte)SerialFrameHeader.Can });
}
