using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CL.Common.Hashing;

namespace CL.Data.Caching;

/// <summary>The hash of a command's SQL text and kind, kept with the text so it is computed once for SQL that is reused.</summary>
internal sealed class SqlKey(string sql, UInt128 hash)
{
    /// <summary>The text the hash was computed from. A command whose SQL is another string (an interceptor rewrote it) does not use this key.</summary>
    public string Sql { get; } = sql;

    /// <summary>Hash of the text.</summary>
    public UInt128 Hash { get; } = hash;

    public static SqlKey Of(string sql) => new(sql, HashOf(sql));

    public static UInt128 HashOf(string sql) => FastHash.XxHash128(sql.AsSpan());
}

/// <summary>
/// Builds a result-cache key as bytes (on the stack for ordinary commands) and hashes them once. Every value is written
/// with a type tag, and variable-length values with their length, so two different parameter lists never produce the
/// same bytes: <c>1</c> and <c>1L</c>, <c>"1"</c> and <c>1</c>, <c>["a", "b"]</c> and <c>["a,b"]</c> all differ.
/// </summary>
internal ref struct CacheKeyWriter
{
    private static long _unkeyed;

    private enum Tag : byte
    {
        Null = 1, Bytes, String, DateTimeOffset, DateTime, TimeOnly, DateOnly, TimeSpan, Boolean, Byte, SByte, Int16, UInt16,
        Int32, UInt32, Int64, UInt64, Single, Double, Decimal, Guid, Char, Formatted, Sequence, SequenceItem, SequenceEnd,
        Other, Parameter, Policy, ReadPreference,
    }

    private Span<byte> _buffer;
    private byte[]? _rented;
    private int _length;

    public CacheKeyWriter(Span<byte> initial)
    {
        _buffer = initial;
        _rented = null;
        _length = 0;
    }

    /// <summary>The key of everything written.</summary>
    public readonly UInt128 Hash() => FastHash.XxHash128(_buffer[.._length]);

    internal readonly ResultCacheKey Finish(CacheHashAlgorithm algorithm, out byte[]? rented)
    {
        rented = null;
        if (algorithm != CacheHashAlgorithm.XxHash3_64)
            return ResultCacheKey.Create(algorithm, _buffer[.._length]);

        // Only a miss keeps its own copy. A warm probe borrows this array until dictionary equality has finished.
        rented = ArrayPool<byte>.Shared.Rent(_length);
        _buffer[.._length].CopyTo(rented);
        return new(FastHash.XxHash3(_buffer[.._length]), Algorithm: algorithm, Verification: rented.AsMemory(0, _length));
    }

    /// <summary>Returns a rented buffer (keys longer than the caller's stack space).</summary>
    public void Dispose()
    {
        if (_rented is { } rented)
        {
            _rented = null;
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // ── Parts of a command key ──────────────────────────────────────────────

    public void WriteInt32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), value);
    }

    public void WriteUInt128(UInt128 value)
    {
        BinaryPrimitives.WriteUInt128LittleEndian(Reserve(16), value);
    }

    public void WriteReadPreference(int preference)
    {
        Write(Tag.ReadPreference);
        WriteInt32(preference);
    }

    /// <summary>Starts the next parameter (so a list of parameters cannot be read as one sequence value or the reverse).</summary>
    public void BeginParameter() => Write(Tag.Parameter);

    /// <summary>The freshness settings of a non-default <paramref name="policy"/>; nothing for the default one.</summary>
    public void WritePolicy(CachePolicy policy)
    {
        // IdleRefreshes only matters with a refresh, so a policy without these settings is the default one.
        if (policy.InvalidateOnWrite && policy.Ttl is null && !policy.Sliding && policy.Refresh is null && policy.Tags.Count == 0
            && !policy.ShareInstances)
            return;
        Write(Tag.Policy);
        Write((byte)((policy.InvalidateOnWrite ? 1 : 0) | (policy.Sliding ? 2 : 0) | (policy.Ttl is null ? 0 : 4) | (policy.Refresh is null ? 0 : 8)
            | (policy.ShareInstances ? 16 : 0)));
        WriteInt64(policy.Ttl?.Ticks ?? 0);
        WriteInt64(policy.Refresh?.Ticks ?? 0);
        WriteInt32(policy.Refresh is null ? 0 : policy.IdleRefreshes);

        // The same tags in another order are the same policy: their hashes are added up, which no order changes.
        var tags = policy.Tags;
        WriteInt32(tags.Count);
        UInt128 sum = 0;
        for (var i = 0; i < tags.Count; i++)
            sum += FastHash.XxHash128(tags[i].AsSpan(), seed: tags[i].Length);
        WriteUInt128(sum);
    }

    // ── Values ──────────────────────────────────────────────────────────────

    /// <summary>A value of a statically known type, without boxing the common ones. Writes what <see cref="WriteObject"/> writes for the same value.</summary>
    public void WriteValue<T>(T value)
    {
        if (typeof(T) == typeof(int)) { WriteTagged(Tag.Int32, Unsafe.As<T, int>(ref value)); return; }
        if (typeof(T) == typeof(long)) { WriteTagged(Tag.Int64, Unsafe.As<T, long>(ref value)); return; }
        if (typeof(T) == typeof(Guid)) { WriteGuid(Unsafe.As<T, Guid>(ref value)); return; }
        if (typeof(T) == typeof(bool)) { Write(Tag.Boolean); Write(Unsafe.As<T, bool>(ref value) ? (byte)1 : (byte)0); return; }
        if (typeof(T) == typeof(short)) { WriteTagged(Tag.Int16, Unsafe.As<T, short>(ref value)); return; }
        if (typeof(T) == typeof(byte)) { WriteTagged(Tag.Byte, Unsafe.As<T, byte>(ref value)); return; }
        if (typeof(T) == typeof(DateTime)) { WriteDateTime(Unsafe.As<T, DateTime>(ref value)); return; }
        if (typeof(T) == typeof(decimal)) { WriteDecimal(Unsafe.As<T, decimal>(ref value)); return; }
        if (typeof(T) == typeof(double)) { WriteTagged(Tag.Double, BitConverter.DoubleToInt64Bits(Unsafe.As<T, double>(ref value))); return; }
        WriteObject(value, 0);
    }

    /// <summary>
    /// A value of any type. Arrays and other sequences (PostgreSQL <c>= ANY(@p)</c>, table-valued parameters) are written
    /// element by element, so two calls with different elements never share a cached result.
    /// </summary>
    public void WriteObject(object? value, int depth)
    {
        switch (value)
        {
            case null or DBNull: Write(Tag.Null); break;
            case string text: Write(Tag.String); WriteChars(text); break;
            case int number: WriteTagged(Tag.Int32, number); break;
            case long number: WriteTagged(Tag.Int64, number); break;
            case Guid guid: WriteGuid(guid); break;
            case bool flag: Write(Tag.Boolean); Write(flag ? (byte)1 : (byte)0); break;
            case DateTime dt: WriteDateTime(dt); break;
            case decimal number: WriteDecimal(number); break;
            case double number: WriteTagged(Tag.Double, BitConverter.DoubleToInt64Bits(number)); break;
            case float number: WriteTagged(Tag.Single, (long)BitConverter.SingleToInt32Bits(number)); break;
            case short number: WriteTagged(Tag.Int16, number); break;
            case byte number: WriteTagged(Tag.Byte, number); break;
            case sbyte number: WriteTagged(Tag.SByte, number); break;
            case ushort number: WriteTagged(Tag.UInt16, number); break;
            case uint number: WriteTagged(Tag.UInt32, number); break;
            case ulong number: WriteTagged(Tag.UInt64, unchecked((long)number)); break;
            case char c: WriteTagged(Tag.Char, c); break;
            case byte[] bytes:
                Write(Tag.Bytes);
                WriteInt32(bytes.Length);
                bytes.CopyTo(Reserve(bytes.Length));
                break;
            case DateTimeOffset dto:
                Write(Tag.DateTimeOffset);
                WriteInt64(dto.Ticks);
                WriteInt64(dto.Offset.Ticks);
                break;
            // The default text of a TimeOnly is hours and minutes: the ticks tell 10:00:00.1 from 10:00:00.2.
            case TimeOnly time: WriteTagged(Tag.TimeOnly, time.Ticks); break;
            case DateOnly date: WriteTagged(Tag.DateOnly, date.DayNumber); break;
            case TimeSpan span: WriteTagged(Tag.TimeSpan, span.Ticks); break;
            // Other numbers, enums and the like: their type and invariant text.
            case ISpanFormattable formattable:
                Write(Tag.Formatted);
                WriteChars(value.GetType().Name);
                Span<char> text128 = stackalloc char[128];
                if (formattable.TryFormat(text128, out var written, default, System.Globalization.CultureInfo.InvariantCulture))
                    WriteChars(text128[..written]);
                else
                    WriteChars(formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case IFormattable formattable:
                Write(Tag.Formatted);
                WriteChars(value.GetType().Name);
                WriteChars(formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case System.Collections.IEnumerable items when depth < 4:
                Write(Tag.Sequence);
                WriteChars(value.GetType().Name);
                foreach (var item in items)
                {
                    Write(Tag.SequenceItem);
                    WriteObject(item, depth + 1);
                }
                Write(Tag.SequenceEnd);
                break;
            default:
                Write(Tag.Other);
                WriteChars(value.GetType().FullName);
                // A type that does not say what it holds (the inherited ToString prints only the type name) gets a key of
                // its own every time: two different values must never share a cached result. Compared by text rather than
                // by reflection, which trimming cannot follow.
                var described = value.ToString();
                if (described is not null && described != value.GetType().ToString())
                    WriteChars(described);
                else
                    WriteInt64(Interlocked.Increment(ref _unkeyed));
                break;
        }
    }

    /// <summary>The key of one value on its own (tests).</summary>
    internal static UInt128 Of(object? value)
    {
        var writer = new CacheKeyWriter(stackalloc byte[256]);
        try
        {
            writer.WriteObject(value, 0);
            return writer.Hash();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private void WriteTagged(Tag tag, long value)
    {
        var span = Reserve(9);
        span[0] = (byte)tag;
        BinaryPrimitives.WriteInt64LittleEndian(span[1..], value);
    }

    private void WriteInt64(long value) => BinaryPrimitives.WriteInt64LittleEndian(Reserve(8), value);

    private void WriteGuid(Guid value)
    {
        var span = Reserve(17);
        span[0] = (byte)Tag.Guid;
        value.TryWriteBytes(span[1..]);
    }

    private void WriteDateTime(DateTime value)
    {
        var span = Reserve(10);
        span[0] = (byte)Tag.DateTime;
        BinaryPrimitives.WriteInt64LittleEndian(span[1..], value.Ticks);
        span[9] = (byte)value.Kind;
    }

    private void WriteDecimal(decimal value)
    {
        // All four parts, so 1.0 and 1.00 stay different keys (they are different parameter values to the database).
        var span = Reserve(17);
        span[0] = (byte)Tag.Decimal;
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        MemoryMarshal.AsBytes(bits).CopyTo(span[1..]);
    }

    private void WriteChars(scoped ReadOnlySpan<char> text)
    {
        WriteInt32(text.Length);
        MemoryMarshal.AsBytes(text).CopyTo(Reserve(text.Length * 2));
    }

    private void Write(Tag tag) => Reserve(1)[0] = (byte)tag;

    private void Write(byte value) => Reserve(1)[0] = value;

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _buffer.Length) Grow(count);
        var span = _buffer.Slice(_length, count);
        _length += count;
        return span;
    }

    private void Grow(int count)
    {
        var larger = ArrayPool<byte>.Shared.Rent(Math.Max(_buffer.Length * 2, _length + count));
        _buffer[.._length].CopyTo(larger);
        if (_rented is { } rented) ArrayPool<byte>.Shared.Return(rented);
        _buffer = _rented = larger;
    }
}
