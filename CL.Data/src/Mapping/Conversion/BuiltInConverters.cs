using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CL.Data.Mapping.Conversion;

/// <summary>
/// How a C# type without a column type of its own is stored: the same on every database, through one of the stored types
/// that have one. Part of the locked contract (docs/libs/data/stored-types.md): a stored form here never changes.
/// </summary>
internal sealed class BuiltInConverter(Type model, Type store, DataType dataType, int size, object empty,
    Func<object, object> toStore, Func<object, object> fromStore) : ValueConverter
{
    public override Type ModelType => model;
    public override Type StoreType => store;
    public override DataType StoreDataType => dataType;

    /// <summary>The column's size when none is declared (0: the connection's default).</summary>
    public int Size => size;

    /// <summary>The stored form existing rows get when a required column is added (text or bytes); null leaves it to the provider.</summary>
    public object? EmptyValue => dataType is DataType.Int or DataType.BigInt or DataType.Real or DataType.Xml or DataType.Blob || empty is string { Length: 0 } ? null : empty;

    public override object? ToStoreObject(object value) => toStore(value);

    // An empty value is what a provider's own default for a new required column leaves.
    public override object? FromStoreObject(object value) => fromStore(value is "" || value is byte[] { Length: 0 } ? empty : value);

    /// <summary>The value as <see cref="ModelType"/> when C# compared it as another number (<c>x.Big == 5L</c>).</summary>
    public object Coerce(object value)
    {
        if (model.IsInstanceOfType(value)) return value;
        BigInteger whole;
        switch (value)
        {
            case sbyte or short or int or long: whole = Convert.ToInt64(value, CultureInfo.InvariantCulture); break;
            case byte or ushort or uint or ulong: whole = Convert.ToUInt64(value, CultureInfo.InvariantCulture); break;
            case Int128 i: whole = i; break;
            case UInt128 u: whole = u; break;
            case BigInteger b: whole = b; break;
            default: return value;
        }
        return model == typeof(BigInteger) ? whole : model == typeof(Int128) ? (Int128)whole : model == typeof(UInt128) ? (UInt128)whole
            : model == typeof(nint) ? (nint)whole : model == typeof(nuint) ? (nuint)whole : model == typeof(Half) ? (Half)whole : value;
    }

    /// <summary>True when a column of <paramref name="declared"/> can hold the stored form.</summary>
    public bool Fits(DataType declared) => declared == dataType || Kind(declared) == Kind(dataType) || (Kind(declared) == 't' && dataType is DataType.Json or DataType.Xml);

    /// <summary>True when the database can calculate with the stored form.</summary>
    public bool IsNumber => Kind(dataType) == 'n';

    private static char Kind(DataType type) => type switch
    {
        DataType.String or DataType.FixedString or DataType.Text => 't',
        DataType.Binary or DataType.FixedBinary or DataType.Blob => 'b',
        DataType.SmallInt or DataType.Int or DataType.BigInt or DataType.Real or DataType.Double or DataType.Decimal => 'n',
        DataType.Json => 'j',
        DataType.Xml => 'x',
        _ => '?',
    };
}

/// <summary>The built-in stored forms by C# type.</summary>
internal static class BuiltInConverters
{
    private static readonly Dictionary<Type, BuiltInConverter> Scalars = Create().ToDictionary(c => c.ModelType);
    private static readonly ConcurrentDictionary<Type, BuiltInConverter?> Json = new();

    // Types no driver takes as they are. The others (IPAddress, BigInteger, ...) some driver stores natively, so outside a
    // mapped column they are left to it.
    private static readonly HashSet<Type> NeverNative =
    [
        typeof(Half), typeof(Int128), typeof(UInt128), typeof(nint), typeof(nuint), typeof(Rune), typeof(Index), typeof(Range), typeof(Uri), typeof(Version),
        typeof(TimeZoneInfo), typeof(StringBuilder), typeof(MailAddress), typeof(Complex), typeof(Color),
    ];

    /// <summary>The converter for one value of <paramref name="type"/> (not a collection), if there is one.</summary>
    public static BuiltInConverter? Scalar(Type type) => Scalars.GetValueOrDefault(Nullable.GetUnderlyingType(type) ?? type);

    /// <summary>The converter for a value in raw SQL, whose column is not known.</summary>
    public static BuiltInConverter? Raw(Type type) => NeverNative.Contains(Nullable.GetUnderlyingType(type) ?? type) ? Scalar(type) : null;

    /// <summary>
    /// The converter for a property of <paramref name="type"/>: a scalar form, JSON for arrays, collections, dictionaries and
    /// tuples of simple values, and JSON for any type when <paramref name="json"/> is asked for.
    /// </summary>
    public static BuiltInConverter? Find(Type type, bool json = false)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!json && Scalar(type) is { } scalar) return scalar;
        if (!json && !JsonForm.IsSimpleCollection(type)) return null;
        return Json.GetOrAdd(type, JsonForm.Create);
    }

    private static BuiltInConverter Of<T, TStore>(DataType type, int size, TStore empty, Func<T, TStore> to, Func<TStore, T> from) where T : notnull where TStore : notnull =>
        new(typeof(T), typeof(TStore), type, size, empty, v => to((T)v), v => from((TStore)v));

    private static BuiltInConverter Text<T>(int size, string empty, Func<T, string> to, Func<string, T> from) where T : notnull => Of(DataType.String, size, empty, to, from);

    private static BuiltInConverter Bytes<T>(Func<T, byte[]> to, Func<byte[], T> from) where T : notnull => Of(DataType.Blob, 0, (byte[])[], to, from);

    private static IEnumerable<BuiltInConverter> Create()
    {
        var c = CultureInfo.InvariantCulture;

        // Numbers. The wide ones are bytes whose order is the order of the numbers, so filters and sorting are right.
        yield return Of<Half, float>(DataType.Real, 0, 0f, v => (float)v, v => (Half)v);
        yield return Of<nint, long>(DataType.BigInt, 0, 0L, v => v, v => checked((nint)v));
        yield return Of<nuint, ulong>(DataType.BigInt, 0, 0UL, v => v, v => checked((nuint)v));
        yield return Of<Int128, byte[]>(DataType.FixedBinary, 16, WideNumbers.Store(Int128.Zero), WideNumbers.Store, WideNumbers.ReadInt128);
        yield return Of<UInt128, byte[]>(DataType.FixedBinary, 16, WideNumbers.Store(UInt128.Zero), WideNumbers.Store, WideNumbers.ReadUInt128);
        yield return Of<BigInteger, byte[]>(DataType.Binary, 255, WideNumbers.Store(BigInteger.Zero), WideNumbers.Store, WideNumbers.ReadBigInteger);
        yield return Text<Complex>(64, "0;0", v => Join(v.Real, v.Imaginary), s => Split(s, double.Parse, 2) is var p ? new Complex(p[0], p[1]) : default);

        // Text.
        yield return Of<Rune, int>(DataType.Int, 0, 0, v => v.Value, v => new Rune(v));
        yield return Text<char[]>(0, "", v => new string(v), s => s.ToCharArray());
        yield return Text<StringBuilder>(0, "", v => v.ToString(), s => new StringBuilder(s));
        yield return Text<Memory<char>>(0, "", v => v.ToString(), s => s.ToCharArray());
        yield return Text<ReadOnlyMemory<char>>(0, "", v => v.ToString(), s => s.AsMemory());
        yield return Text<Uri>(2048, "", v => v.OriginalString, s => new Uri(s, UriKind.RelativeOrAbsolute));
        yield return Text<Version>(43, "0000000000.0000000000", StoreVersion, Version.Parse);
        yield return Text<CultureInfo>(100, "", v => v.Name, CultureInfo.GetCultureInfo);
        yield return Text<TimeZoneInfo>(100, "UTC", v => v.Id, TimeZoneInfo.FindSystemTimeZoneById);
        yield return Text<Encoding>(40, "utf-8", v => v.WebName, Encoding.GetEncoding);
        yield return Text<MailAddress>(320, "unknown@invalid", v => v.ToString(), s => new MailAddress(s));

        // Bytes.
        yield return Bytes<Memory<byte>>(v => v.ToArray(), v => v);
        yield return Bytes<ReadOnlyMemory<byte>>(v => v.ToArray(), v => v);
        yield return Bytes<ArraySegment<byte>>(v => v.Array is null ? [] : v.ToArray(), v => new ArraySegment<byte>(v));
        yield return Bytes<System.Collections.Immutable.ImmutableArray<byte>>(v => v.IsDefault ? [] : [.. v], v => [.. v]);
        yield return Bytes<BitArray>(StoreBits, ReadBits);
        yield return Of<BitVector32, int>(DataType.Int, 0, 0, v => v.Data, v => new BitVector32(v));

        // Network.
        yield return Text<IPAddress>(64, "0.0.0.0", v => v.ToString(), IPAddress.Parse);
        yield return Text<IPNetwork>(64, "0.0.0.0/0", v => v.ToString(), IPNetwork.Parse);
        yield return Text<IPEndPoint>(64, "0.0.0.0:0", v => v.ToString(), IPEndPoint.Parse);
        yield return Text<PhysicalAddress>(64, "", v => v.ToString(), PhysicalAddress.Parse);

        // Positions and shapes: numbers separated by semicolons.
        yield return Of<Index, int>(DataType.Int, 0, 0, StoreIndex, ReadIndex);
        yield return Text<Range>(32, "0;0", v => string.Create(c, $"{StoreIndex(v.Start)};{StoreIndex(v.End)}"),
            s => Split(s, int.Parse, 2) is var p ? new Range(ReadIndex(p[0]), ReadIndex(p[1])) : default);
        yield return Of<Color, int>(DataType.Int, 0, 0, v => v.ToArgb(), Color.FromArgb);
        yield return Text<Point>(64, "0;0", v => Join(v.X, v.Y), s => Split(s, int.Parse, 2) is var p ? new Point(p[0], p[1]) : default);
        yield return Text<PointF>(64, "0;0", v => Join(v.X, v.Y), s => Split(s, float.Parse, 2) is var p ? new PointF(p[0], p[1]) : default);
        yield return Text<Size>(64, "0;0", v => Join(v.Width, v.Height), s => Split(s, int.Parse, 2) is var p ? new Size(p[0], p[1]) : default);
        yield return Text<SizeF>(64, "0;0", v => Join(v.Width, v.Height), s => Split(s, float.Parse, 2) is var p ? new SizeF(p[0], p[1]) : default);
        yield return Text<Rectangle>(64, "0;0;0;0", v => Join(v.X, v.Y, v.Width, v.Height), s => Split(s, int.Parse, 4) is var p ? new Rectangle(p[0], p[1], p[2], p[3]) : default);
        yield return Text<RectangleF>(80, "0;0;0;0", v => Join(v.X, v.Y, v.Width, v.Height), s => Split(s, float.Parse, 4) is var p ? new RectangleF(p[0], p[1], p[2], p[3]) : default);
        yield return Text<Vector2>(64, "0;0", v => Join(v.X, v.Y), s => Split(s, float.Parse, 2) is var p ? new Vector2(p[0], p[1]) : default);
        yield return Text<Vector3>(64, "0;0;0", v => Join(v.X, v.Y, v.Z), s => Split(s, float.Parse, 3) is var p ? new Vector3(p[0], p[1], p[2]) : default);
        yield return Text<Vector4>(80, "0;0;0;0", v => Join(v.X, v.Y, v.Z, v.W), s => Split(s, float.Parse, 4) is var p ? new Vector4(p[0], p[1], p[2], p[3]) : default);
        yield return Text<Quaternion>(80, "0;0;0;0", v => Join(v.X, v.Y, v.Z, v.W), s => Split(s, float.Parse, 4) is var p ? new Quaternion(p[0], p[1], p[2], p[3]) : default);

        // Documents.
        yield return Of<XDocument, string>(DataType.Xml, 0, "", v => v.ToString(SaveOptions.DisableFormatting), s => s.Length == 0 ? new XDocument() : XDocument.Parse(s, LoadOptions.PreserveWhitespace));
        yield return Of<XElement, string>(DataType.Xml, 0, "", v => v.ToString(SaveOptions.DisableFormatting), s => s.Length == 0 ? new XElement("empty") : XElement.Parse(s, LoadOptions.PreserveWhitespace));
        yield return Of<XmlDocument, string>(DataType.Xml, 0, "", v => (v.DocumentElement?.OuterXml) ?? "", ReadXml);
    }

    private static string Join<T>(params ReadOnlySpan<T> values) where T : IFormattable
    {
        var text = new StringBuilder();
        foreach (var value in values)
        {
            if (text.Length > 0) text.Append(';');
            text.Append(value.ToString(null, CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }

    private static T[] Split<T>(string text, Func<string, IFormatProvider, T> parse, int count)
    {
        var parts = text.Split(';');
        if (parts.Length != count) throw new FormatException($"'{text}' does not hold {count} numbers.");
        return Array.ConvertAll(parts, p => parse(p, CultureInfo.InvariantCulture));
    }

    /// <summary>Each part padded to ten digits, so text order is version order; <c>1.2</c> and <c>1.2.0</c> stay different.</summary>
    private static string StoreVersion(Version v)
    {
        var parts = new List<int> { v.Major, v.Minor };
        if (v.Build >= 0) parts.Add(v.Build);
        if (v.Revision >= 0) parts.Add(v.Revision);
        return string.Join('.', parts.Select(p => p.ToString("D10", CultureInfo.InvariantCulture)));
    }

    private static int StoreIndex(Index index) => index.IsFromEnd ? ~index.Value : index.Value;
    private static Index ReadIndex(int value) => value < 0 ? new Index(~value, fromEnd: true) : new Index(value);

    private static byte[] StoreBits(BitArray bits)
    {
        var bytes = new byte[4 + (bits.Length + 7) / 8];
        BinaryPrimitives.WriteInt32BigEndian(bytes, bits.Length);
        bits.CopyTo(bytes, 4);
        // The unused bits of the last byte are not defined.
        if (bits.Length % 8 is > 0 and var used) bytes[^1] &= (byte)((1 << used) - 1);
        return bytes;
    }

    private static BitArray ReadBits(byte[] bytes) =>
        bytes.Length < 4 ? new BitArray(0) : new BitArray(bytes[4..]) { Length = BinaryPrimitives.ReadInt32BigEndian(bytes) };

    private static XmlDocument ReadXml(string text)
    {
        var document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        if (text.Length > 0) document.LoadXml(text);
        return document;
    }
}

/// <summary>Whole numbers wider than 64 bits as bytes that sort like the numbers.</summary>
internal static class WideNumbers
{
    private const uint Zero = 0x80000000;

    /// <summary>Big-endian with the sign bit turned over, so negative numbers come first.</summary>
    public static byte[] Store(Int128 value) => Store((UInt128)value ^ UInt128.One << 127);

    public static byte[] Store(UInt128 value)
    {
        var bytes = new byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, value);
        return bytes;
    }

    public static Int128 ReadInt128(byte[] bytes) => (Int128)(ReadUInt128(bytes) ^ UInt128.One << 127);

    public static UInt128 ReadUInt128(byte[] bytes) => bytes.Length == 16 ? BinaryPrimitives.ReadUInt128BigEndian(bytes)
        : throw new FormatException($"A 128-bit number is stored in 16 bytes, not {bytes.Length}.");

    /// <summary>
    /// Four bytes (80000000 plus the number of digits' bytes, minus it for a negative number), then the absolute value
    /// big-endian; its bits are turned over for a negative number.
    /// </summary>
    public static byte[] Store(BigInteger value)
    {
        var digits = value.IsZero ? [] : BigInteger.Abs(value).ToByteArray(isUnsigned: true, isBigEndian: true);
        var bytes = new byte[4 + digits.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value.Sign < 0 ? Zero - (uint)digits.Length : Zero + (uint)digits.Length);
        for (var i = 0; i < digits.Length; i++) bytes[4 + i] = value.Sign < 0 ? (byte)~digits[i] : digits[i];
        return bytes;
    }

    public static BigInteger ReadBigInteger(byte[] bytes)
    {
        // SQL Server may cut zeros off the end of a varbinary (zero, 80000000, becomes 80).
        if (bytes.Length < 4) Array.Resize(ref bytes, 4);
        var header = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var negative = header < Zero;
        var digits = bytes[4..];
        var length = negative ? Zero - header : header - Zero;
        // Cut zeros again; the length tells how many there were.
        if (!negative && digits.Length < length && length <= 1 << 20) Array.Resize(ref digits, (int)length);
        if (digits.Length != length) throw new FormatException("The bytes hold no whole number.");
        if (negative) for (var i = 0; i < digits.Length; i++) digits[i] = (byte)~digits[i];
        var value = new BigInteger(digits, isUnsigned: true, isBigEndian: true);
        return negative ? -value : value;
    }
}
