using System.Data;
using System.Data.Common;
using System.Globalization;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Providers;
using CL.Data.Sql;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;
using Microsoft.Data.SqlClient;

namespace CL.Data.SqlServer;

/// <summary>The SQL Server / Azure SQL provider for CL.Data (Microsoft.Data.SqlClient).</summary>
public sealed class SqlServerDataProvider : DataProvider
{
    /// <summary>Provider name used in configuration.</summary>
    public const string ProviderName = "sqlserver";

    /// <summary>The shared instance.</summary>
    public static SqlServerDataProvider Instance { get; } = new();

    private SqlServerDataProvider() { }

    /// <inheritdoc />
    public override string Name => ProviderName;

    /// <inheritdoc />
    public override int DefaultPort => 1433;

    /// <inheritdoc />
    public override ProviderCapabilities Capabilities { get; } = new()
    {
        DeadlockEndsTransaction = true,
        RowVersion = true,
        ParameterLimit = 2098,          // 2100 minus headroom for parameters added by the provider
        MaxInsertRows = 1000,           // INSERT ... VALUES has a 1000-row limit
        MaxIdentifierLength = 128,
        Returning = true,
        ReturningPreservesOrder = false, // OUTPUT does not promise insert order
        NativeUpsert = false,
        Schemas = true,
        RowLocks = true,
        SkipLocked = true,
        NoWait = true,
        AdvisoryLocks = true,
        DbBatch = false,
        MultipleResultSets = true,
        Savepoints = true,
        TransactionalDdl = true,
        Replicas = true,
        NativeBulkCopy = true,
        Json = true,
        FullText = true,
        IncludeColumns = true,
        FilteredIndexes = true,
    };

    /// <inheritdoc />
    public override SqlDialect Dialect { get; } = new SqlServerSqlDialect();

    /// <inheritdoc />
    public override ITypeMapper Types { get; } = new SqlServerTypeMapper();

    /// <inheritdoc/>
    public override async ValueTask<DbTransaction?> BeginSnapshotAsync(DbConnection connection, CancellationToken ct)
    {
        // REPEATABLE READ would hold locks that block writers, and still see rows inserted meanwhile.
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = "SELECT snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID()";
            if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not (byte)1) return null;
        }
        return await connection.BeginTransactionAsync(System.Data.IsolationLevel.Snapshot, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override string? GetColumnCollation(ColumnMap column) => column.Hint<SqlServerColumnAttribute>()?.Collation;

    /// <inheritdoc />
    public override bool? GetColumnSparse(ColumnMap column) => column.Hint<SqlServerColumnAttribute>() is { SparseSpecified: true } hint ? hint.Sparse : null;

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, string> TableOptions(EntityMap map, DataConnectionConfig config) => SqlServerTableOptions.For(map);

    /// <inheritdoc />
    public override IErrorClassifier Errors { get; } = new SqlServerErrorClassifier();

    /// <inheritdoc />
    public override CL.Data.Schema.DdlGenerator Ddl => field ??= new SqlServerDdlGenerator(Dialect);

    /// <inheritdoc />
    public override CL.Data.Schema.SchemaIntrospector Introspector { get; } = new SqlServerSchemaIntrospector();

    /// <inheritdoc />
    public override CL.Data.Routing.ReplicaProbe ReplicaProbe { get; } = new SqlServerReplicaProbe();

    /// <inheritdoc />
    public override string ServerVersionSql => "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128))";

    /// <inheritdoc />
    public override CL.Data.Bulk.BulkCopier BulkCopier { get; } = new SqlServerBulkCopier();

    /// <inheritdoc />
    public override CL.Data.Telemetry.QueryExplainer Explainer { get; } = new SqlServerExplainer();

    /// <inheritdoc />
    public override CL.Data.Admin.DatabaseAdmin DatabaseAdmin { get; } = new SqlServerDatabaseAdmin();

    // SQL Server cuts a lock name off after 255 characters, which would make two long names the same lock.
    private static string LockName(string name) => name.Length <= 255 ? name : CL.Data.Schema.SchemaBuilder.Identifier(name, 255);

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText TryLockSql(string name) =>
        $"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {LockName(name)}, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT CASE WHEN @r >= 0 THEN 1 ELSE 0 END";

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText UnlockSql(string name) => $"EXEC sp_releaseapplock @Resource = {LockName(name)}, @LockOwner = 'Session'";

    /// <inheritdoc />
    public override string NormalizeStoreType(string storeType) => CL.Data.Schema.StoreTypeNormalizer.SqlServer(base.NormalizeStoreType(storeType));

    /// <inheritdoc />
    public override string? GetDefaultSchema(DataConnectionConfig config) => config.SqlServer?.DefaultSchema ?? "dbo";

    /// <inheritdoc />
    public override Result<string> BuildConnectionString(DataConnectionConfig config, NodeEndpoint node)
    {
        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(node.ConnectionString ?? "");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            return DataErrors.InvalidConnectionString("SQL Server", node.ConnectionString, ex, static () => new SqlConnectionStringBuilder(), config.IncludeSensitiveErrorDetails);
        }

        var options = config.SqlServer ?? new SqlServerOptions();
        if (!string.IsNullOrWhiteSpace(node.Host))
            builder.DataSource = node.Port is { } port ? string.Create(CultureInfo.InvariantCulture, $"{node.Host},{port}") : node.Host;
        if (!string.IsNullOrWhiteSpace(config.Database)) builder.InitialCatalog = config.Database;

        switch (options.Authentication)
        {
            case SqlServerAuthentication.SqlPassword:
                if (!string.IsNullOrEmpty(node.Username)) builder.UserID = node.Username;
                if (!string.IsNullOrEmpty(node.Password)) builder.Password = node.Password;
                break;
            case SqlServerAuthentication.Integrated:
                builder.IntegratedSecurity = true;
                break;
            case SqlServerAuthentication.EntraDefault:
                builder.Authentication = SqlAuthenticationMethod.ActiveDirectoryDefault;
                break;
            case SqlServerAuthentication.EntraManagedIdentity:
                builder.Authentication = SqlAuthenticationMethod.ActiveDirectoryManagedIdentity;
                if (!string.IsNullOrEmpty(node.Username)) builder.UserID = node.Username;   // client id of a user-assigned identity
                break;
            case SqlServerAuthentication.EntraServicePrincipal:
                builder.Authentication = SqlAuthenticationMethod.ActiveDirectoryServicePrincipal;
                if (!string.IsNullOrEmpty(node.Username)) builder.UserID = node.Username;
                if (!string.IsNullOrEmpty(node.Password)) builder.Password = node.Password;
                break;
        }

        builder.Pooling = config.Pooling;
        builder.MinPoolSize = config.MinPoolSize;
        builder.MaxPoolSize = config.MaxPoolSize;
        builder.LoadBalanceTimeout = config.ConnectionLifetimeSeconds;
        builder.ConnectTimeout = config.ConnectTimeoutSeconds;
        builder.CommandTimeout = config.CommandTimeoutSeconds;
        // Values written in the connection string win over the SqlServer option defaults (like sslMode on the other
        // providers); an explicit sslMode below still applies.
        var written = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = node.ConnectionString ?? "" };
        if (!written.ContainsKey("Encrypt"))
            builder.Encrypt = options.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional;
        if (!written.ContainsKey("TrustServerCertificate") && !written.ContainsKey("Trust Server Certificate"))
            builder.TrustServerCertificate = options.TrustServerCertificate;
        builder.MultiSubnetFailover = options.MultiSubnetFailover;
        if (!string.IsNullOrWhiteSpace(options.FailoverPartner) && node.IsPrimary) builder.FailoverPartner = options.FailoverPartner;
        if (!string.IsNullOrWhiteSpace(options.ApplicationName)) builder.ApplicationName = options.ApplicationName;
        // Replicas of an availability group are reached through the listener with read-only intent.
        if (!node.IsPrimary) builder.ApplicationIntent = ApplicationIntent.ReadOnly;
        if (config.SslMode == DataSslMode.Disable) builder.Encrypt = SqlConnectionEncryptOption.Optional;
        // Never allow an optional connection when the requested mode requires encryption.
        // Strict is stronger than Mandatory; retain it when explicitly configured.
        if (config.SslMode is DataSslMode.Require or DataSslMode.VerifyCA or DataSslMode.VerifyFull)
        {
            if (builder.Encrypt != SqlConnectionEncryptOption.Strict)
                builder.Encrypt = SqlConnectionEncryptOption.Mandatory;
            if (config.SslMode is DataSslMode.VerifyCA or DataSslMode.VerifyFull)
                builder.TrustServerCertificate = false;
        }
        return builder.ConnectionString;
    }

    /// <inheritdoc />
    public override string? WithPassword(string connectionString, string password) =>
        new SqlConnectionStringBuilder(connectionString) { Password = password }.ConnectionString;

    /// <inheritdoc />
    public override DbDataSource CreateDataSource(DataConnectionConfig config, NodeEndpoint node, string connectionString) =>
        SqlClientFactory.Instance.CreateDataSource(connectionString);

    /// <inheritdoc />
    public override void Validate(DataConnectionConfig config, string path, List<ConfigFieldError> errors)
    {
        if (config.SqlServer is { DefaultSchema: { Length: 0 } })
            errors.Add(new($"{path}.sqlServer.defaultSchema", "A default schema is required."));
        if (config.FailoverHosts.Count > 0)
            errors.Add(new($"{path}.failoverHosts", "SQL Server uses SqlServer.FailoverPartner or an availability group listener instead of failover hosts."));
        // SqlClient validates the server certificate against the machine's trust store only; a CA file cannot be given.
        // Refusing the setting is better than ignoring it and leaving the operator to believe the CA is pinned.
        if (!string.IsNullOrWhiteSpace(config.SslCaCertificatePath))
            errors.Add(new($"{path}.sslCaCertificatePath",
                "SQL Server cannot use a CA certificate file: install the CA in the machine's trust store, or pin the server certificate with 'Server Certificate=<path>' in the connection string."));
    }
}

/// <summary>
/// SQL Server type mapping. <c>DateTime</c> binds as <c>datetime2</c> (SqlClient would pick the 3.33 ms <c>datetime</c>),
/// <c>DateTimeOffset</c> as <c>datetimeoffset</c> in UTC, and strings in fixed size buckets (4000 or max) so the server
/// reuses query plans.
/// </summary>
public sealed class SqlServerTypeMapper : ITypeMapper
{
    /// <inheritdoc />
    public string GetStoreType(ColumnMap column, DataConnectionConfig config)
    {
        if (column.Hint<SqlServerColumnAttribute>()?.Type is { } hinted) return hinted;
        if (column.NativeType is { } native) return native;
        var size = column.Size > 0 ? column.Size : config.DefaultStringSize;
        var fraction = column.Precision is >= 0 and <= 7 ? column.Precision : 7;
        return column.DataType switch
        {
            DataType.Boolean => "bit",
            DataType.TinyInt => "tinyint",
            DataType.SmallInt => "smallint",
            DataType.Int => "int",
            DataType.BigInt => "bigint",
            DataType.Decimal => string.Create(CultureInfo.InvariantCulture,
                $"decimal({(column.Precision > 0 ? column.Precision : 18)},{(column.Scale >= 0 ? column.Scale : 2)})"),
            DataType.Real => "real",
            DataType.Double => "float",
            DataType.String when column.Size < 0 || size > 4000 => "nvarchar(max)",
            DataType.String => string.Create(CultureInfo.InvariantCulture, $"nvarchar({size})"),
            DataType.FixedString => string.Create(CultureInfo.InvariantCulture, $"nchar({(column.Size > 0 ? column.Size : 1)})"),
            DataType.Text or DataType.Json => "nvarchar(max)",
            DataType.Binary when column.Size is > 0 and <= 8000 => string.Create(CultureInfo.InvariantCulture, $"varbinary({column.Size})"),
            DataType.FixedBinary => string.Create(CultureInfo.InvariantCulture, $"binary({(column.Size > 0 ? column.Size : 16)})"),
            DataType.Binary or DataType.Blob => "varbinary(max)",
            DataType.Guid => "uniqueidentifier",
            DataType.Date => "date",
            DataType.Time => string.Create(CultureInfo.InvariantCulture, $"time({fraction})"),
            DataType.DateTime => string.Create(CultureInfo.InvariantCulture, $"datetime2({fraction})"),
            DataType.DateTimeOffset => string.Create(CultureInfo.InvariantCulture, $"datetimeoffset({fraction})"),
            DataType.Interval => "time(7)",
            DataType.Xml => "xml",
            DataType.RowVersion => "rowversion",
            DataType.Geometry => "geometry",
            DataType.Geography => "geography",
            _ => string.Create(CultureInfo.InvariantCulture, $"nvarchar({size})"),
        };
    }

    /// <inheritdoc />
    public DbParameter CreateParameter<TValue>(string name, TValue value, ColumnMap? column)
    {
        switch (value)
        {
            // An untyped NULL is sent as nvarchar, which varbinary columns refuse.
            case null when typeof(TValue) == typeof(byte[]) || (column?.Converter?.StoreType ?? column?.ValueType) == typeof(byte[]):
                return new SqlParameter(name, SqlDbType.VarBinary, -1) { Value = DBNull.Value };
            case null:
                return new SqlParameter(name, DBNull.Value);
            case string s:
                return new SqlParameter(name, SqlDbType.NVarChar, s.Length <= 4000 ? 4000 : -1) { Value = s };
            case DateTime dt:
                return new SqlParameter(name, SqlDbType.DateTime2)
                {
                    Value = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt,
                };
            case DateTimeOffset dto:
                return new SqlParameter(name, SqlDbType.DateTimeOffset) { Value = dto.ToUniversalTime() };
            case byte[] bytes:
                return new SqlParameter(name, SqlDbType.VarBinary, bytes.Length <= 8000 ? 8000 : -1) { Value = bytes };
            // A value the column cannot hold exactly keeps its own digits: rounding it to the column's scale first would
            // change what a comparison matches. A write is rounded by the server when it is stored.
            case decimal m when column is { Precision: > 0 } && !Fits(m, column):
                return new SqlParameter(name, SqlDbType.Decimal) { Value = m, Precision = 38, Scale = m.Scale };
            case decimal m when column is { Precision: > 0 }:
                return new SqlParameter(name, SqlDbType.Decimal)
                {
                    Value = m, Precision = (byte)column.Precision, Scale = (byte)Math.Max(0, column.Scale),
                };
            case uint or ushort or sbyte or ulong or float or double:
                return new SqlParameter(name, GetStoreValue(value, column));
            default:
                return new SqlParameter(name, value);
        }
    }

    /// <inheritdoc />
    public object GetStoreValue<TValue>(TValue value, ColumnMap? column) => value switch
    {
        null => DBNull.Value,
        DateTime { Kind: DateTimeKind.Local } dt => dt.ToUniversalTime(),
        DateTimeOffset dto => dto.ToUniversalTime(),
        // SQL Server has no such types and the client refuses them: send the next wider signed one.
        uint u => (long)u,
        ushort u => (int)u,
        sbyte s => (short)s,
        ulong u and <= long.MaxValue => (long)u,
        ulong u => (decimal)u,
        // SQL Server has no NaN or infinity.
        float f when !float.IsFinite(f) => throw new OverflowException("SQL Server cannot store NaN or infinity."),
        double d when !double.IsFinite(d) => throw new OverflowException("SQL Server cannot store NaN or infinity."),
        _ => value,
    };

    private static bool Fits(decimal value, ColumnMap column)
    {
        var scale = Math.Max(0, column.Scale);
        if (value.Scale > scale && decimal.Round(value, Math.Min(scale, 28)) != value) return false;
        var integerDigits = column.Precision - scale;
        if (integerDigits >= 29) return true;
        var limit = 1m;
        for (var i = 0; i < integerDigits; i++) limit *= 10m;
        return Math.Abs(decimal.Truncate(value)) < limit;
    }
}

/// <summary>Maps SQL Server error numbers to CL.Data errors.</summary>
public sealed class SqlServerErrorClassifier : IErrorClassifier
{
    // Connection and Azure SQL errors that a retry can fix.
    private static readonly HashSet<int> Transient =
    [
        -2, 20, 64, 121, 233, 258, 1205, 4060, 4221, 10053, 10054, 10060, 10061, 10928, 10929, 40143, 40197, 40501, 40540, 40613,
        42108, 42109, 49918, 49919, 49920,
    ];

    /// <inheritdoc />
    /// <remarks>SqlClient reports a cancelled command as error 0, class 11 ("Operation cancelled by user").</remarks>
    public bool IsCancellation(Exception exception) => exception is SqlException { Number: 0, Class: 11 };

    // The constraint, index, table or column name from the server's message: only the quoted name after a fixed phrase,
    // never the duplicate key value that follows it.
    private static string WithConstraint(string details, SqlException sql)
    {
        static string? After(string message, string phrase, char close)
        {
            var at = message.IndexOf(phrase, StringComparison.Ordinal);
            if (at < 0) return null;
            var start = at + phrase.Length;
            var end = message.IndexOf(close, start);
            return end > start ? message[start..end] : null;
        }
        static string? Table(string? qualified) => qualified is null ? null : qualified[(qualified.LastIndexOf('.') + 1)..];
        var message = sql.Message;
        return sql.Number switch
        {
            // Violation of UNIQUE KEY constraint 'uq'. Cannot insert duplicate key in object 'dbo.users'. ...
            2627 => DataErrors.WithConstraint(details, After(message, "constraint '", '\''), Table(After(message, "in object '", '\''))),
            // Cannot insert duplicate key row in object 'dbo.users' with unique index 'ix'. ...
            2601 => DataErrors.WithConstraint(details, After(message, "unique index '", '\''), Table(After(message, "in object '", '\''))),
            // The INSERT statement conflicted with the FOREIGN KEY constraint "fk". The conflict occurred in database "d", table "dbo.t", column 'c'.
            547 => DataErrors.WithConstraint(details, After(message, "constraint \"", '"'), null),
            // Cannot insert the value NULL into column 'c', table 'd.dbo.t'; ...
            515 => DataErrors.WithConstraint(details, null, Table(After(message, "table '", '\'')), After(message, "column '", '\'') is { } column ? [column] : null),
            _ => details,
        };
    }

    /// <inheritdoc />
    public ErrorClassification Classify(Exception exception)
    {
        if (exception is not SqlException sql)
            return new(DataErrors.FromDriverException(exception), exception is TimeoutException);

        // Driver text can include duplicate key values, truncated column data, or login details.
        var details = WithConstraint($"SQL Server error {sql.Number}, state {sql.State}, class {sql.Class}", sql);
        return sql.Number switch
        {
            2627 or 2601 => new(DataErrors.DuplicateKey("A row with the same key already exists.", details), false),
            // The message names the constraint kind before the (user-chosen) constraint name: a CHECK constraint called
            // "ck_reference" is not a foreign key.
            547 when sql.Message.Contains("the CHECK constraint", StringComparison.OrdinalIgnoreCase)
                => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
            547 when sql.Message.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase) || sql.Message.Contains("REFERENCE", StringComparison.OrdinalIgnoreCase)
                => new(DataErrors.ForeignKeyViolation("A foreign key constraint rejected the change.", details), false),
            547 or 515 => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
            2628 or 8152 or 8115 or 220 or 232 or 242 => new(DataErrors.ValueOutOfRange(details), false),
            334 => new(DataErrors.ReturningRefused("The table has triggers, so OUTPUT needs an INTO clause.", details), false),
            1205 or 3960 => new(DataErrors.Deadlock(details), true),
            1222 => new(DataErrors.LockNotAcquired("A requested row is locked by another transaction.", details), false),
            -2 => new(DataErrors.Timeout("The SQL Server command timed out.", details), true),
            18456 or 229 or 230 or 262 or 916 => new(DataErrors.AccessDenied("The database refused the credentials or permission.", details), false),
            3906 => new(DataErrors.Unavailable("The SQL Server database is read-only.", details), true),
            _ when Transient.Contains(sql.Number) => new(DataErrors.Unavailable("SQL Server is temporarily unavailable.", details), true),
            _ => new(DataErrors.ProviderError("The SQL Server operation failed.", details), sql.IsTransient),
        };
    }
}

/// <summary>CodeLogic library that registers the SQL Server provider with CL.Data.</summary>
public sealed class SqlServerDataLibrary : ILibrary
{
    /// <inheritdoc />
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Data.SqlServer",
        Name = "CL.Data SQL Server provider",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "SQL Server / Azure SQL provider for CL.Data (Microsoft.Data.SqlClient).",
        Author = "Zyntal.com",
        Tags = ["database", "sqlserver", "mssql", "cl.data"],
        Dependencies = [LibraryDependency.Required("CL.Data")],
    };

    /// <inheritdoc />
    public Task OnConfigureAsync(LibraryContext context)
    {
        var registered = DataProviderRegistry.Register(SqlServerDataProvider.Instance);
        registered.ThrowIfFailure();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task OnInitializeAsync(LibraryContext context) => Task.CompletedTask;

    /// <inheritdoc />
    public Task OnStartAsync(LibraryContext context) => Task.CompletedTask;

    /// <inheritdoc />
    public Task OnStopAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<HealthStatus> HealthCheckAsync() => Task.FromResult(HealthStatus.Healthy("SQL Server provider registered"));

    /// <inheritdoc />
    public void Dispose() { }
}

/// <summary>
/// SQL Server replica lag from <c>sys.dm_hadr_database_replica_states</c> (<c>secondary_lag_seconds</c>, SQL Server 2016+)
/// for the current database on the local replica. No row: not in an availability group.
/// </summary>
/// <remarks>
/// SQL Server calculates <c>secondary_lag_seconds</c> on the primary replica; the probe runs on the secondary, where the
/// column can be NULL. The lag is then estimated from what the secondary knows about itself: 0 when its redo queue is empty,
/// otherwise the time redo needs to work the queue off (<c>redo_queue_size / redo_rate</c>, Microsoft's redo-time estimate).
/// Times are not compared: <c>last_commit_time</c> is on the primary's clock and says nothing while the primary is idle.
/// Log the primary has not sent yet is invisible to a secondary; a secondary that is disconnected or suspended is reported
/// as <see cref="CL.Data.Routing.ReplicaProbe.Broken"/>.
/// </remarks>
public sealed class SqlServerReplicaProbe : CL.Data.Routing.ReplicaProbe, CL.Data.Routing.IReplicaRecoveryProbe, CL.Data.Routing.ISynchronousWriterProbe
{
    /// <inheritdoc />
    public string SynchronousWriterSql => """
        SELECT CONVERT(varchar(36),self.group_database_id), CONVERT(varchar(36),self.replica_id) FROM sys.dm_hadr_database_replica_states self
        WHERE self.is_local = 1 AND self.database_id = DB_ID() AND sys.fn_hadr_is_primary_replica(DB_NAME()) = 1
          AND EXISTS (SELECT 1 FROM sys.dm_hadr_database_replica_states d
            JOIN sys.availability_groups g ON g.group_id = d.group_id
            JOIN sys.availability_replicas r ON r.replica_id = d.replica_id
            WHERE d.group_database_id = self.group_database_id AND d.is_local = 0 AND d.is_suspended = 0
              AND g.cluster_type IN (0,2) AND g.required_synchronized_secondaries_to_commit >= 1
              AND d.synchronization_state = 2 AND r.availability_mode = 1)
          AND (SELECT delayed_durability FROM sys.databases WHERE database_id = DB_ID()) = 0
        """;

    /// <inheritdoc />
    public string WriterCheckpointSql => """
        SELECT CONVERT(varchar(36),replica_id), CONVERT(varchar(36),group_database_id), CONVERT(varchar(32),last_commit_lsn)
        FROM sys.dm_hadr_database_replica_states
        WHERE is_local = 1 AND database_id = DB_ID() AND is_primary_replica = 1
        """;

    /// <inheritdoc />
    public string ReplicaAppliedSql => """
        SELECT CASE WHEN EXISTS (
          SELECT 1 FROM sys.dm_hadr_database_replica_states d
          JOIN sys.dm_hadr_availability_group_states g ON g.group_id = d.group_id
          JOIN sys.availability_replicas w ON w.group_id = g.group_id AND w.replica_server_name = g.primary_replica
          WHERE d.is_local = 1 AND d.database_id = DB_ID() AND d.is_primary_replica = 0 AND d.is_suspended = 0
            AND w.replica_id = CONVERT(uniqueidentifier,@p0) AND d.group_database_id = CONVERT(uniqueidentifier,@p1)
            AND d.last_redone_lsn >= CONVERT(numeric(25,0),@p2)) THEN 1 ELSE 0 END
        """;

    /// <inheritdoc />
    public override string Sql =>
        "SELECT secondary_lag_seconds, synchronization_state_desc, is_suspended, is_primary_replica, redo_queue_size, redo_rate " +
        "FROM sys.dm_hadr_database_replica_states WHERE is_local = 1 AND database_id = DB_ID()";

    /// <inheritdoc />
    public override ValueTask<long?> ReadLagMsAsync(System.Data.Common.DbDataReader reader, CancellationToken ct)
    {
        var state = reader.GetOrdinal("synchronization_state_desc") is var i && !reader.IsDBNull(i) ? reader.GetString(i) : null;
        if (state is "NOT SYNCHRONIZING" or "REVERTING" or "INITIALIZING") return ValueTask.FromResult<long?>(Broken);
        // Suspended data movement shows a lag of 0 while the replica falls behind.
        if (Number(reader, "is_suspended") is > 0) return ValueTask.FromResult<long?>(Broken);
        if (Number(reader, "secondary_lag_seconds") is { } lag && lag >= 0) return ValueTask.FromResult<long?>((long)(lag * 1000));
        if (Number(reader, "is_primary_replica") is > 0) return ValueTask.FromResult<long?>(null);

        // On the secondary itself: the redo queue (KB) and the redo rate (KB/s).
        if (Number(reader, "redo_queue_size") is not { } queue) return ValueTask.FromResult<long?>(null);
        if (queue <= 0) return ValueTask.FromResult<long?>(0);
        return ValueTask.FromResult<long?>(Number(reader, "redo_rate") is { } rate && rate > 0 ? (long)Math.Ceiling(queue / rate * 1000) : null);
    }
}

/// <summary>
/// SQL Server plans through <c>SET SHOWPLAN_TEXT</c>: the statement is compiled, not executed. Showplan returns nothing for a
/// parameterized RPC call, so the parameters are declared as variables of the same types in a plain batch.
/// </summary>
public sealed class SqlServerExplainer : CL.Data.Telemetry.QueryExplainer
{
    /// <inheritdoc />
    public override async Task<string?> ExplainAsync(CL.Data.Telemetry.ExplainSession session, CancellationToken ct)
    {
        var batch = new System.Text.StringBuilder();
        foreach (var parameter in session.Parameters().OfType<SqlParameter>())
        {
            var name = parameter.ParameterName.StartsWith('@') ? parameter.ParameterName : "@" + parameter.ParameterName;
            batch.Append("DECLARE ").Append(name).Append(' ').Append(TypeOf(parameter)).Append(";\n");
        }
        batch.Append(session.Sql);

        await session.ExecuteAsync("SET SHOWPLAN_TEXT ON", ct).ConfigureAwait(false);
        try
        {
            var lines = await session.ReadAsync(batch.ToString(), withParameters: false, ct).ConfigureAwait(false);
            return string.Join('\n', lines.Where(l => !l.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            await session.ExecuteAsync("SET SHOWPLAN_TEXT OFF", CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static string TypeOf(SqlParameter p) => p.SqlDbType switch
    {
        System.Data.SqlDbType.NVarChar or System.Data.SqlDbType.VarChar or System.Data.SqlDbType.NChar or System.Data.SqlDbType.Char
            or System.Data.SqlDbType.VarBinary or System.Data.SqlDbType.Binary =>
            $"{p.SqlDbType.ToString().ToLowerInvariant()}({(p.Size is > 0 and <= 8000 ? p.Size.ToString(CultureInfo.InvariantCulture) : "max")})",
        System.Data.SqlDbType.Decimal => $"decimal({(p.Precision > 0 ? p.Precision : (byte)38)},{p.Scale})",
        System.Data.SqlDbType.DateTime2 or System.Data.SqlDbType.DateTimeOffset or System.Data.SqlDbType.Time =>
            $"{p.SqlDbType.ToString().ToLowerInvariant()}({(p.Scale > 0 ? p.Scale : (byte)7)})",
        System.Data.SqlDbType.Structured or System.Data.SqlDbType.Udt or System.Data.SqlDbType.Variant => "sql_variant",
        _ => p.SqlDbType.ToString().ToLowerInvariant(),
    };
}

/// <summary>
/// SQL Server bulk copy through <c>SqlBulkCopy</c> (streamed, identity kept on request). It behaves like ordinary inserts:
/// CHECK and foreign key constraints are validated (and stay trusted), INSERT triggers fire and NULLs are stored as NULL.
/// </summary>
public sealed class SqlServerBulkCopier : CL.Data.Bulk.BulkCopier
{
    /// <inheritdoc />
    public override async Task<long?> CopyAsync(CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        // A bulk load skips constraints and triggers unless asked: rows past BulkThreshold must not behave differently.
        var options = SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers | SqlBulkCopyOptions.KeepNulls
            | (request.KeepIdentity ? SqlBulkCopyOptions.KeepIdentity : SqlBulkCopyOptions.Default);
        using var bulk = new SqlBulkCopy((SqlConnection)request.Connection, options, (SqlTransaction?)request.Transaction)
        {
            DestinationTableName = request.QuotedTable,
            BulkCopyTimeout = request.TimeoutSeconds,
            EnableStreaming = true,
        };
        foreach (var column in request.Columns) bulk.ColumnMappings.Add(column, column);
        var scales = await TimeScalesAsync(request, ct).ConfigureAwait(false);
        var reader = scales.Count == 0 ? request.CreateReader()
            : request.CreateReader((c, value) => scales.TryGetValue(c, out var scale) ? SqlServerTimeRounding.Round(value, scale) : value);
        await using var readerLifetime = reader.ConfigureAwait(false);
        await bulk.WriteToServerAsync(reader, ct).ConfigureAwait(false);
        return bulk.RowsCopied64;
    }

    /// <summary>
    /// The fractional digits of each time column that keeps fewer than seven, by index. SqlBulkCopy cuts the digits the
    /// column does not keep; the server rounds them in an insert.
    /// </summary>
    private static async Task<Dictionary<int, int>> TimeScalesAsync(CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        Dictionary<int, int> scales = [];
        if (!request.Maps.Any(m => SqlServerTimeRounding.Applies(m.Converter?.StoreType ?? m.ValueType))) return scales;
        var command = new SqlCommand(
            "SELECT name, scale FROM sys.columns WHERE object_id = OBJECT_ID(@table) AND TYPE_NAME(system_type_id) IN ('datetime2', 'datetimeoffset', 'time') AND scale < 7",
            (SqlConnection)request.Connection, (SqlTransaction?)request.Transaction)
        {
            CommandTimeout = request.TimeoutSeconds,
        };
        await using var lifetime = command.ConfigureAwait(false);
        command.Parameters.Add(new SqlParameter("@table", SqlDbType.NVarChar, 4000) { Value = request.QuotedTable });
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            for (var c = 0; c < request.Columns.Count; c++)
                if (string.Equals(request.Columns[c], reader.GetString(0), StringComparison.OrdinalIgnoreCase)) scales[c] = reader.GetByte(1);
        return scales;
    }
}
