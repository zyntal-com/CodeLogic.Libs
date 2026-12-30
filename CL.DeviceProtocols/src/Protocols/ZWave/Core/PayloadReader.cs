using System.Buffers.Binary;

namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Reads a Serial API or CC payload front to back (big-endian). Reading past the end throws <see cref="PayloadTooShortException"/>.</summary>
public ref struct PayloadReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;

    /// <summary>Bytes read so far.</summary>
    public int Position { get; private set; }
    /// <summary>Bytes left.</summary>
    public readonly int Remaining => _data.Length - Position;
    /// <summary>Whether bytes are left.</summary>
    public readonly bool HasMore => Position < _data.Length;

    /// <summary>Reads one byte.</summary>
    public byte ReadByte()
    {
        Ensure(1);
        return _data[Position++];
    }

    /// <summary>Reads a signed byte.</summary>
    public sbyte ReadSByte() => (sbyte)ReadByte();

    /// <summary>Reads a big-endian 16-bit value.</summary>
    public ushort ReadUInt16()
    {
        Ensure(2);
        var v = BinaryPrimitives.ReadUInt16BigEndian(_data[Position..]);
        Position += 2;
        return v;
    }

    /// <summary>Reads a big-endian signed 16-bit value.</summary>
    public short ReadInt16() => (short)ReadUInt16();

    /// <summary>Reads a big-endian 24-bit value.</summary>
    public uint ReadUInt24()
    {
        Ensure(3);
        var v = (uint)((_data[Position] << 16) | (_data[Position + 1] << 8) | _data[Position + 2]);
        Position += 3;
        return v;
    }

    /// <summary>Reads a big-endian 32-bit value.</summary>
    public uint ReadUInt32()
    {
        Ensure(4);
        var v = BinaryPrimitives.ReadUInt32BigEndian(_data[Position..]);
        Position += 4;
        return v;
    }

    /// <summary>Reads a node ID of the given width.</summary>
    public ushort ReadNodeId(NodeIdType type) => type == NodeIdType.Long ? ReadUInt16() : ReadByte();

    /// <summary>Reads <paramref name="count"/> bytes.</summary>
    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        Ensure(count);
        var v = _data.Slice(Position, count);
        Position += count;
        return v;
    }

    /// <summary>Reads everything that is left.</summary>
    public ReadOnlySpan<byte> ReadRest()
    {
        var v = _data[Position..];
        Position = _data.Length;
        return v;
    }

    /// <summary>Reads one byte, or returns null at the end.</summary>
    public byte? TryReadByte() => HasMore ? ReadByte() : null;

    private readonly void Ensure(int count)
    {
        if (Position + count > _data.Length) throw new PayloadTooShortException(Position + count, _data.Length);
    }
}

/// <summary>A payload ended before all its fields were read. Parsers turn this into a <c>zwave.payload_invalid</c> error.</summary>
public sealed class PayloadTooShortException(int needed, int actual)
    : Exception($"The payload is too short: needed {needed} bytes, got {actual}.");

/// <summary>Builds a payload (big-endian).</summary>
public sealed class PayloadWriter
{
    private readonly List<byte> _bytes = [];

    /// <summary>Bytes written so far.</summary>
    public int Length => _bytes.Count;

    /// <summary>Writes one byte.</summary>
    public PayloadWriter Byte(byte value)
    {
        _bytes.Add(value);
        return this;
    }

    /// <summary>Writes a big-endian 16-bit value.</summary>
    public PayloadWriter UInt16(ushort value)
    {
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)value);
        return this;
    }

    /// <summary>Writes a big-endian 24-bit value.</summary>
    public PayloadWriter UInt24(uint value)
    {
        _bytes.Add((byte)(value >> 16));
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)value);
        return this;
    }

    /// <summary>Writes a big-endian 32-bit value.</summary>
    public PayloadWriter UInt32(uint value)
    {
        UInt16((ushort)(value >> 16));
        return UInt16((ushort)value);
    }

    /// <summary>Writes a node ID of the given width.</summary>
    public PayloadWriter NodeId(int nodeId, NodeIdType type) => type == NodeIdType.Long ? UInt16((ushort)nodeId) : Byte((byte)nodeId);

    /// <summary>Writes bytes.</summary>
    public PayloadWriter Bytes(ReadOnlySpan<byte> value)
    {
        foreach (var b in value) _bytes.Add(b);
        return this;
    }

    /// <summary>The written bytes.</summary>
    public byte[] ToArray() => [.. _bytes];
}
