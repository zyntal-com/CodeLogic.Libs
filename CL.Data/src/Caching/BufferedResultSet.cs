using System.Collections;
using System.Data.Common;
using System.Globalization;

namespace CL.Data.Caching;

/// <summary>
/// A result set held in memory: column names, field types and raw row values as the driver returned them. Cached
/// queries keep these and replay them through <see cref="CreateReader"/>, so every hit materializes fresh objects
/// through the normal read path (converters included) and callers can never change what is cached.
/// </summary>
internal sealed class BufferedResultSet
{
    private BufferedResultSet(string[] names, Type[] types, object?[][] rows, long size)
    {
        Names = names;
        Types = types;
        Rows = rows;
        Size = size;
    }

    public string[] Names { get; }
    public Type[] Types { get; }
    public object?[][] Rows { get; }

    /// <summary>Approximate memory use in bytes (the cache's size limit counts these).</summary>
    public long Size { get; }

    /// <summary>Reads every row of <paramref name="reader"/> into memory.</summary>
    public static async ValueTask<BufferedResultSet> CaptureAsync(DbDataReader reader, CancellationToken ct)
    {
        var count = reader.FieldCount;
        var names = new string[count];
        var types = new Type[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = reader.GetName(i);
            types[i] = reader.GetFieldType(i);
        }

        List<object?[]> rows = [];
        long size = 64 + count * 48L;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new object?[count];
            for (var i = 0; i < count; i++)
            {
                var value = reader.GetValue(i);
                row[i] = value is DBNull ? null : value;
                size += row[i] switch
                {
                    null => 8,
                    string s => 24 + s.Length * 2L,
                    byte[] b => 24 + b.Length,
                    _ => 24,
                };
            }
            rows.Add(row);
            size += 32;
        }
        return new BufferedResultSet(names, types, [.. rows], size);
    }

    /// <summary>A reader over the buffered rows.</summary>
    public DbDataReader CreateReader() => new Reader(this);

    /// <summary>
    /// A reader over the buffered rows for use on this thread only, until <see cref="Return"/>: one reader per thread is
    /// reused, so a hit that is materialized synchronously allocates none.
    /// </summary>
    public DbDataReader RentReader()
    {
        var reader = _spare;
        if (reader is null) return new Reader(this);
        _spare = null;
        reader.Reset(this);
        return reader;
    }

    /// <summary>Gives a reader from <see cref="RentReader"/> back. It must not be used afterwards.</summary>
    public static void Return(DbDataReader reader)
    {
        if (reader is not Reader replay) return;
        replay.Reset(null);   // holds no result while idle
        _spare = replay;
    }

    [ThreadStatic] private static Reader? _spare;

    /// <summary>True when <paramref name="reader"/> replays a buffered result (its column names cost nothing to read).</summary>
    public static bool IsReplay(DbDataReader reader) => reader is Reader;

    /// <summary>
    /// The reader ordinal of each column of <paramref name="map"/> when <paramref name="reader"/> replays a buffered result,
    /// matched by name once per result (not on every hit) with <paramref name="match"/>. False for any other reader.
    /// </summary>
    public static bool TryGetOrdinals(DbDataReader reader, CL.Data.Mapping.EntityMap map, CL.Data.Mapping.NamingPolicy policy,
        Func<DbDataReader, CL.Data.Mapping.EntityMap, CL.Data.Mapping.NamingPolicy, int[]> match, out int[] ordinals)
    {
        if (reader is not Reader replay)
        {
            ordinals = [];
            return false;
        }

        // One slot: a cached result is read as one type under one naming policy, apart from oddities (two entities over
        // the same raw SQL), which simply match again.
        var set = replay.Set;
        var memo = set._ordinals;
        if (memo is null || !ReferenceEquals(memo.Map, map) || memo.Policy != policy)
            set._ordinals = memo = new OrdinalMemo(map, policy, match(reader, map, policy));
        ordinals = memo.Ordinals;
        return true;
    }

    private sealed record OrdinalMemo(CL.Data.Mapping.EntityMap Map, CL.Data.Mapping.NamingPolicy Policy, int[] Ordinals);

    private volatile OrdinalMemo? _ordinals;

    // The rows as entities, kept for policies that allow callers to share instances (CachePolicy.ShareInstances).
    private object? _shared;

    /// <summary>The shared entities of this result, or null when none were built yet (or they are of another type).</summary>
    internal T[]? Shared<T>() => Volatile.Read(ref _shared) as T[];

    /// <summary>Keeps <paramref name="items"/> as the shared entities unless another caller was first; returns the ones kept.</summary>
    internal T[] Share<T>(T[] items) => Interlocked.CompareExchange(ref _shared, items, null) is { } first ? first as T[] ?? items : items;

    private sealed class Reader(BufferedResultSet first) : DbDataReader
    {
        private static readonly BufferedResultSet None = new([], [], [], 0);

        private BufferedResultSet set = first;
        private int _row = -1;
        private object?[] _current = [];

        public BufferedResultSet Set => set;

        public void Reset(BufferedResultSet? next)
        {
            set = next ?? None;
            _row = -1;
            _current = [];
        }

        private object? Stored(int ordinal) => _current[ordinal];

        // What a typed getter converts. A driver's reader throws for NULL; converting it would give 0, false or "".
        private object Present(int ordinal) => Value(ordinal) ?? throw new InvalidCastException($"Column '{set.Names[ordinal]}' is NULL.");

        // The rows are shared by every replay: an array (BLOB, PostgreSQL array) is handed out as a copy, so a caller that
        // changes the bytes of its entity does not change what the next cached read returns.
        private object? Value(int ordinal)
        {
            var stored = _current[ordinal];
            return stored is Array array ? array.Clone() : stored;
        }

        public override int FieldCount => set.Names.Length;
        public override bool HasRows => set.Rows.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            var rows = set.Rows;
            if (++_row < rows.Length)
            {
                _current = rows[_row];
                return true;
            }
            _current = [];
            return false;
        }
        public override bool NextResult() => false;
        public override string GetName(int ordinal) => set.Names[ordinal];
        [return: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(
            System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties)]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2063", Justification = "Same as IL2073: driver-provided field types.")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2073",
            Justification = "The types come from the driver's own reader (GetFieldType), so they are already preserved.")]
        public override Type GetFieldType(int ordinal) => set.Types[ordinal];
        public override string GetDataTypeName(int ordinal) => set.Types[ordinal].Name;

        public override int GetOrdinal(string name)
        {
            for (var i = 0; i < set.Names.Length; i++)
                if (string.Equals(set.Names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            throw new IndexOutOfRangeException($"No column named '{name}'.");
        }

        public override bool IsDBNull(int ordinal) => Stored(ordinal) is null;
        public override object GetValue(int ordinal) => Value(ordinal) ?? DBNull.Value;

        public override int GetValues(object[] values)
        {
            var n = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < n; i++) values[i] = GetValue(i);
            return n;
        }

        public override T GetFieldValue<T>(int ordinal)
        {
            // A value type is never an array, so it needs no copy (the JIT drops the other branch per T).
            if (typeof(T).IsValueType && _current[ordinal] is T value) return value;
            var target = Nullable.GetUnderlyingType(typeof(T));
            if (_current[ordinal] is null)
            {
                if (target is not null) return default!;
                if (typeof(T) == typeof(object) || typeof(T) == typeof(DBNull)) return (T)(object)DBNull.Value;
            }
            var stored = Present(ordinal);
            return stored is T typed ? typed : (T)Convert.ChangeType(stored, target ?? typeof(T), CultureInfo.InvariantCulture);
        }
        public override bool GetBoolean(int ordinal) => _current[ordinal] is bool value ? value : Convert.ToBoolean(Present(ordinal), CultureInfo.InvariantCulture);
        public override byte GetByte(int ordinal) => Convert.ToByte(Present(ordinal), CultureInfo.InvariantCulture);
        public override char GetChar(int ordinal) => Convert.ToChar(Present(ordinal), CultureInfo.InvariantCulture);
        public override DateTime GetDateTime(int ordinal) => _current[ordinal] is DateTime value ? value : Convert.ToDateTime(Present(ordinal), CultureInfo.InvariantCulture);
        public override decimal GetDecimal(int ordinal) => _current[ordinal] is decimal value ? value : Convert.ToDecimal(Present(ordinal), CultureInfo.InvariantCulture);
        public override double GetDouble(int ordinal) => _current[ordinal] is double value ? value : Convert.ToDouble(Present(ordinal), CultureInfo.InvariantCulture);
        public override float GetFloat(int ordinal) => Convert.ToSingle(Present(ordinal), CultureInfo.InvariantCulture);
        public override Guid GetGuid(int ordinal) => Value(ordinal) is Guid g ? g : Guid.Parse(Convert.ToString(Present(ordinal), CultureInfo.InvariantCulture)!);
        public override short GetInt16(int ordinal) => Convert.ToInt16(Present(ordinal), CultureInfo.InvariantCulture);
        public override int GetInt32(int ordinal) => _current[ordinal] is int value ? value : Convert.ToInt32(Present(ordinal), CultureInfo.InvariantCulture);
        public override long GetInt64(int ordinal) => _current[ordinal] is long value ? value : Convert.ToInt64(Present(ordinal), CultureInfo.InvariantCulture);
        public override string GetString(int ordinal) => _current[ordinal] as string ?? Convert.ToString(Present(ordinal), CultureInfo.InvariantCulture)!;

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
        {
            var bytes = (byte[])(Stored(ordinal) ?? Present(ordinal));
            if (buffer is null) return bytes.Length;
            var n = (int)Math.Max(0, Math.Min(length, bytes.Length - dataOffset));
            if (n == 0) return 0;
            Array.Copy(bytes, dataOffset, buffer, bufferOffset, n);
            return n;
        }

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        {
            var text = GetString(ordinal);
            if (buffer is null) return text.Length;
            var n = (int)Math.Max(0, Math.Min(length, text.Length - dataOffset));
            if (n == 0) return 0;
            text.CopyTo((int)dataOffset, buffer, bufferOffset, n);
            return n;
        }

        public override IEnumerator GetEnumerator() => new DbEnumerator(this);
    }
}
