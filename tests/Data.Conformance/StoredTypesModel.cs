using System.Collections;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using CL.Data;
using CL.Data.Mapping.Conversion;

namespace Data.Conformance;

/// <summary>A one-value table of <see cref="StoredTypesConformance"/>: the value as a required and as a nullable column.</summary>
public interface IStoredCell<TValue, TNullable>
{
    int Id { get; set; }
    TValue Value { get; set; }
    TNullable Optional { get; set; }
}

public enum LockInt { A = 1, B = 2 }
public enum LockByte : byte { Z = 200 }
public enum LockSByte : sbyte { Neg = -5 }
public enum LockShort : short { Neg = -300 }
public enum LockUShort : ushort { Big = 60000 }
public enum LockUInt : uint { Big = 4000000000 }
public enum LockLong : long { Big = 5000000000 }
[Flags] public enum LockFlags { X = 1, Y = 2 }

public readonly record struct LockLongId(long Value) : IDataValue<LockLongId, long>
{
    public static LockLongId FromStore(long value) => new(value);
    public long ToStore() => Value;
}

public readonly record struct LockGuidId(Guid Value) : IDataValue<LockGuidId, Guid>
{
    public static LockGuidId FromStore(Guid value) => new(value);
    public Guid ToStore() => Value;
}

[Table(Name = "lock_1")]
public partial class LockCell1 : IStoredCell<bool, bool?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public bool Value { get; set; } = default!;
    public bool? Optional { get; set; }
}

[Table(Name = "lock_2")]
public partial class LockCell2 : IStoredCell<byte, byte?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public byte Value { get; set; } = default!;
    public byte? Optional { get; set; }
}

[Table(Name = "lock_3")]
public partial class LockCell3 : IStoredCell<sbyte, sbyte?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public sbyte Value { get; set; } = default!;
    public sbyte? Optional { get; set; }
}

[Table(Name = "lock_4")]
public partial class LockCell4 : IStoredCell<short, short?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public short Value { get; set; } = default!;
    public short? Optional { get; set; }
}

[Table(Name = "lock_5")]
public partial class LockCell5 : IStoredCell<ushort, ushort?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ushort Value { get; set; } = default!;
    public ushort? Optional { get; set; }
}

[Table(Name = "lock_6")]
public partial class LockCell6 : IStoredCell<int, int?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public int Value { get; set; } = default!;
    public int? Optional { get; set; }
}

[Table(Name = "lock_7")]
public partial class LockCell7 : IStoredCell<uint, uint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public uint Value { get; set; } = default!;
    public uint? Optional { get; set; }
}

[Table(Name = "lock_8")]
public partial class LockCell8 : IStoredCell<long, long?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public long Value { get; set; } = default!;
    public long? Optional { get; set; }
}

[Table(Name = "lock_9")]
public partial class LockCell9 : IStoredCell<ulong, ulong?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ulong Value { get; set; } = default!;
    public ulong? Optional { get; set; }
}

[Table(Name = "lock_10")]
public partial class LockCell10 : IStoredCell<sbyte, sbyte?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.SmallInt)] public sbyte Value { get; set; } = default!;
    [Column(DataType = DataType.SmallInt)] public sbyte? Optional { get; set; }
}

[Table(Name = "lock_11")]
public partial class LockCell11 : IStoredCell<ushort, ushort?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Int)] public ushort Value { get; set; } = default!;
    [Column(DataType = DataType.Int)] public ushort? Optional { get; set; }
}

[Table(Name = "lock_12")]
public partial class LockCell12 : IStoredCell<uint, uint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.BigInt)] public uint Value { get; set; } = default!;
    [Column(DataType = DataType.BigInt)] public uint? Optional { get; set; }
}

[Table(Name = "lock_13")]
public partial class LockCell13 : IStoredCell<ulong, ulong?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Decimal,Precision = 20,Scale = 0)] public ulong Value { get; set; } = default!;
    [Column(DataType = DataType.Decimal,Precision = 20,Scale = 0)] public ulong? Optional { get; set; }
}

[Table(Name = "lock_14")]
public partial class LockCell14 : IStoredCell<ushort, ushort?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Unsigned = true)] public ushort Value { get; set; } = default!;
    [MySqlColumn(Unsigned = true)] public ushort? Optional { get; set; }
}

[Table(Name = "lock_15")]
public partial class LockCell15 : IStoredCell<uint, uint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Unsigned = true)] public uint Value { get; set; } = default!;
    [MySqlColumn(Unsigned = true)] public uint? Optional { get; set; }
}

[Table(Name = "lock_16")]
public partial class LockCell16 : IStoredCell<ulong, ulong?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Unsigned = true)] public ulong Value { get; set; } = default!;
    [MySqlColumn(Unsigned = true)] public ulong? Optional { get; set; }
}

[Table(Name = "lock_17")]
public partial class LockCell17 : IStoredCell<decimal, decimal?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public decimal Value { get; set; } = default!;
    public decimal? Optional { get; set; }
}

[Table(Name = "lock_18")]
public partial class LockCell18 : IStoredCell<decimal, decimal?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 38,Scale = 10)] public decimal Value { get; set; } = default!;
    [Column(Precision = 38,Scale = 10)] public decimal? Optional { get; set; }
}

[Table(Name = "lock_19")]
public partial class LockCell19 : IStoredCell<decimal, decimal?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 10,Scale = 0)] public decimal Value { get; set; } = default!;
    [Column(Precision = 10,Scale = 0)] public decimal? Optional { get; set; }
}

[Table(Name = "lock_20")]
public partial class LockCell20 : IStoredCell<float, float?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public float Value { get; set; } = default!;
    public float? Optional { get; set; }
}

[Table(Name = "lock_21")]
public partial class LockCell21 : IStoredCell<double, double?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public double Value { get; set; } = default!;
    public double? Optional { get; set; }
}

[Table(Name = "lock_22")]
public partial class LockCell22 : IStoredCell<char, char?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public char Value { get; set; } = default!;
    public char? Optional { get; set; }
}

[Table(Name = "lock_23")]
public partial class LockCell23 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Size = -1)] public string Value { get; set; } = default!;
    [Column(Size = -1)] public string? Optional { get; set; }
}

[Table(Name = "lock_24")]
public partial class LockCell24 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Text)] public string Value { get; set; } = default!;
    [Column(DataType = DataType.Text)] public string? Optional { get; set; }
}

[Table(Name = "lock_25")]
public partial class LockCell25 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.FixedString,Size = 4)] public string Value { get; set; } = default!;
    [Column(DataType = DataType.FixedString,Size = 4)] public string? Optional { get; set; }
}

[Table(Name = "lock_26")]
public partial class LockCell26 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Json)] public string Value { get; set; } = default!;
    [Column(DataType = DataType.Json)] public string? Optional { get; set; }
}

[Table(Name = "lock_27")]
public partial class LockCell27 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Xml)] public string Value { get; set; } = default!;
    [Column(DataType = DataType.Xml)] public string? Optional { get; set; }
}

[Table(Name = "lock_28")]
public partial class LockCell28 : IStoredCell<byte[], byte[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public byte[] Value { get; set; } = default!;
    public byte[]? Optional { get; set; }
}

[Table(Name = "lock_29")]
public partial class LockCell29 : IStoredCell<byte[], byte[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Binary,Size = 16)] public byte[] Value { get; set; } = default!;
    [Column(DataType = DataType.Binary,Size = 16)] public byte[]? Optional { get; set; }
}

[Table(Name = "lock_30")]
public partial class LockCell30 : IStoredCell<byte[], byte[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.FixedBinary,Size = 4)] public byte[] Value { get; set; } = default!;
    [Column(DataType = DataType.FixedBinary,Size = 4)] public byte[]? Optional { get; set; }
}

[Table(Name = "lock_31")]
public partial class LockCell31 : IStoredCell<Guid, Guid?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Guid Value { get; set; } = default!;
    public Guid? Optional { get; set; }
}

[Table(Name = "lock_32")]
public partial class LockCell32 : IStoredCell<DateOnly, DateOnly?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public DateOnly Value { get; set; } = default!;
    public DateOnly? Optional { get; set; }
}

[Table(Name = "lock_33")]
public partial class LockCell33 : IStoredCell<TimeOnly, TimeOnly?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 0)] public TimeOnly Value { get; set; } = default!;
    [Column(Precision = 0)] public TimeOnly? Optional { get; set; }
}

[Table(Name = "lock_34")]
public partial class LockCell34 : IStoredCell<TimeSpan, TimeSpan?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public TimeSpan Value { get; set; } = default!;
    public TimeSpan? Optional { get; set; }
}

[Table(Name = "lock_35")]
public partial class LockCell35 : IStoredCell<TimeSpan, TimeSpan?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(TimeSpanTicksConverter))] public TimeSpan Value { get; set; } = default!;
    [Column(Converter = typeof(TimeSpanTicksConverter))] public TimeSpan? Optional { get; set; }
}

[Table(Name = "lock_36")]
public partial class LockCell36 : IStoredCell<DateTime, DateTime?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 0)] public DateTime Value { get; set; } = default!;
    [Column(Precision = 0)] public DateTime? Optional { get; set; }
}

[Table(Name = "lock_37")]
public partial class LockCell37 : IStoredCell<DateTime, DateTime?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 3)] public DateTime Value { get; set; } = default!;
    [Column(Precision = 3)] public DateTime? Optional { get; set; }
}

[Table(Name = "lock_38")]
public partial class LockCell38 : IStoredCell<DateTimeOffset, DateTimeOffset?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public DateTimeOffset Value { get; set; } = default!;
    public DateTimeOffset? Optional { get; set; }
}

[Table(Name = "lock_39")]
public partial class LockCell39 : IStoredCell<DateTimeOffset, DateTimeOffset?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 3)] public DateTimeOffset Value { get; set; } = default!;
    [Column(Precision = 3)] public DateTimeOffset? Optional { get; set; }
}

[Table(Name = "lock_40")]
public partial class LockCell40 : IStoredCell<DateTimeOffset, DateTimeOffset?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "timestamp")] public DateTimeOffset Value { get; set; } = default!;
    [PostgresColumn(Type = "timestamp")] public DateTimeOffset? Optional { get; set; }
}

[Table(Name = "lock_41")]
public partial class LockCell41 : IStoredCell<LockInt, LockInt?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockInt Value { get; set; } = default!;
    public LockInt? Optional { get; set; }
}

[Table(Name = "lock_42")]
public partial class LockCell42 : IStoredCell<LockByte, LockByte?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockByte Value { get; set; } = default!;
    public LockByte? Optional { get; set; }
}

[Table(Name = "lock_43")]
public partial class LockCell43 : IStoredCell<LockSByte, LockSByte?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockSByte Value { get; set; } = default!;
    public LockSByte? Optional { get; set; }
}

[Table(Name = "lock_44")]
public partial class LockCell44 : IStoredCell<LockShort, LockShort?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockShort Value { get; set; } = default!;
    public LockShort? Optional { get; set; }
}

[Table(Name = "lock_45")]
public partial class LockCell45 : IStoredCell<LockUShort, LockUShort?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockUShort Value { get; set; } = default!;
    public LockUShort? Optional { get; set; }
}

[Table(Name = "lock_46")]
public partial class LockCell46 : IStoredCell<LockUInt, LockUInt?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockUInt Value { get; set; } = default!;
    public LockUInt? Optional { get; set; }
}

[Table(Name = "lock_47")]
public partial class LockCell47 : IStoredCell<LockLong, LockLong?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public LockLong Value { get; set; } = default!;
    public LockLong? Optional { get; set; }
}

[Table(Name = "lock_48")]
public partial class LockCell48 : IStoredCell<LockInt, LockInt?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(EnumToStringConverter<LockInt>))] public LockInt Value { get; set; } = default!;
    [Column(Converter = typeof(EnumToStringConverter<LockInt>))] public LockInt? Optional { get; set; }
}

[Table(Name = "lock_49")]
public partial class LockCell49 : IStoredCell<LockFlags, LockFlags?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(EnumToStringConverter<LockFlags>))] public LockFlags Value { get; set; } = default!;
    [Column(Converter = typeof(EnumToStringConverter<LockFlags>))] public LockFlags? Optional { get; set; }
}

[Table(Name = "lock_50")]
public partial class LockCell50 : IStoredCell<LockLongId, LockLongId?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(DataValueConverter<LockLongId,long>))] public LockLongId Value { get; set; } = default!;
    [Column(Converter = typeof(DataValueConverter<LockLongId,long>))] public LockLongId? Optional { get; set; }
}

[Table(Name = "lock_51")]
public partial class LockCell51 : IStoredCell<LockGuidId, LockGuidId?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(DataValueConverter<LockGuidId,Guid>))] public LockGuidId Value { get; set; } = default!;
    [Column(Converter = typeof(DataValueConverter<LockGuidId,Guid>))] public LockGuidId? Optional { get; set; }
}

[Table(Name = "lock_52")]
public partial class LockCell52 : IStoredCell<int[], int[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "integer[]")] public int[] Value { get; set; } = default!;
    [PostgresColumn(Type = "integer[]")] public int[]? Optional { get; set; }
}

[Table(Name = "lock_53")]
public partial class LockCell53 : IStoredCell<string[], string[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "text[]")] public string[] Value { get; set; } = default!;
    [PostgresColumn(Type = "text[]")] public string[]? Optional { get; set; }
}

[Table(Name = "lock_54")]
public partial class LockCell54 : IStoredCell<string, string?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public string Value { get; set; } = default!;
    public string? Optional { get; set; }
}

[Table(Name = "lock_55")]
public partial class LockCell55 : IStoredCell<Guid, Guid?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Converter = typeof(GuidToStringConverter),DataType = DataType.FixedString,Size = 36)] public Guid Value { get; set; } = default!;
    [Column(Converter = typeof(GuidToStringConverter),DataType = DataType.FixedString,Size = 36)] public Guid? Optional { get; set; }
}

[Table(Name = "lock_56")]
public partial class LockCell56 : IStoredCell<TimeOnly, TimeOnly?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public TimeOnly Value { get; set; } = default!;
    public TimeOnly? Optional { get; set; }
}

[Table(Name = "lock_57")]
public partial class LockCell57 : IStoredCell<DateTime, DateTime?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public DateTime Value { get; set; } = default!;
    public DateTime? Optional { get; set; }
}

[Table(Name = "lock_58")]
public partial class LockCell58 : IStoredCell<DateTime, DateTime?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "timestamp")] public DateTime Value { get; set; } = default!;
    [PostgresColumn(Type = "timestamp")] public DateTime? Optional { get; set; }
}

[Table(Name = "lock_59")]
public partial class LockCell59 : IStoredCell<TimeSpan, TimeSpan?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public TimeSpan Value { get; set; } = default!;
    public TimeSpan? Optional { get; set; }
}

public sealed class LockAddress
{
    public string City { get; set; } = "";
    public int Zip { get; set; }
    public override string ToString() => $"{City} {Zip}";
}

public sealed record LockMoney(decimal Amount, string Currency);

[Table(Name = "lock_60")]
public partial class LockCell60 : IStoredCell<Half, Half?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Half Value { get; set; } = default!;
    public Half? Optional { get; set; }
}

[Table(Name = "lock_61")]
public partial class LockCell61 : IStoredCell<Int128, Int128?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Int128 Value { get; set; } = default!;
    public Int128? Optional { get; set; }
}

[Table(Name = "lock_62")]
public partial class LockCell62 : IStoredCell<UInt128, UInt128?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public UInt128 Value { get; set; } = default!;
    public UInt128? Optional { get; set; }
}

[Table(Name = "lock_63")]
public partial class LockCell63 : IStoredCell<BigInteger, BigInteger?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public BigInteger Value { get; set; } = default!;
    public BigInteger? Optional { get; set; }
}

[Table(Name = "lock_64")]
public partial class LockCell64 : IStoredCell<nint, nint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public nint Value { get; set; } = default!;
    public nint? Optional { get; set; }
}

[Table(Name = "lock_65")]
public partial class LockCell65 : IStoredCell<nuint, nuint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public nuint Value { get; set; } = default!;
    public nuint? Optional { get; set; }
}

[Table(Name = "lock_66")]
public partial class LockCell66 : IStoredCell<Complex, Complex?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Complex Value { get; set; } = default!;
    public Complex? Optional { get; set; }
}

[Table(Name = "lock_67")]
public partial class LockCell67 : IStoredCell<Rune, Rune?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Rune Value { get; set; } = default!;
    public Rune? Optional { get; set; }
}

[Table(Name = "lock_68")]
public partial class LockCell68 : IStoredCell<char[], char[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public char[] Value { get; set; } = default!;
    public char[]? Optional { get; set; }
}

[Table(Name = "lock_69")]
public partial class LockCell69 : IStoredCell<StringBuilder, StringBuilder?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public StringBuilder Value { get; set; } = default!;
    public StringBuilder? Optional { get; set; }
}

[Table(Name = "lock_70")]
public partial class LockCell70 : IStoredCell<ReadOnlyMemory<char>, ReadOnlyMemory<char>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ReadOnlyMemory<char> Value { get; set; } = default!;
    public ReadOnlyMemory<char>? Optional { get; set; }
}

[Table(Name = "lock_71")]
public partial class LockCell71 : IStoredCell<Uri, Uri?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Uri Value { get; set; } = default!;
    public Uri? Optional { get; set; }
}

[Table(Name = "lock_72")]
public partial class LockCell72 : IStoredCell<Version, Version?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Version Value { get; set; } = default!;
    public Version? Optional { get; set; }
}

[Table(Name = "lock_73")]
public partial class LockCell73 : IStoredCell<CultureInfo, CultureInfo?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public CultureInfo Value { get; set; } = default!;
    public CultureInfo? Optional { get; set; }
}

[Table(Name = "lock_74")]
public partial class LockCell74 : IStoredCell<TimeZoneInfo, TimeZoneInfo?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public TimeZoneInfo Value { get; set; } = default!;
    public TimeZoneInfo? Optional { get; set; }
}

[Table(Name = "lock_75")]
public partial class LockCell75 : IStoredCell<Encoding, Encoding?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Encoding Value { get; set; } = default!;
    public Encoding? Optional { get; set; }
}

[Table(Name = "lock_76")]
public partial class LockCell76 : IStoredCell<MailAddress, MailAddress?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public MailAddress Value { get; set; } = default!;
    public MailAddress? Optional { get; set; }
}

[Table(Name = "lock_77")]
public partial class LockCell77 : IStoredCell<Memory<byte>, Memory<byte>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Memory<byte> Value { get; set; } = default!;
    public Memory<byte>? Optional { get; set; }
}

[Table(Name = "lock_78")]
public partial class LockCell78 : IStoredCell<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ReadOnlyMemory<byte> Value { get; set; } = default!;
    public ReadOnlyMemory<byte>? Optional { get; set; }
}

[Table(Name = "lock_79")]
public partial class LockCell79 : IStoredCell<ArraySegment<byte>, ArraySegment<byte>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ArraySegment<byte> Value { get; set; } = default!;
    public ArraySegment<byte>? Optional { get; set; }
}

[Table(Name = "lock_80")]
public partial class LockCell80 : IStoredCell<ImmutableArray<byte>, ImmutableArray<byte>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ImmutableArray<byte> Value { get; set; } = default!;
    public ImmutableArray<byte>? Optional { get; set; }
}

[Table(Name = "lock_81")]
public partial class LockCell81 : IStoredCell<BitArray, BitArray?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public BitArray Value { get; set; } = default!;
    public BitArray? Optional { get; set; }
}

[Table(Name = "lock_82")]
public partial class LockCell82 : IStoredCell<BitVector32, BitVector32?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public BitVector32 Value { get; set; } = default!;
    public BitVector32? Optional { get; set; }
}

[Table(Name = "lock_83")]
public partial class LockCell83 : IStoredCell<IPAddress, IPAddress?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public IPAddress Value { get; set; } = default!;
    public IPAddress? Optional { get; set; }
}

[Table(Name = "lock_84")]
public partial class LockCell84 : IStoredCell<IPNetwork, IPNetwork?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public IPNetwork Value { get; set; } = default!;
    public IPNetwork? Optional { get; set; }
}

[Table(Name = "lock_85")]
public partial class LockCell85 : IStoredCell<IPEndPoint, IPEndPoint?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public IPEndPoint Value { get; set; } = default!;
    public IPEndPoint? Optional { get; set; }
}

[Table(Name = "lock_86")]
public partial class LockCell86 : IStoredCell<PhysicalAddress, PhysicalAddress?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public PhysicalAddress Value { get; set; } = default!;
    public PhysicalAddress? Optional { get; set; }
}

[Table(Name = "lock_87")]
public partial class LockCell87 : IStoredCell<Index, Index?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Index Value { get; set; } = default!;
    public Index? Optional { get; set; }
}

[Table(Name = "lock_88")]
public partial class LockCell88 : IStoredCell<Range, Range?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Range Value { get; set; } = default!;
    public Range? Optional { get; set; }
}

[Table(Name = "lock_89")]
public partial class LockCell89 : IStoredCell<Color, Color?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Color Value { get; set; } = default!;
    public Color? Optional { get; set; }
}

[Table(Name = "lock_90")]
public partial class LockCell90 : IStoredCell<Point, Point?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Point Value { get; set; } = default!;
    public Point? Optional { get; set; }
}

[Table(Name = "lock_91")]
public partial class LockCell91 : IStoredCell<PointF, PointF?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public PointF Value { get; set; } = default!;
    public PointF? Optional { get; set; }
}

[Table(Name = "lock_92")]
public partial class LockCell92 : IStoredCell<Size, Size?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Size Value { get; set; } = default!;
    public Size? Optional { get; set; }
}

[Table(Name = "lock_93")]
public partial class LockCell93 : IStoredCell<SizeF, SizeF?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public SizeF Value { get; set; } = default!;
    public SizeF? Optional { get; set; }
}

[Table(Name = "lock_94")]
public partial class LockCell94 : IStoredCell<Rectangle, Rectangle?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Rectangle Value { get; set; } = default!;
    public Rectangle? Optional { get; set; }
}

[Table(Name = "lock_95")]
public partial class LockCell95 : IStoredCell<RectangleF, RectangleF?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public RectangleF Value { get; set; } = default!;
    public RectangleF? Optional { get; set; }
}

[Table(Name = "lock_96")]
public partial class LockCell96 : IStoredCell<Vector2, Vector2?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Vector2 Value { get; set; } = default!;
    public Vector2? Optional { get; set; }
}

[Table(Name = "lock_97")]
public partial class LockCell97 : IStoredCell<Vector3, Vector3?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Vector3 Value { get; set; } = default!;
    public Vector3? Optional { get; set; }
}

[Table(Name = "lock_98")]
public partial class LockCell98 : IStoredCell<Vector4, Vector4?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Vector4 Value { get; set; } = default!;
    public Vector4? Optional { get; set; }
}

[Table(Name = "lock_99")]
public partial class LockCell99 : IStoredCell<Quaternion, Quaternion?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Quaternion Value { get; set; } = default!;
    public Quaternion? Optional { get; set; }
}

[Table(Name = "lock_100")]
public partial class LockCell100 : IStoredCell<XDocument, XDocument?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public XDocument Value { get; set; } = default!;
    public XDocument? Optional { get; set; }
}

[Table(Name = "lock_101")]
public partial class LockCell101 : IStoredCell<XElement, XElement?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public XElement Value { get; set; } = default!;
    public XElement? Optional { get; set; }
}

[Table(Name = "lock_102")]
public partial class LockCell102 : IStoredCell<XmlDocument, XmlDocument?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public XmlDocument Value { get; set; } = default!;
    public XmlDocument? Optional { get; set; }
}

[Table(Name = "lock_103")]
public partial class LockCell103 : IStoredCell<JsonDocument, JsonDocument?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public JsonDocument Value { get; set; } = default!;
    public JsonDocument? Optional { get; set; }
}

[Table(Name = "lock_104")]
public partial class LockCell104 : IStoredCell<JsonElement, JsonElement?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public JsonElement Value { get; set; } = default!;
    public JsonElement? Optional { get; set; }
}

[Table(Name = "lock_105")]
public partial class LockCell105 : IStoredCell<JsonNode, JsonNode?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public JsonNode Value { get; set; } = default!;
    public JsonNode? Optional { get; set; }
}

[Table(Name = "lock_106")]
public partial class LockCell106 : IStoredCell<JsonObject, JsonObject?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public JsonObject Value { get; set; } = default!;
    public JsonObject? Optional { get; set; }
}

[Table(Name = "lock_107")]
public partial class LockCell107 : IStoredCell<JsonArray, JsonArray?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public JsonArray Value { get; set; } = default!;
    public JsonArray? Optional { get; set; }
}

[Table(Name = "lock_108")]
public partial class LockCell108 : IStoredCell<int[], int[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public int[] Value { get; set; } = default!;
    public int[]? Optional { get; set; }
}

[Table(Name = "lock_109")]
public partial class LockCell109 : IStoredCell<string[], string[]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public string[] Value { get; set; } = default!;
    public string[]? Optional { get; set; }
}

[Table(Name = "lock_110")]
public partial class LockCell110 : IStoredCell<int[][], int[][]?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public int[][] Value { get; set; } = default!;
    public int[][]? Optional { get; set; }
}

[Table(Name = "lock_111")]
public partial class LockCell111 : IStoredCell<List<int>, List<int>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<int> Value { get; set; } = default!;
    public List<int>? Optional { get; set; }
}

[Table(Name = "lock_112")]
public partial class LockCell112 : IStoredCell<List<int?>, List<int?>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<int?> Value { get; set; } = default!;
    public List<int?>? Optional { get; set; }
}

[Table(Name = "lock_113")]
public partial class LockCell113 : IStoredCell<List<decimal>, List<decimal>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<decimal> Value { get; set; } = default!;
    public List<decimal>? Optional { get; set; }
}

[Table(Name = "lock_114")]
public partial class LockCell114 : IStoredCell<List<Int128>, List<Int128>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<Int128> Value { get; set; } = default!;
    public List<Int128>? Optional { get; set; }
}

[Table(Name = "lock_115")]
public partial class LockCell115 : IStoredCell<List<double>, List<double>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<double> Value { get; set; } = default!;
    public List<double>? Optional { get; set; }
}

[Table(Name = "lock_116")]
public partial class LockCell116 : IStoredCell<List<Guid>, List<Guid>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<Guid> Value { get; set; } = default!;
    public List<Guid>? Optional { get; set; }
}

[Table(Name = "lock_117")]
public partial class LockCell117 : IStoredCell<List<DateTime>, List<DateTime>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<DateTime> Value { get; set; } = default!;
    public List<DateTime>? Optional { get; set; }
}

[Table(Name = "lock_118")]
public partial class LockCell118 : IStoredCell<List<DateTimeOffset>, List<DateTimeOffset>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<DateTimeOffset> Value { get; set; } = default!;
    public List<DateTimeOffset>? Optional { get; set; }
}

[Table(Name = "lock_119")]
public partial class LockCell119 : IStoredCell<List<TimeSpan>, List<TimeSpan>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<TimeSpan> Value { get; set; } = default!;
    public List<TimeSpan>? Optional { get; set; }
}

[Table(Name = "lock_120")]
public partial class LockCell120 : IStoredCell<List<LockInt>, List<LockInt>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public List<LockInt> Value { get; set; } = default!;
    public List<LockInt>? Optional { get; set; }
}

[Table(Name = "lock_121")]
public partial class LockCell121 : IStoredCell<IReadOnlyList<string>, IReadOnlyList<string>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public IReadOnlyList<string> Value { get; set; } = default!;
    public IReadOnlyList<string>? Optional { get; set; }
}

[Table(Name = "lock_122")]
public partial class LockCell122 : IStoredCell<HashSet<string>, HashSet<string>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public HashSet<string> Value { get; set; } = default!;
    public HashSet<string>? Optional { get; set; }
}

[Table(Name = "lock_123")]
public partial class LockCell123 : IStoredCell<ImmutableArray<int>, ImmutableArray<int>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public ImmutableArray<int> Value { get; set; } = default!;
    public ImmutableArray<int>? Optional { get; set; }
}

[Table(Name = "lock_124")]
public partial class LockCell124 : IStoredCell<Dictionary<string, int>, Dictionary<string, int>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Dictionary<string, int> Value { get; set; } = default!;
    public Dictionary<string, int>? Optional { get; set; }
}

[Table(Name = "lock_125")]
public partial class LockCell125 : IStoredCell<Dictionary<int, string>, Dictionary<int, string>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Dictionary<int, string> Value { get; set; } = default!;
    public Dictionary<int, string>? Optional { get; set; }
}

[Table(Name = "lock_126")]
public partial class LockCell126 : IStoredCell<Dictionary<string, List<int>>, Dictionary<string, List<int>>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public Dictionary<string, List<int>> Value { get; set; } = default!;
    public Dictionary<string, List<int>>? Optional { get; set; }
}

[Table(Name = "lock_127")]
public partial class LockCell127 : IStoredCell<(int, string), (int, string)?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public (int, string) Value { get; set; } = default!;
    public (int, string)? Optional { get; set; }
}

[Table(Name = "lock_128")]
public partial class LockCell128 : IStoredCell<KeyValuePair<string, int>, KeyValuePair<string, int>?>
{
    [Column(Primary = true)] public int Id { get; set; }
    public KeyValuePair<string, int> Value { get; set; } = default!;
    public KeyValuePair<string, int>? Optional { get; set; }
}

[Table(Name = "lock_129")]
public partial class LockCell129 : IStoredCell<LockAddress, LockAddress?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Json)] public LockAddress Value { get; set; } = default!;
    [Column(DataType = DataType.Json)] public LockAddress? Optional { get; set; }
}

[Table(Name = "lock_130")]
public partial class LockCell130 : IStoredCell<LockMoney, LockMoney?>
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(DataType = DataType.Json)] public LockMoney Value { get; set; } = default!;
    [Column(DataType = DataType.Json)] public LockMoney? Optional { get; set; }
}
