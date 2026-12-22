using System.Data.Common;
using System.Globalization;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Providers;
using CL.Data.Sql;
using Microsoft.Data.Sqlite;

namespace CL.Data.Sqlite;

/// <summary>
/// Pooled SQLite connections with per-connection PRAGMAs (foreign keys, synchronous, busy timeout). For
/// <c>:memory:</c> databases it keeps one connection open so the shared in-memory database lives as long as
/// the data source.
/// </summary>
internal sealed class SqliteDataSource : InitializingDataSource
{
    private readonly string _pragmas;
    private readonly string? _journalPragma;
    private readonly SqliteConnection? _keepAlive;
    private readonly Lock _journalLock = new();
    private bool _journalApplied;

    public SqliteDataSource(string connectionString, SqliteOptions options, bool inMemory) : base(connectionString)
    {
        var journal = inMemory || options.ReadOnly || new SqliteConnectionStringBuilder(connectionString).Mode == SqliteOpenMode.ReadOnly ? null : $"PRAGMA journal_mode={options.JournalMode.ToString().ToUpperInvariant()};";
        // Only WAL is stored in the database file, and DELETE is what a file that is not in WAL mode opens with: those are
        // set once per data source. TRUNCATE and MEMORY last as long as the native connection that set them (a new one opens
        // in DELETE mode again), so they belong to the pragmas every native connection gets.
        var perConnection = options.JournalMode is SqliteJournalMode.Truncate or SqliteJournalMode.Memory;
        _journalPragma = perConnection ? null : journal;
        _pragmas = string.Create(CultureInfo.InvariantCulture,
            $"PRAGMA foreign_keys={(options.ForeignKeys ? "ON" : "OFF")}; PRAGMA synchronous={options.Synchronous.ToString().ToUpperInvariant()}; PRAGMA busy_timeout={options.BusyTimeoutMs};")
            + (perConnection && journal is not null ? " " + journal : "");
        if (inMemory)
        {
            _keepAlive = new SqliteConnection(connectionString);
            _keepAlive.Open();
        }
    }

    protected override DbConnection CreateDriverConnection() => new SqliteConnection(ConnectionString);

    // The pragma batch each native connection was last given. Microsoft.Data.Sqlite keeps a pooled native connection, and
    // with it these per-connection settings, between opens; running the batch on every open cost about 3 microseconds and
    // 1 KB per command. It runs again for a new native connection, for one last used with other settings (two data sources
    // can share the driver's pool) and after Forget, which the provider calls when something may have changed the settings.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> Applied = new();

    private bool IsInitialized(DbConnection connection) =>
        ((SqliteConnection)connection).Handle is { } handle && Applied.TryGetValue(handle, out var applied)
        && string.Equals(applied, _pragmas, StringComparison.Ordinal);

    private void MarkInitialized(DbConnection connection)
    {
        if (((SqliteConnection)connection).Handle is { } handle) Applied.AddOrUpdate(handle, _pragmas);
    }

    /// <summary>Makes the next open of <paramref name="connection"/>'s native connection apply the pragmas again.</summary>
    internal static void Forget(DbConnection connection)
    {
        if (connection is SqliteConnection { Handle: { } handle }) Applied.Remove(handle);
    }

    // Establish the journal mode before consulting the shared per-connection pragma cache. A pooled connection
    // may have been initialized by another data source; failed initialization must also be retried.
    private void ApplyJournal(DbConnection connection)
    {
        if (_journalPragma is null || Volatile.Read(ref _journalApplied)) return;
        lock (_journalLock)
        {
            if (_journalApplied) return;
            using var command = connection.CreateCommand();
            command.CommandText = _journalPragma;
            command.ExecuteNonQuery();
            Volatile.Write(ref _journalApplied, true);
        }
    }

    // Microsoft.Data.Sqlite executes asynchronously named methods synchronously.
    protected override ValueTask InitializeAsync(DbConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Initialize(connection);
        return ValueTask.CompletedTask;
    }

    protected override void Initialize(DbConnection connection)
    {
        ApplyJournal(connection);
        if (IsInitialized(connection)) return;
        SqliteJson.Register(((SqliteConnection)connection).Handle!);
        SqliteFunctions.Register(((SqliteConnection)connection).Handle!);
        using var command = connection.CreateCommand();
        command.CommandText = _pragmas;
        command.ExecuteNonQuery();
        MarkInitialized(connection);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _keepAlive?.Dispose();
        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        if (_keepAlive is not null) await _keepAlive.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }
}

/// <summary>
/// SQLite type mapping. Integers and booleans are INTEGER, decimals NUMERIC (stored as numbers so they sort
/// numerically), GUIDs 16-byte BLOBs, and date/time values UTC ISO-8601 TEXT (so text order is time order).
/// </summary>
public sealed class SqliteTypeMapper : ITypeMapper
{
    /// <inheritdoc />
    public string GetStoreType(ColumnMap column, DataConnectionConfig config)
    {
        if (column.Hint<SqliteColumnAttribute>()?.Type is { } hinted) return hinted;
        if (column.NativeType is { } native) return native;
        return column.DataType switch
        {
            DataType.Boolean or DataType.TinyInt or DataType.SmallInt or DataType.Int or DataType.BigInt => "INTEGER",
            DataType.Decimal => "NUMERIC",
            DataType.Real or DataType.Double => "REAL",
            DataType.Binary or DataType.FixedBinary or DataType.Blob or DataType.Guid or DataType.RowVersion => "BLOB",
            _ => "TEXT",
        };
    }

    /// <inheritdoc />
    public DbParameter CreateParameter<TValue>(string name, TValue value, ColumnMap? column) =>
        new SqliteParameter(name, GetStoreValue(value, column));

    /// <inheritdoc />
    public object GetStoreValue<TValue>(TValue value, ColumnMap? column) =>
        value is decimal number && ComparesAsNumber(column) ? ToNumber(number) : ToStore(value);

    /// <summary>
    /// Microsoft.Data.Sqlite binds a decimal as TEXT. That is right next to a NUMERIC column, whose affinity converts it,
    /// but compared with a computed value or an aggregate (no affinity) a text is larger than every number. Outside a
    /// column with a type of its own a decimal is therefore bound as the number it is.
    /// </summary>
    private static bool ComparesAsNumber(ColumnMap? column) =>
        column is null || (column.DataType == DataType.Decimal && column.NativeType is null && column.Hint<SqliteColumnAttribute>()?.Type is null);

    /// <summary>
    /// The INTEGER or REAL SQLite would store for <paramref name="value"/> in a NUMERIC column. A value a double cannot
    /// hold exactly stays a decimal (bound as TEXT), so raw SQL that writes it to a TEXT column keeps every digit.
    /// </summary>
    private static object ToNumber(decimal value)
    {
        if (value >= long.MinValue && value <= long.MaxValue && decimal.Truncate(value) == value) return (long)value;
        // The shortest round-trip text, as when reading: on .NET 11 a double to decimal cast is exact (0.1 becomes 0.1000000000000000055...).
        var real = (double)value;
        return decimal.TryParse(real.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var back)
            && back == value ? real : value;
    }

    private static object ToStore<TValue>(TValue value) => value switch
    {
        null => DBNull.Value,
        DateTimeOffset dto => dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + "+00:00",
        DateTime dt => (dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToByteArray(),
        bool b => b ? 1L : 0L,
        Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture),
        // INTEGER is a signed 64-bit value. The driver would store the bit pattern (a negative number) and the row could
        // not be read back; the other providers refuse the value too.
        ulong u when u > long.MaxValue => throw new OverflowException($"{u} does not fit a SQLite INTEGER (signed 64-bit)."),
        float.NaN or double.NaN => throw new OverflowException("SQLite cannot store NaN."),
        decimal m => m,          // bound as TEXT; the column's affinity decides how it is stored (see ComparesAsNumber)
        _ => value,
    };
}

/// <summary>Maps <see cref="SqliteException"/> result codes to CL.Data errors.</summary>
public sealed class SqliteErrorClassifier : IErrorClassifier
{
    // Primary result codes (https://sqlite.org/rescode.html).
    private const int Busy = 5, Locked = 6, ReadOnly = 8, Interrupt = 9, Full = 13, CantOpen = 14, Constraint = 19, Auth = 23;

    // Extended constraint codes.
    private const int ConstraintCheck = 275, ConstraintForeignKey = 787, ConstraintNotNull = 1299,
        ConstraintPrimaryKey = 1555, ConstraintUnique = 2067;

    // "SQLite Error 19: 'UNIQUE constraint failed: users.email, users.tenant'." names columns; a CHECK names the constraint;
    // a foreign key names nothing. The message holds no row values.
    private static string WithConstraint(string details, string message)
    {
        const string marker = "constraint failed: ";
        var at = message.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return details;
        var subject = message[(at + marker.Length)..].TrimEnd('.', '\'', ' ');
        if (message.Contains("CHECK constraint failed", StringComparison.Ordinal)) return DataErrors.WithConstraint(details, subject);
        string? table = null;
        List<string> columns = [];
        foreach (var part in subject.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var dot = part.IndexOf('.');
            if (dot <= 0) return details;   // an expression index: not a column list
            table ??= part[..dot];
            columns.Add(part[(dot + 1)..]);
        }
        return DataErrors.WithConstraint(details, null, table, columns);
    }

    /// <inheritdoc />
    public ErrorClassification Classify(Exception exception)
    {
        if (exception is not SqliteException sqlite)
            return new(DataErrors.FromDriverException(exception), exception is TimeoutException);

        var details = $"SQLite error {sqlite.SqliteExtendedErrorCode}.";
        if (sqlite.SqliteErrorCode == Constraint) details = WithConstraint(details, sqlite.Message);
        return sqlite.SqliteErrorCode switch
        {
            Busy or Locked => new(DataErrors.LockTimeout(details), true),
            Interrupt => new(DataErrors.Cancelled(details), false),
            Constraint => sqlite.SqliteExtendedErrorCode switch
            {
                ConstraintUnique or ConstraintPrimaryKey => new(DataErrors.DuplicateKey("A row with the same key already exists.", details), false),
                ConstraintForeignKey => new(DataErrors.ForeignKeyViolation("A foreign key constraint rejected the change.", details), false),
                ConstraintNotNull or ConstraintCheck => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
                _ => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
            },
            ReadOnly => new(DataErrors.AccessDenied("The SQLite database is read-only.", details), false),
            CantOpen => new(DataErrors.Unavailable("The SQLite database file cannot be opened.", details), false),
            Auth => new(DataErrors.AccessDenied("SQLite denied the operation.", details), false),
            Full => new(DataErrors.ProviderError("The SQLite database or disk is full.", details), false),
            _ => new(DataErrors.ProviderError("The SQLite operation failed.", details), false),
        };
    }
}
