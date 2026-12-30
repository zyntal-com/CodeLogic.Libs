using System.Buffers.Binary;
using System.Text;

namespace CL.DeviceProtocols.Protocols.Zigbee.Core;

/// <summary>Something that was received does not have the form it must have. Whoever reads frames turns it into an error.</summary>
/// <param name="message">What is wrong.</param>
public sealed class ZigbeeFormatException(string message) : Exception(message);

/// <summary>Reads the bytes of a frame from front to back. Numbers have their lowest byte first, as everywhere in Zigbee.</summary>
/// <param name="data">The bytes.</param>
public sealed class ZigbeeReader(ReadOnlyMemory<byte> data)
{
    /// <summary>Where it is.</summary>
    public int Position { get; private set; }

    /// <summary>How many bytes are left.</summary>
    public int Remaining => data.Length - Position;

    /// <summary>Whether there are bytes left.</summary>
    public bool HasMore => Remaining > 0;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > Remaining) throw new ZigbeeFormatException($"{count} bytes needed at {Position}, but there are {Remaining}.");
        var span = data.Span.Slice(Position, count);
        Position += count;
        return span;
    }

    /// <summary>The next byte, which stays unread.</summary>
    public byte Peek() => HasMore ? data.Span[Position] : throw new ZigbeeFormatException("Nothing is left.");

    /// <summary>One byte.</summary>
    public byte ReadByte() => Take(1)[0];

    /// <summary>One byte with a sign.</summary>
    public sbyte ReadSByte() => (sbyte)Take(1)[0];

    /// <summary>Two bytes.</summary>
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>Four bytes.</summary>
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>A number of 1 to 8 bytes without a sign.</summary>
    /// <param name="size">How many bytes.</param>
    public ulong ReadUInt(int size)
    {
        ulong value = 0;
        var bytes = Take(size);
        for (var i = size - 1; i >= 0; i--) value = value << 8 | bytes[i];
        return value;
    }

    /// <summary>A number of 1 to 8 bytes with a sign.</summary>
    /// <param name="size">How many bytes.</param>
    public long ReadInt(int size)
    {
        var shift = 64 - 8 * size;
        return (long)(ReadUInt(size) << shift) >> shift;
    }

    /// <summary>A number of 2 to 8 bytes with its highest byte first, as some manufacturers send them.</summary>
    /// <param name="size">How many bytes.</param>
    public ulong ReadUIntBigEndian(int size)
    {
        ulong value = 0;
        foreach (var b in Take(size)) value = value << 8 | b;
        return value;
    }

    /// <summary>The address of a chip.</summary>
    public IeeeAddress ReadIeee() => IeeeAddress.FromWire(Take(8));

    /// <summary>Some bytes.</summary>
    /// <param name="count">How many.</param>
    public byte[] ReadBytes(int count) => Take(count).ToArray();

    /// <summary>All that is left.</summary>
    public byte[] ReadRest() => Take(Remaining).ToArray();

    /// <summary>Text of a known length. Some devices fill it up with zeros, which are not part of it.</summary>
    /// <param name="length">How many bytes.</param>
    public string ReadText(int length)
    {
        var text = Encoding.UTF8.GetString(Take(length));
        return text.IndexOf('\0', StringComparison.Ordinal) is >= 0 and var end ? text[..end] : text;
    }

    /// <summary>Several numbers of two bytes.</summary>
    /// <param name="count">How many.</param>
    public ushort[] ReadUInt16List(int count)
    {
        var all = new ushort[count];
        for (var i = 0; i < count; i++) all[i] = ReadUInt16();
        return all;
    }

    /// <summary>Goes on after some bytes.</summary>
    /// <param name="count">How many to leave out.</param>
    public void Skip(int count) => Take(count);
}
