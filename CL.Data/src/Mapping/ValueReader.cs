using System.Data.Common;
using System.Globalization;
using CL.Data.Mapping.Conversion;

namespace CL.Data.Mapping;

/// <summary>
/// Reads a column as <typeparamref name="T"/>, converting between the representations drivers return
/// (SQLite integers for booleans, bytes or text for GUIDs, <see cref="DateTime"/> for
/// <see cref="DateTimeOffset"/>, ...). When the reader already returns <typeparamref name="T"/> it reads
/// without boxing.
/// </summary>
/// <typeparam name="T">Target type (may be nullable).</typeparam>
public static class ValueReader<T>
{
    private static readonly Type Target = typeof(T);
    private static readonly Type ValueType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
    private static readonly bool AcceptsNull = !typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) is not null;

    // The registered converter for T, looked up once per ValueConverters.Version instead of once per value read.
    private sealed record ConverterLookup(int Version, ValueConverter? Converter);
    private static ConverterLookup _converter = new(-1, null);

    private static ValueConverter? Converter
    {
        get
        {
            var current = Volatile.Read(ref _converter);
            var version = ValueConverters.Version;
            if (current.Version == version) return current.Converter;
            ValueConverters.TryGet(ValueType, out var converter);
            Volatile.Write(ref _converter, new ConverterLookup(version, converter));
            return converter;
        }
    }

    /// <summary>Reads column <paramref name="ordinal"/> of the current row.</summary>
    public static T Read(DbDataReader reader, int ordinal)
    {
        if (TryRead(reader, ordinal, out var value)) return value;
        return AcceptsNull
            ? default!
            : throw new InvalidCastException($"Column {reader.GetName(ordinal)} is NULL but {Target.Name} is not nullable.");
    }

    /// <summary>Reads column <paramref name="ordinal"/> of the current row; false (and default) when it is NULL.</summary>
    internal static bool TryRead(DbDataReader reader, int ordinal, out T result)
    {
        // Text and bytes: one call to the driver answers "is it null", "what type is it" and "what is it". Asking the
        // three separately costs three calls into the driver per value (on SQLite, three calls into the native library).
        if ((typeof(T) == typeof(string) || typeof(T) == typeof(byte[])) && Converter is null)
        {
            var value = reader.GetValue(ordinal);
            if (value is T exact)
            {
                result = exact;
                return true;
            }
            if (value is null or DBNull)
            {
                result = default!;
                return false;
            }
            result = (T)ValueConversion.FromDb(value, ValueType)!;
            return true;
        }

        if (reader.IsDBNull(ordinal))
        {
            result = default!;
            return false;
        }

        result = ReadValue(reader, ordinal);
        return true;
    }

    private static T ReadValue(DbDataReader reader, int ordinal)
    {
        if (Converter is { } converter)
            return (T)converter.FromStoreObject(ValueConversion.FromDb(reader.GetValue(ordinal), converter.StoreType)!)!;

        var field = reader.GetFieldType(ordinal);
        if (field == ValueType)
        {
            // Drivers return a date and time without a kind (SQL Server datetime2); it is UTC, as everywhere else.
            if (typeof(T) == typeof(DateTime)) return (T)(object)ValueConversion.AsUtc(reader.GetDateTime(ordinal));
            if (ValueType == Target) return reader.GetFieldValue<T>(ordinal);
            if (Typed is { } typed) return typed(reader, ordinal);
        }
        else if (field == typeof(long) && FromInt64 is { } narrow)
        {
            return narrow(reader.GetInt64(ordinal));
        }

        return (T)ValueConversion.FromDb(reader.GetValue(ordinal), ValueType)!;
    }

    // Reads that need no boxed value. Each returns exactly what ValueConversion.FromDb returns for the same value.
    // A nullable target whose column has the underlying type:
    private static readonly Func<DbDataReader, int, T>? Typed = TypedReader();
    // A smaller integer or a boolean stored as a 64-bit integer (every SQLite integer column):
    private static readonly Func<long, T>? FromInt64 = Int64Reader();

    private static Func<DbDataReader, int, T>? TypedReader()
    {
        if (typeof(T) == typeof(int?)) return As<int?>(static (r, o) => r.GetInt32(o));
        if (typeof(T) == typeof(long?)) return As<long?>(static (r, o) => r.GetInt64(o));
        if (typeof(T) == typeof(short?)) return As<short?>(static (r, o) => r.GetInt16(o));
        if (typeof(T) == typeof(byte?)) return As<byte?>(static (r, o) => r.GetByte(o));
        if (typeof(T) == typeof(bool?)) return As<bool?>(static (r, o) => r.GetBoolean(o));
        if (typeof(T) == typeof(double?)) return As<double?>(static (r, o) => r.GetDouble(o));
        if (typeof(T) == typeof(float?)) return As<float?>(static (r, o) => r.GetFloat(o));
        if (typeof(T) == typeof(decimal?)) return As<decimal?>(static (r, o) => r.GetDecimal(o));
        if (typeof(T) == typeof(Guid?)) return As<Guid?>(static (r, o) => r.GetGuid(o));
        return null;

        static Func<DbDataReader, int, T> As<TValue>(Func<DbDataReader, int, TValue> read) => (Func<DbDataReader, int, T>)(object)read;
    }

    private static Func<long, T>? Int64Reader()
    {
        if (typeof(T) == typeof(int)) return As<int>(static v => checked((int)v));
        if (typeof(T) == typeof(int?)) return As<int?>(static v => checked((int)v));
        if (typeof(T) == typeof(long?)) return As<long?>(static v => v);
        if (typeof(T) == typeof(short)) return As<short>(static v => checked((short)v));
        if (typeof(T) == typeof(short?)) return As<short?>(static v => checked((short)v));
        if (typeof(T) == typeof(byte)) return As<byte>(static v => checked((byte)v));
        if (typeof(T) == typeof(byte?)) return As<byte?>(static v => checked((byte)v));
        if (typeof(T) == typeof(bool)) return As<bool>(static v => v != 0);
        if (typeof(T) == typeof(bool?)) return As<bool?>(static v => v != 0);
        return null;

        static Func<long, T> As<TValue>(Func<long, TValue> convert) => (Func<long, T>)(object)convert;
    }
}

/// <summary>Conversions between driver values and CLR values, shared by every read path.</summary>
public static class ValueConversion
{
    /// <summary>
    /// Converts a non-null driver value to <paramref name="target"/> (a non-nullable type). Date/time values
    /// without a kind are treated as UTC.
    /// </summary>
    public static object? FromDb(object? value, Type target)
    {
        if (value is null || value is DBNull) return null;
        var source = value.GetType();
        if (source == target || target.IsAssignableFrom(source)) return Normalize(value);

        if (target.IsEnum)
        {
            return value is string text
                ? Enum.Parse(target, text, ignoreCase: true)
                : Enum.ToObject(target, Convert.ChangeType(value, Enum.GetUnderlyingType(target), CultureInfo.InvariantCulture));
        }

        if (target == typeof(Guid))
        {
            return value switch
            {
                byte[] { Length: 16 } bytes => new Guid(bytes),
                string text => Guid.Parse(text),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(DateTimeOffset))
        {
            return value switch
            {
                DateTime dt => new DateTimeOffset(AsUtc(dt)),
                string text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                long ticks => new DateTimeOffset(ticks, TimeSpan.Zero),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(DateTime))
        {
            return value switch
            {
                DateTimeOffset dto => dto.UtcDateTime,
                string text => DateTime.Parse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(DateOnly))
        {
            return value switch
            {
                DateTime dt => DateOnly.FromDateTime(dt),
                string text => DateOnly.Parse(text, CultureInfo.InvariantCulture),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(TimeOnly))
        {
            return value switch
            {
                TimeSpan ts => TimeOnly.FromTimeSpan(ts),
                DateTime dt => TimeOnly.FromDateTime(dt),
                string text => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(TimeSpan))
        {
            return value switch
            {
                string text => TimeSpan.Parse(text, CultureInfo.InvariantCulture),
                long ticks => new TimeSpan(ticks),
                TimeOnly t => t.ToTimeSpan(),
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(bool))
        {
            return value switch
            {
                string text => text is "1" || bool.Parse(text),
                IConvertible c => c.ToInt64(CultureInfo.InvariantCulture) != 0,
                _ => throw Unsupported(source, target),
            };
        }

        if (target == typeof(decimal) && value is double or float)
        {
            // .NET 11 converts double → decimal exactly (0.1 → 0.1000000000000000055511151231…); go through the
            // shortest round-trip text instead, which is what the value meant.
            var text = value is float single
                ? single.ToString("R", CultureInfo.InvariantCulture)
                : ((double)value).ToString("R", CultureInfo.InvariantCulture);
            return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // A CHAR column drops trailing spaces when it is read (MySQL): what is left of a space is an empty text.
        if (target == typeof(char) && value is "") return ' ';

        if (target == typeof(string))
        {
            return value switch
            {
                byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            };
        }

        // MySqlConnector returns every BINARY(16) as a Guid, read in the order of its bytes.
        if (target == typeof(byte[]) && value is Guid guid) return guid.ToByteArray(bigEndian: true);

        if (target == typeof(byte[]) && value is string s)
            return System.Text.Encoding.UTF8.GetBytes(s);

        if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(target))
            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

        // A type CL.Data stores in a form of its own (a scalar in raw SQL, an aggregate).
        if ((BuiltInConverters.Scalar(target) ?? (value is string ? BuiltInConverters.Find(target) : null)) is { } builtIn)
            return builtIn.FromStoreObject(FromDb(value, builtIn.StoreType)!);

        throw Unsupported(source, target);
    }

    private static object Normalize(object value) => value is DateTime dt ? AsUtc(dt) : value;

    internal static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static InvalidCastException Unsupported(Type source, Type target) =>
        new($"Cannot convert a database value of type {source.Name} to {target.Name}. Register a value converter for {target.Name}.");
}
