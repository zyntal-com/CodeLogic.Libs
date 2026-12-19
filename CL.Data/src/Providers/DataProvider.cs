using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Mapping;
using CL.Data.Sql;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;

namespace CL.Data.Providers;

/// <summary>What a provider supports. Features a provider lacks are emulated by CL.Data or rejected with <c>data.unsupported</c>.</summary>
public sealed record ProviderCapabilities
{
    /// <summary>Most bound parameters in one command.</summary>
    public int ParameterLimit { get; init; } = 2100;
    /// <summary>Maximum rows in a single INSERT VALUES statement.</summary>
    public int MaxInsertRows { get; init; } = int.MaxValue;
    /// <summary>Longest identifier the server accepts.</summary>
    public int MaxIdentifierLength { get; init; } = 63;
    /// <summary><c>RETURNING</c>/<c>OUTPUT</c> on writes.</summary>
    public bool Returning { get; init; }
    /// <summary>Multi-row <c>RETURNING</c> yields rows in insert order (SQL Server's <c>OUTPUT</c> does not promise this).</summary>
    public bool ReturningPreservesOrder { get; init; } = true;
    /// <summary>
    /// The affected-row count of an UPDATE counts only rows whose values changed, not rows matched (MySQL with
    /// <c>UseAffectedRows</c>). An entity update reporting no rows is then confirmed with an existence check.
    /// </summary>
    public bool AffectedRowsCountChangesOnly { get; init; }
    /// <summary>Native single-statement upsert.</summary>
    public bool NativeUpsert { get; init; }
    /// <summary>Schemas (namespaces) inside a database.</summary>
    public bool Schemas { get; init; }
    /// <summary>Row locks (<c>FOR UPDATE</c> or table hints).</summary>
    public bool RowLocks { get; init; }
    /// <summary>Skip rows locked by others (<c>SKIP LOCKED</c>/<c>READPAST</c>).</summary>
    public bool SkipLocked { get; init; }
    /// <summary>Fail immediately on a held lock (<c>NOWAIT</c>).</summary>
    public bool NoWait { get; init; }
    /// <summary>Named advisory locks across connections.</summary>
    public bool AdvisoryLocks { get; init; }
    /// <summary>Real <see cref="DbBatch"/> (one round trip).</summary>
    public bool DbBatch { get; init; }
    /// <summary>Multiple result sets from one command.</summary>
    public bool MultipleResultSets { get; init; } = true;
    /// <summary>Savepoints inside transactions.</summary>
    public bool Savepoints { get; init; } = true;
    /// <summary>
    /// Any failed statement leaves the transaction aborted: the server refuses every later statement and answers
    /// <c>COMMIT</c> with a rollback, until a rollback to a savepoint (PostgreSQL).
    /// </summary>
    public bool ErrorAbortsTransaction { get; init; }
    /// <summary>A deadlock ends the whole transaction on the server, not only the statement (MySQL, SQL Server).</summary>
    public bool DeadlockEndsTransaction { get; init; }
    /// <summary>A row-version column the server changes on every write (SQL Server <c>rowversion</c>).</summary>
    public bool RowVersion { get; init; }
    /// <summary>DDL can run inside a transaction and roll back.</summary>
    public bool TransactionalDdl { get; init; }
    /// <summary>Read replicas.</summary>
    public bool Replicas { get; init; }
    /// <summary>Native bulk copy.</summary>
    public bool NativeBulkCopy { get; init; }
    /// <summary>JSON query functions.</summary>
    public bool Json { get; init; }
    /// <summary>Full-text search.</summary>
    public bool FullText { get; init; }
    /// <summary>Covering (INCLUDE) index columns.</summary>
    public bool IncludeColumns { get; init; }
    /// <summary>Partial (filtered) indexes.</summary>
    public bool FilteredIndexes { get; init; }
}

/// <summary>One server endpoint of a connection: the primary or a replica, with credentials resolved.</summary>
/// <param name="Name"><c>primary</c> or the replica name.</param>
/// <param name="IsPrimary">True for the primary.</param>
/// <param name="ConnectionString">Base connection string, when configured.</param>
/// <param name="Host">Host, when configured.</param>
/// <param name="Port">Port, when configured.</param>
/// <param name="Username">User name.</param>
/// <param name="Password">Password.</param>
/// <param name="Weight">Read weight (replicas).</param>
public sealed record NodeEndpoint(string Name, bool IsPrimary, string? ConnectionString, string? Host, int? Port,
    string? Username, string? Password, int Weight = 1)
{
    /// <summary>Name of the primary node.</summary>
    public const string PrimaryName = "primary";

    /// <summary>The primary endpoint of <paramref name="config"/>.</summary>
    public static NodeEndpoint Primary(DataConnectionConfig config) =>
        new(PrimaryName, true, config.ConnectionString, config.Host, config.Port, config.Username, config.Password);

    /// <summary>
    /// A replica endpoint. A replica with a connection string of its own uses that string and nothing of the primary's host,
    /// port or credentials. A replica without one starts from the primary's connection string (database, credentials, TLS
    /// and driver settings) and the primary's host, port and credentials. Either way the replica's own host, port, user name
    /// and password apply on top.
    /// </summary>
    public static NodeEndpoint Replica(DataConnectionConfig config, ReplicaConfig replica) =>
        string.IsNullOrWhiteSpace(replica.ConnectionString)
            ? new(replica.Name, false, config.ConnectionString,
                replica.Host ?? config.Host, replica.Port ?? config.Port,
                replica.Username ?? config.Username, replica.Password ?? config.Password, replica.Weight)
            : new(replica.Name, false, replica.ConnectionString,
                replica.Host, replica.Port, replica.Username, replica.Password, replica.Weight);

    /// <summary>The node's name, role and address; never the password or the connection string (which may hold one).</summary>
    public override string ToString() =>
        $"{Name} ({(IsPrimary ? "primary" : "replica")}{(Host is null ? "" : ", " + Host)}{(Port is { } port ? ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")})";

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Name = ").Append(Name).Append(", IsPrimary = ").Append(IsPrimary).Append(", Host = ").Append(Host)
            .Append(", Port = ").Append(Port).Append(", Username = ").Append(Username).Append(", Weight = ").Append(Weight);
        return true;
    }
}

/// <summary>The outcome of classifying a provider exception.</summary>
/// <param name="Error">The mapped error.</param>
/// <param name="IsTransient">True when retrying the same operation may succeed (deadlock, failover, connection reset).</param>
public readonly record struct ErrorClassification(Error Error, bool IsTransient);

/// <summary>Maps driver exceptions to CL.Data errors.</summary>
public interface IErrorClassifier
{
    /// <summary>Classifies <paramref name="exception"/>. Messages must not contain parameter values or secrets.</summary>
    ErrorClassification Classify(Exception exception);

    /// <summary>
    /// True when the driver reports a command cancelled through its token as this ordinary error instead of an
    /// <see cref="OperationCanceledException"/>. Asked only when the caller's token was cancelled.
    /// </summary>
    bool IsCancellation(Exception exception) => false;

    /// <summary>Classifies an exception, optionally including sensitive raw driver diagnostics in its details.</summary>
    ErrorClassification Classify(Exception exception, bool includeSensitiveDetails)
    {
        var classified = Classify(exception);
        return classified with { Error = CL.Data.Errors.DataErrors.WithDriverDetails(classified.Error, exception, includeSensitiveDetails) };
    }
}

/// <summary>Maps neutral column types to native types and creates typed parameters.</summary>
public interface ITypeMapper
{
    /// <summary>Native column type for DDL (for example <c>VARCHAR(320)</c>).</summary>
    string GetStoreType(ColumnMap column, DataConnectionConfig config);

    /// <summary>Creates a parameter for <paramref name="value"/>. Providers may return a generic typed parameter to avoid boxing.</summary>
    DbParameter CreateParameter<TValue>(string name, TValue value, ColumnMap? column);

    /// <summary>
    /// The value <see cref="CreateParameter"/> would bind (<see cref="DBNull.Value"/> for null). Bulk copies read every cell
    /// through it; providers override it to skip the parameter.
    /// </summary>
    object GetStoreValue<TValue>(TValue value, ColumnMap? column) => CreateParameter("p", value, column).Value ?? DBNull.Value;
}

/// <summary>
/// A database provider: the bridge between CL.Data and one ADO.NET driver. Provider packages
/// (CodeLogic.Data.MySql, .PostgreSql, .SqlServer, .Sqlite) derive from it and register an instance
/// with <see cref="DataProviderRegistry"/>.
/// </summary>
public abstract class DataProvider
{
    /// <summary>Provider name used in configuration (<c>"provider": "mysql"</c>). Lower case.</summary>
    public abstract string Name { get; }

    /// <summary>Contract version the provider implements; must equal <see cref="DataPackage.SpiVersion"/>.</summary>
    public virtual int SpiVersion => DataPackage.SpiVersion;

    /// <summary>Feature support.</summary>
    public abstract ProviderCapabilities Capabilities { get; }

    /// <summary>SQL dialect.</summary>
    public abstract SqlDialect Dialect { get; }

    /// <summary>Type mapping and parameter creation.</summary>
    public abstract ITypeMapper Types { get; }

    /// <summary>Exception classification.</summary>
    public abstract IErrorClassifier Errors { get; }

    /// <summary>
    /// A query that tries to take the advisory lock <paramref name="name"/> without waiting and returns a positive
    /// number (or true) when it got it. Only called when <see cref="ProviderCapabilities.AdvisoryLocks"/> is set.
    /// </summary>
    public virtual CL.Data.Sql.SqlText TryLockSql(string name) => throw new NotSupportedException($"{Name} has no advisory locks.");

    /// <summary>A statement that releases the advisory lock <paramref name="name"/>.</summary>
    public virtual CL.Data.Sql.SqlText UnlockSql(string name) => throw new NotSupportedException($"{Name} has no advisory locks.");

    /// <summary>A statement that writes a consistent copy of the whole database to <paramref name="file"/> (SQLite), or null.</summary>
    public virtual string? SnapshotSql(string file) => null;

    /// <summary>Server-level database administration (exists/create/drop), or null.</summary>
    public virtual CL.Data.Admin.DatabaseAdmin? DatabaseAdmin => null;

    /// <summary>Catalog reader for schema sync and drift detection (null when the provider has none).</summary>
    public virtual CL.Data.Schema.SchemaIntrospector? Introspector => null;

    /// <summary>DDL generation for schema sync. Default: standard SQL through <see cref="Dialect"/>.</summary>
    public virtual CL.Data.Schema.DdlGenerator Ddl => field ??= new CL.Data.Schema.DdlGenerator(Dialect);

    /// <summary>Default server port (0 when not applicable).</summary>
    public virtual int DefaultPort => 0;

    /// <summary>Native bulk copy; null when the provider has none (CL.Data then batches multi-row inserts).</summary>
    public virtual CL.Data.Bulk.BulkCopier? BulkCopier => null;

    /// <summary>Captures execution plans of slow reads (<c>CaptureExplainOnSlowQuery</c>); null when unsupported.</summary>
    public virtual CL.Data.Telemetry.QueryExplainer? Explainer => null;

    /// <summary>Measures replica lag for read routing; null when the provider has no replicas (SQLite).</summary>
    public virtual CL.Data.Routing.ReplicaProbe? ReplicaProbe => null;

    /// <summary>
    /// Builds the driver connection string for <paramref name="node"/> of <paramref name="config"/>: the
    /// configured connection string (if any) as the base, then discrete settings and provider options.
    /// </summary>
    public abstract Result<string> BuildConnectionString(DataConnectionConfig config, NodeEndpoint node);

    /// <summary>
    /// <paramref name="connectionString"/> with <paramref name="password"/> as its password, for
    /// <c>DatabaseOptions.PasswordProvider</c>. Null (the default) when the provider's connections take no password.
    /// </summary>
    public virtual string? WithPassword(string connectionString, string password) => null;

    /// <summary>Creates the pooled data source for <paramref name="node"/>, from the connection string <see cref="BuildConnectionString"/> produced.</summary>
    public abstract DbDataSource CreateDataSource(DataConnectionConfig config, NodeEndpoint node, string connectionString);

    /// <summary>
    /// True when the driver pool of <paramref name="config"/> does not reset sessions on every open, so CL.Data resets a
    /// connection itself (<see cref="ResetSessionAsync"/>) before it returns to the pool, and only when the connection may
    /// have been left with session state: raw SQL that <see cref="MayChangeSession"/>, connections handed to user code,
    /// advisory locks that were not released cleanly, interrupted commands. False (the default) leaves resets to the driver.
    /// </summary>
    public virtual bool ResetsDirtySessions(DataConnectionConfig config) => false;

    /// <summary>
    /// Clears the session state of the open <paramref name="connection"/> before it returns to the pool (only called when
    /// <see cref="ResetsDirtySessions"/> is true). Throw when the reset fails: CL.Data then calls <see cref="DiscardSessionAsync"/>.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="config">The connection's settings.</param>
    /// <param name="handedToUser">True when user code had the raw connection (it may have prepared statements, changed database, ...).</param>
    /// <param name="ct">Cancellation (a short timeout).</param>
    public virtual Task ResetSessionAsync(DbConnection connection, DataConnectionConfig config, bool handedToUser, CancellationToken ct) =>
        Task.CompletedTask;

    /// <summary>
    /// Makes sure the session of <paramref name="connection"/> is not reused as it is after <see cref="ResetSessionAsync"/>
    /// failed (for example by making the driver reset or drop it at the next open). Throwing is fine: a connection whose
    /// session cannot be talked to any more is dropped by the driver. The default does nothing.
    /// </summary>
    public virtual Task DiscardSessionAsync(DbConnection connection, DataConnectionConfig config, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// True when the raw statement <paramref name="sql"/> may leave session state on its connection (see
    /// <see cref="ResetsDirtySessions"/>). The default is true: any raw SQL counts. Providers narrow it with <see cref="SessionSqlRules"/>.
    /// </summary>
    public virtual bool MayChangeSession(string sql) => true;

    /// <summary>
    /// Starts a transaction for reading in which every query sees the database as of one moment (a logical backup reads all
    /// its tables in one), or null when the server cannot give one without blocking writers; the tables are then read one
    /// after the other. The default is <c>REPEATABLE READ</c>, a snapshot on MySQL and PostgreSQL.
    /// </summary>
    public virtual async ValueTask<DbTransaction?> BeginSnapshotAsync(DbConnection connection, CancellationToken ct) =>
        await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);

    /// <summary>Provider-specific configuration checks; add problems to <paramref name="errors"/> under <paramref name="path"/>.</summary>
    public virtual void Validate(DataConnectionConfig config, string path, List<ConfigFieldError> errors) { }

    /// <summary>Statement that checks a connection works (health checks).</summary>
    public virtual string PingSql => "SELECT 1";

    /// <summary>Query returning the server version as text (<c>DataAdmin.ServerVersionAsync</c>).</summary>
    public virtual string ServerVersionSql => "SELECT version()";

    /// <summary>
    /// Normalizes a native type for comparison between the entity model and the database (lower case, single spaces,
    /// provider aliases such as <c>character varying</c> → <c>varchar</c>).
    /// </summary>
    public virtual string NormalizeStoreType(string storeType) =>
        string.Join(' ', storeType.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace(", ", ",", StringComparison.Ordinal);

    /// <summary>
    /// The collation <paramref name="column"/> asks for on this provider (its own column hint, such as
    /// <c>[MySqlColumn(Collation = ...)]</c>), or null for the table/database default. Hints for other providers
    /// never apply: collation names are not portable.
    /// </summary>
    public virtual string? GetColumnCollation(ColumnMap column) => null;

    /// <summary>Explicit provider column character-set hint, or null if not managed.</summary>
    public virtual string? GetColumnCharacterSet(ColumnMap column) => null;

    /// <summary>Explicit provider sparse-storage hint, or null if not managed.</summary>
    public virtual bool? GetColumnSparse(ColumnMap column) => null;

    /// <summary>Provider table options for <paramref name="map"/> (engine, charset, ...), stored in <c>TableSchema.Options</c>.</summary>
    public virtual IReadOnlyDictionary<string, string> TableOptions(EntityMap map, DataConnectionConfig config) => new Dictionary<string, string>();

    /// <summary>Schema for tables without an explicit one (null when the provider has no schemas).</summary>
    public virtual string? GetDefaultSchema(DataConnectionConfig config) => null;

    /// <summary>
    /// The identity generated by the last INSERT on <paramref name="command"/>'s connection, for providers without
    /// <c>RETURNING</c> (MySQL's <c>LastInsertedId</c>). Null when unavailable.
    /// </summary>
    public virtual object? ReadLastInsertId(DbCommand command) => null;

    /// <summary>
    /// A query whose first column is the step between the identities one multi-row INSERT generates in the current session,
    /// for providers that report only the first of them (<see cref="ReadLastInsertId"/>). CL.Data sends it in the same
    /// command as the INSERT (one round trip) and steps the written-back identities by its value. Null when the
    /// identities of one statement are always consecutive.
    /// </summary>
    public virtual string? IdentityStepSql => null;

    /// <inheritdoc />
    public override string ToString() => Name;
}
