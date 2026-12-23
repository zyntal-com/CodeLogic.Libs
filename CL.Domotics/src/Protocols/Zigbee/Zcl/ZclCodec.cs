using System.Globalization;
using CL.Domotics.Protocols.Zigbee.Core;

namespace CL.Domotics.Protocols.Zigbee.Zcl;

/// <summary>An element of a structure.</summary>
/// <param name="Type">Its type.</param>
/// <param name="Value">Its value.</param>
public sealed record ZclElement(ZclType Type, object? Value);

/// <summary>A list of values of one type.</summary>
/// <param name="Type">The type of all of them.</param>
/// <param name="Values">The values.</param>
public sealed record ZclList(ZclType Type, IReadOnlyList<object?> Values);

/// <summary>One of the data points in which a Tuya device says and takes everything.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Type">Its type.</param>
/// <param name="Data">Its bytes, the highest first.</param>
public sealed record TuyaDatapointValue(byte Id, TuyaType Type, byte[] Data);

/// <summary>The types of <see cref="TuyaDatapointValue"/>.</summary>
public enum TuyaType : byte
{
    /// <summary>Bytes.</summary>
    Raw = 0,
    /// <summary>Yes or no.</summary>
    Bool = 1,
    /// <summary>A number of four bytes, with a sign.</summary>
    Number = 2,
    /// <summary>Text.</summary>
    Text = 3,
    /// <summary>One of several, as a number of one byte.</summary>
    Enum = 4,
    /// <summary>Bits.</summary>
    Bitmap = 5,
}

/// <summary>
/// Reads and writes the values of the Zigbee Cluster Library. In .NET they are: <see langword="bool"/>, <see langword="long"/> for all whole numbers
/// (<see langword="ulong"/> for unsigned ones of eight bytes), <see langword="double"/>, <see langword="string"/>, <see langword="byte"/>[], <see cref="IeeeAddress"/>,
/// <see cref="ZclList"/> and lists of <see cref="ZclElement"/>. The numbers that mean "no value" become null.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>zspec/zcl/buffaloZcl.ts</c>.</remarks>
public static class ZclCodec
{
    /// <summary>Reads a value.</summary>
    /// <param name="reader">Where from.</param>
    /// <param name="type">Its type.</param>
    /// <param name="keepInvalid">Whether the number for "no value" is a real one here.</param>
    /// <exception cref="ZigbeeFormatException">There is no such value.</exception>
    public static object? Read(ZigbeeReader reader, ZclType type, bool keepInvalid = false)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (type == ZclType.Boolean) return reader.ReadByte() switch { 0 => false, 1 => true, 0xFF => null, _ => true };
        if (ZclTypes.SizeOf(type) is > 0 and var size)
        {
            if (ZclTypes.IsSigned(type))
            {
                var signed = reader.ReadInt(size);
                return !keepInvalid && signed == -1L << 8 * size - 1 ? null : signed;
            }
            var value = reader.ReadUInt(size);
            // Bits and plain data have no number for "no value".
            if (!keepInvalid && type is not ((>= ZclType.Data8 and <= ZclType.Data64) or (>= ZclType.Bitmap8 and <= ZclType.Bitmap64)) && value == ulong.MaxValue >> 64 - 8 * size) return null;
            return size == 8 ? value : (object)(long)value;
        }
        switch (type)
        {
            case ZclType.None or ZclType.Unknown: return null;
            case ZclType.Half: return Finite((double)BitConverter.UInt16BitsToHalf(reader.ReadUInt16()));
            case ZclType.Single: return Finite(BitConverter.UInt32BitsToSingle(reader.ReadUInt32()));
            case ZclType.Double: return Finite(BitConverter.UInt64BitsToDouble(reader.ReadUInt(8)));
            case ZclType.OctetString: return reader.ReadByte() is var o && o == 0xFF ? null : reader.ReadBytes(o);
            case ZclType.String: return reader.ReadByte() is var s && s == 0xFF ? null : reader.ReadText(s);
            case ZclType.LongOctetString: return reader.ReadUInt16() is var lo && lo == 0xFFFF ? null : reader.ReadBytes(lo);
            case ZclType.LongString: return reader.ReadUInt16() is var ls && ls == 0xFFFF ? null : reader.ReadText(ls);
            case ZclType.Array or ZclType.Set or ZclType.Bag:
            {
                var element = (ZclType)reader.ReadByte();
                var count = Count(reader);
                var values = new List<object?>();
                for (var i = 0; i < count; i++) values.Add(Element(reader, element, i));
                return new ZclList(element, values);
            }
            case ZclType.Struct:
            {
                var count = Count(reader);
                var elements = new List<ZclElement>();
                for (var i = 0; i < count; i++)
                {
                    var t = (ZclType)reader.ReadByte();
                    elements.Add(new(t, Element(reader, t, i)));
                }
                return elements;
            }
            case ZclType.TimeOfDay or ZclType.Date: return reader.ReadBytes(4);
            case ZclType.IeeeAddress: return reader.ReadIeee();
            case ZclType.SecurityKey: return reader.ReadBytes(16);
            case ZclType.Rest: return reader.ReadRest();
            case ZclType.TuyaDatapoints: return ReadDatapoints(reader);
            case ZclType.XiaomiStruct: return ReadXiaomi(reader);
            case ZclType.UInt24BigEndian: return (long)reader.ReadUIntBigEndian(3);
            default: throw new ZigbeeFormatException($"A value of the type {type} cannot be read.");
        }

        static object? Finite(double d) => double.IsNaN(d) ? null : d;
        static int Count(ZigbeeReader r) => r.ReadUInt16() is var n && n == 0xFFFF ? 0 : n;

        // Something that takes no bytes would let a wrong count run for a long time.
        static object? Element(ZigbeeReader r, ZclType t, int i) => ZclTypes.SizeOf(t) == 0 && t is ZclType.None or ZclType.Unknown
            ? throw new ZigbeeFormatException($"Element {i} has no type.") : Read(r, t);
    }

    /// <summary>Writes a value.</summary>
    /// <param name="writer">Where to.</param>
    /// <param name="type">Its type.</param>
    /// <param name="value">The value; null for "no value".</param>
    /// <exception cref="ArgumentException">The value does not fit the type.</exception>
    public static void Write(ZigbeeWriter writer, ZclType type, object? value)
    {
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            if (ZclTypes.SizeOf(type) is > 0 and var size)
            {
                if (value is null) writer.UInt(ZclTypes.IsSigned(type) ? 1UL << 8 * size - 1 : ulong.MaxValue, size);
                else writer.UInt(Whole(type, size, value), size);
                return;
            }
            switch (type)
            {
                case ZclType.None or ZclType.Unknown: return;
                case ZclType.Half: writer.UInt16(BitConverter.HalfToUInt16Bits((Half)Number(value))); return;
                case ZclType.Single: writer.UInt32(BitConverter.SingleToUInt32Bits((float)Number(value))); return;
                case ZclType.Double: writer.UInt(BitConverter.DoubleToUInt64Bits(Number(value)), 8); return;
                case ZclType.OctetString or ZclType.String:
                    if (value is null) { writer.Byte(0xFF); return; }
                    var bytes = Bytes(value);
                    if (bytes.Length > 0xFE) throw new ArgumentException("It is too long.");
                    writer.Byte((byte)bytes.Length).Bytes(bytes);
                    return;
                case ZclType.LongOctetString or ZclType.LongString:
                    if (value is null) { writer.UInt16(0xFFFF); return; }
                    var many = Bytes(value);
                    writer.UInt16(checked((ushort)many.Length)).Bytes(many);
                    return;
                case ZclType.Array or ZclType.Set or ZclType.Bag:
                    var list = (ZclList)value!;
                    writer.Byte((byte)list.Type).UInt16((ushort)list.Values.Count);
                    foreach (var v in list.Values) Write(writer, list.Type, v);
                    return;
                case ZclType.Struct:
                    var elements = (IReadOnlyList<ZclElement>)value!;
                    writer.UInt16((ushort)elements.Count);
                    foreach (var e in elements) Write(writer.Byte((byte)e.Type), e.Type, e.Value);
                    return;
                case ZclType.TimeOfDay or ZclType.Date:
                    if (Bytes(value!) is not { Length: 4 } four) throw new ArgumentException("It must have 4 bytes.");
                    writer.Bytes(four);
                    return;
                case ZclType.IeeeAddress: writer.Ieee(value is null ? IeeeAddress.Unknown : (IeeeAddress)value); return;
                case ZclType.SecurityKey:
                    if (Bytes(value!) is not { Length: 16 } key) throw new ArgumentException("A key must have 16 bytes.");
                    writer.Bytes(key);
                    return;
                case ZclType.Rest: writer.Bytes(Bytes(value!)); return;
                case ZclType.TuyaDatapoints:
                    foreach (var d in (IEnumerable<TuyaDatapointValue>)value!) writer.Byte(d.Id).Byte((byte)d.Type).UIntBigEndian((ulong)d.Data.Length, 2).Bytes(d.Data);
                    return;
                case ZclType.UInt24BigEndian: writer.UIntBigEndian(Whole(type, 3, value!), 3); return;
                case ZclType.UInt8List or ZclType.UInt16List or ZclType.UInt24List or ZclType.UInt32List:
                    foreach (var n in (System.Collections.IEnumerable)value!) writer.UInt(Whole(type, type - ZclType.UInt8List + 1, n!), type - ZclType.UInt8List + 1);
                    return;
                default: throw new ArgumentException($"A value of the type {type} cannot be written.");
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or NullReferenceException)
        {
            throw new ArgumentException($"\"{value ?? "nothing"}\" is no value of the type {type}.", nameof(value), ex);
        }
    }

    private static double Number(object? value) => value is null ? double.NaN : Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static byte[] Bytes(object value) => value switch
    {
        byte[] b => b,
        string s => System.Text.Encoding.UTF8.GetBytes(s),
        IEnumerable<byte> b => [.. b],
        _ => throw new InvalidCastException(),
    };

    private static ulong Whole(ZclType type, int size, object value)
    {
        if (value is ulong u) return size == 8 || u >> 8 * size == 0 ? u : throw new OverflowException();
        var n = value switch { bool b => b ? 1 : 0, Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture), double or float or decimal => checked((long)Math.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture))), _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) };
        if (size < 8)
        {
            var (min, max) = ZclTypes.IsSigned(type) ? (-(1L << 8 * size - 1), (1L << 8 * size - 1) - 1) : (0L, (1L << 8 * size) - 1);
            if (n < min || n > max) throw new OverflowException();
        }
        return (ulong)n;
    }

    private static List<TuyaDatapointValue> ReadDatapoints(ZigbeeReader reader)
    {
        List<TuyaDatapointValue> all = [];
        // Some devices send one that is cut off at the end: the others count.
        while (reader.Remaining >= 4)
        {
            var (id, type, length) = (reader.ReadByte(), (TuyaType)reader.ReadByte(), (int)reader.ReadUIntBigEndian(2));
            if (length > reader.Remaining) break;
            all.Add(new(id, type, reader.ReadBytes(length)));
        }
        return all;
    }

    // Numbers with their types, in a text: how Xiaomi devices tell about battery, temperature and more.
    private static Dictionary<int, object?> ReadXiaomi(ZigbeeReader reader)
    {
        Dictionary<int, object?> all = [];
        var length = reader.ReadByte();
        if (length == 0xFF) return all;
        for (var i = 0; i < length && reader.Remaining > 1; i++)
        {
            var index = reader.ReadByte();
            all[index] = Read(reader, (ZclType)reader.ReadByte(), keepInvalid: true);
        }
        if (reader.Remaining == 1) reader.Skip(1);
        return all;
    }

    // ── Commands ────────────────────────────────────────────────────────────

    /// <summary>Reads what a command has with it. Parameters that are not there are left out.</summary>
    /// <param name="command">The command.</param>
    /// <param name="payload">The bytes after the header.</param>
    /// <exception cref="ZigbeeFormatException">The bytes are not those of the command.</exception>
    public static IReadOnlyDictionary<string, object?> ReadCommand(ZclCommand command, ReadOnlyMemory<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reader = new ZigbeeReader(payload);
        Dictionary<string, object?> all = [];
        ZclParameter? before = null;
        foreach (var p in command.Parameters)
        {
            if (!IsThere(p.When, all, reader.Remaining)) continue;
            all[p.Name] = p.Type switch
            {
                ZclType.UInt8List or ZclType.UInt16List or ZclType.UInt24List or ZclType.UInt32List => Numbers(p.Type - ZclType.UInt8List + 1, CountOf()),
                ZclType.ZoneInfoList => Many(CountOf(), () => (Zone: (long)reader.ReadByte(), Status: (long)reader.ReadUInt16())),
                _ => Read(reader, p.Type),
            };
            before = p;
        }
        return all;

        // The number of them is in the parameter before.
        int CountOf() => before is not null && all.GetValueOrDefault(before.Name) is long n ? (int)n : 0;
        List<long> Numbers(int size, int count) => Many(count, () => (long)reader.ReadUInt(size));
        static List<T> Many<T>(int count, Func<T> read)
        {
            List<T> list = [];
            for (var i = 0; i < count; i++) list.Add(read());
            return list;
        }
    }

    /// <summary>Writes a command.</summary>
    /// <param name="command">The command.</param>
    /// <param name="values">Its parameters by name.</param>
    /// <exception cref="ArgumentException">A parameter is missing, or does not fit.</exception>
    public static byte[] WriteCommand(ZclCommand command, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(values);
        var writer = new ZigbeeWriter();
        foreach (var p in command.Parameters)
        {
            if (!IsThere(p.When, values, null)) continue;
            if (!values.TryGetValue(p.Name, out var value))
            {
                if (HasBytesLeft(p.When)) continue; // older devices do not have it
                throw new ArgumentException($"{command.Name} needs \"{p.Name}\".", nameof(values));
            }
            Write(writer, p.Type, value);
        }
        return writer.ToArray();
    }

    private static bool HasBytesLeft(ZclCondition? c) => c is not null && (c.Kind == ZclConditionKind.BytesLeft || HasBytesLeft(c.And));

    private static bool IsThere(ZclCondition? c, IReadOnlyDictionary<string, object?> values, int? left)
    {
        for (; c is not null; c = c.And)
        {
            if (c.Kind == ZclConditionKind.BytesLeft)
            {
                if (left < c.Value) return false;
                continue;
            }
            var value = values.GetValueOrDefault(c.Parameter!) is { } v and not string && v is IConvertible ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0;
            var so = c.Kind switch
            {
                ZclConditionKind.BitsSet => (value & c.Value) == c.Value,
                ZclConditionKind.BitsEqual => (value >> c.Offset & (1L << c.Size) - 1) == c.Value,
                ZclConditionKind.Equal => value == c.Value,
                _ => value > c.Value,
            };
            if (so == c.Not) return false;
        }
        return true;
    }
}
