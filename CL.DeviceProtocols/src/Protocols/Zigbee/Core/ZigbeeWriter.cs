using System.Text;

namespace CL.DeviceProtocols.Protocols.Zigbee.Core;

/// <summary>Makes the bytes of a frame. Numbers have their lowest byte first, as everywhere in Zigbee.</summary>
public sealed class ZigbeeWriter
{
    private readonly List<byte> _bytes = new(64);

    /// <summary>How many bytes there are.</summary>
    public int Length => _bytes.Count;

    /// <summary>The bytes.</summary>
    public byte[] ToArray() => [.. _bytes];

    /// <summary>One byte.</summary>
    public ZigbeeWriter Byte(byte value) { _bytes.Add(value); return this; }

    /// <summary>One byte: 1 for yes.</summary>
    public ZigbeeWriter Flag(bool value) => Byte(value ? (byte)1 : (byte)0);

    /// <summary>Two bytes.</summary>
    public ZigbeeWriter UInt16(ushort value) => UInt(value, 2);

    /// <summary>Four bytes.</summary>
    public ZigbeeWriter UInt32(uint value) => UInt(value, 4);

    /// <summary>A number of 1 to 8 bytes. A negative one is given as its two's complement.</summary>
    /// <param name="value">The number.</param>
    /// <param name="size">How many bytes.</param>
    public ZigbeeWriter UInt(ulong value, int size)
    {
        for (var i = 0; i < size; i++) _bytes.Add((byte)(value >> 8 * i));
        return this;
    }

    /// <summary>A number with its highest byte first, as some manufacturers want them.</summary>
    /// <param name="value">The number.</param>
    /// <param name="size">How many bytes.</param>
    public ZigbeeWriter UIntBigEndian(ulong value, int size)
    {
        for (var i = size - 1; i >= 0; i--) _bytes.Add((byte)(value >> 8 * i));
        return this;
    }

    /// <summary>The address of a chip.</summary>
    public ZigbeeWriter Ieee(IeeeAddress address) => UInt(address.Value, 8);

    /// <summary>Bytes as they are.</summary>
    public ZigbeeWriter Bytes(ReadOnlySpan<byte> bytes) { _bytes.AddRange(bytes); return this; }

    /// <summary>Text as UTF-8, without its length.</summary>
    public ZigbeeWriter Text(string text) => Bytes(Encoding.UTF8.GetBytes(text));

    /// <summary>Several numbers of two bytes.</summary>
    public ZigbeeWriter UInt16List(IEnumerable<ushort> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var v in values) UInt16(v);
        return this;
    }
}
