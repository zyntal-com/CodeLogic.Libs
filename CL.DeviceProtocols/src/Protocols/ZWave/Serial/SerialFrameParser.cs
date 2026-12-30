namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>
/// Cuts the byte stream from a Z-Wave controller into frames. Feed it every chunk read from the port with
/// <see cref="Push"/>; incomplete data frames are kept until the rest arrives.
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>SerialAPIParser</c>. INS12350: a host waiting for traffic must ignore every byte other
/// than SOF, ACK, NAK and CAN, so such bytes are skipped up to the next valid header and reported as
/// <see cref="SerialFrameKind.Discarded"/>. Not thread-safe: use it from the single read loop.
/// </remarks>
public sealed class SerialFrameParser
{
    /// <summary>The smallest data frame: SOF, length, type, function and checksum.</summary>
    public const int MinDataFrameLength = 5;

    private byte[] _buffer = new byte[256];
    private int _count;

    /// <summary>
    /// When true, the next byte whose low nibble is ACK is taken as an ACK. 700-series firmware can corrupt the high
    /// nibble of the first ACK after a soft reset. Cleared by the next ACK.
    /// </summary>
    public bool IgnoreAckHighNibble { get; set; }

    /// <summary>Number of bytes waiting for the rest of a data frame.</summary>
    public int Buffered => _count;

    /// <summary>Adds bytes read from the port and returns every frame that is now complete, in order.</summary>
    public IReadOnlyList<SerialFrame> Push(ReadOnlySpan<byte> chunk)
    {
        Append(chunk);
        List<SerialFrame>? frames = null;
        var offset = 0;
        while (offset < _count)
        {
            var b = _buffer[offset];
            if (b != (byte)SerialFrameHeader.Sof)
            {
                var skip = 1;
                SerialFrame frame;
                switch (b)
                {
                    case (byte)SerialFrameHeader.Ack:
                        frame = SerialFrame.AckFrame;
                        IgnoreAckHighNibble = false;
                        break;
                    case (byte)SerialFrameHeader.Nak:
                        frame = SerialFrame.NakFrame;
                        break;
                    case (byte)SerialFrameHeader.Can:
                        frame = SerialFrame.CanFrame;
                        break;
                    default:
                        if (IgnoreAckHighNibble && (b & 0x0F) == (byte)SerialFrameHeader.Ack)
                        {
                            frame = SerialFrame.AckFrame;
                            IgnoreAckHighNibble = false;
                            break;
                        }
                        while (offset + skip < _count && !IsHeader(_buffer[offset + skip])) skip++;
                        frame = new SerialFrame(SerialFrameKind.Discarded, _buffer.AsSpan(offset, skip).ToArray());
                        break;
                }
                (frames ??= []).Add(frame);
                offset += skip;
                continue;
            }

            var available = _count - offset;
            if (available < MinDataFrameLength) break;
            var length = _buffer[offset + 1] + 2;
            if (available < length) break;
            (frames ??= []).Add(new SerialFrame(SerialFrameKind.Data, _buffer.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        Consume(offset);
        return frames ?? (IReadOnlyList<SerialFrame>)[];
    }

    /// <summary>Drops every buffered byte, for example after the port was reopened.</summary>
    public void Reset()
    {
        _count = 0;
        IgnoreAckHighNibble = false;
    }

    private bool IsHeader(byte b) =>
        (IgnoreAckHighNibble && (b & 0x0F) == (byte)SerialFrameHeader.Ack) ||
        b is (byte)SerialFrameHeader.Sof or (byte)SerialFrameHeader.Ack or (byte)SerialFrameHeader.Nak or (byte)SerialFrameHeader.Can;

    private void Append(ReadOnlySpan<byte> chunk)
    {
        if (_count + chunk.Length > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _count + chunk.Length));
        chunk.CopyTo(_buffer.AsSpan(_count));
        _count += chunk.Length;
    }

    private void Consume(int bytes)
    {
        if (bytes == 0) return;
        _count -= bytes;
        if (_count > 0) Buffer.BlockCopy(_buffer, bytes, _buffer, 0, _count);
    }
}
