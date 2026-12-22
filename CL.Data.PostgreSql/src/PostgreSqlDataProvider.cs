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
using Npgsql;
using NpgsqlTypes;

namespace CL.Data.PostgreSql;

/// <summary>The PostgreSQL provider for CL.Data (Npgsql).</summary>
public sealed class PostgreSqlDataProvider : DataProvider
{
    /// <summary>Provider name used in configuration.</summary>
    public const string ProviderName = "postgresql";

    /// <summary>The shared instance.</summary>
    public static PostgreSqlDataProvider Instance { get; } = new();

    private PostgreSqlDataProvider() { }

    /// <inheritdoc />
    public override string Name => ProviderName;

    /// <inheritdoc />
    public override int DefaultPort => 5432;

    /// <inheritdoc />
    public override ProviderCapabilities Capabilities { get; } = new()
    {
        ErrorAbortsTransaction = true,
        ParameterLimit = 65535,
        MaxIdentifierLength = 63,
        Returning = true,
        ReturningPreservesOrder = true,
        NativeUpsert = true,
        Schemas = true,
        RowLocks = true,
        SkipLocked = true,
        NoWait = true,
        AdvisoryLocks = true,
        DbBatch = true,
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
    public override SqlDialect Dialect { get; } = new PostgreSqlSqlDialect();

    /// <inheritdoc />
    public override ITypeMapper Types { get; } = new PostgreSqlTypeMapper();

    /// <inheritdoc/>
    public override string? GetColumnCollation(ColumnMap column) => column.Hint<PostgresColumnAttribute>()?.Collation;

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, string> TableOptions(EntityMap map, DataConnectionConfig config) => PostgreSqlTableOptions.For(map);

    /// <inheritdoc />
    public override IErrorClassifier Errors { get; } = new PostgreSqlErrorClassifier();

    /// <inheritdoc />
    public override CL.Data.Schema.DdlGenerator Ddl => field ??= new PostgreSqlDdlGenerator(Dialect);

    /// <inheritdoc />
    public override CL.Data.Schema.SchemaIntrospector Introspector { get; } = new PostgreSqlSchemaIntrospector();

    /// <inheritdoc />
    public override CL.Data.Routing.ReplicaProbe ReplicaProbe { get; } = new PostgreSqlReplicaProbe();

    /// <inheritdoc />
    public override string ServerVersionSql => "SHOW server_version";

    /// <inheritdoc />
    public override CL.Data.Bulk.BulkCopier BulkCopier { get; } = new PostgreSqlBulkCopier();

    /// <inheritdoc />
    public override CL.Data.Telemetry.QueryExplainer Explainer { get; } = new CL.Data.Telemetry.PrefixExplainer("EXPLAIN ");

    /// <inheritdoc />
    public override CL.Data.Admin.DatabaseAdmin DatabaseAdmin { get; } = new PostgreSqlDatabaseAdmin();

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText TryLockSql(string name) => $"SELECT pg_try_advisory_lock(hashtextextended({name}, 0))";

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText UnlockSql(string name) => $"SELECT pg_advisory_unlock(hashtextextended({name}, 0))";

    /// <inheritdoc />
    public override string? GetDefaultSchema(DataConnectionConfig config) => config.PostgreSql?.DefaultSchema ?? "public";

    /// <inheritdoc />
    public override string NormalizeStoreType(string storeType)
    {
        var type = CL.Data.Schema.StoreTypeNormalizer.PostgreSqlTimes(base.NormalizeStoreType(storeType));
        foreach (var (alias, canonical) in TypeAliases)
        {
            if (type == alias) return canonical;
            if (type.StartsWith(alias + "(", StringComparison.Ordinal)) return canonical + type[alias.Length..];
        }
        return type;
    }

    // Identity pseudo-types and the long names pg_catalog reports, mapped to the names the type mapper writes.
    private static readonly (string Alias, string Canonical)[] TypeAliases =
    [
        ("bigserial", "bigint"), ("serial", "integer"), ("smallserial", "smallint"),
        ("int8", "bigint"), ("int4", "integer"), ("int2", "smallint"), ("int", "integer"),
        ("character varying", "varchar"), ("character", "char"), ("bool", "boolean"),
        ("timestamp with time zone", "timestamptz"), ("timestamp without time zone", "timestamp"),
        ("time without time zone", "time"), ("float8", "double precision"), ("float4", "real"), ("decimal", "numeric"),
    ];

    /// <inheritdoc />
    public override Result<string> BuildConnectionString(DataConnectionConfig config, NodeEndpoint node)
    {
        NpgsqlConnectionStringBuilder builder;
        DbConnectionStringBuilder? settings = null;
        try
        {
            settings = new DbConnectionStringBuilder { ConnectionString = node.ConnectionString ?? "" };
            // Accept connection strings from Npgsql 10, including strings that explicitly disabled multiplexing.
            settings.Remove("Multiplexing");
            settings.Remove("Write Coalescing Buffer Threshold Bytes");
            settings.Remove("WriteCoalescingBufferThresholdBytes");
            builder = new NpgsqlConnectionStringBuilder(settings.ConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            return DataErrors.InvalidConnectionString("PostgreSQL", settings?.ConnectionString ?? node.ConnectionString, ex, static () => new NpgsqlConnectionStringBuilder(), config.IncludeSensitiveErrorDetails);
        }

        var options = config.PostgreSql ?? new PostgreSqlOptions();
        if (!string.IsNullOrWhiteSpace(node.Host))
        {
            var hosts = node.IsPrimary ? [node.Host, .. config.FailoverHosts] : new List<string> { node.Host };
            builder.Host = string.Join(",", hosts);
            // With several hosts, the primary connection must land on the writable server.
            if (hosts.Count > 1) builder.TargetSessionAttributes = "primary";
        }
        if (node.Port is { } port) builder.Port = port;
        if (!string.IsNullOrWhiteSpace(config.Database)) builder.Database = config.Database;
        if (!string.IsNullOrEmpty(node.Username)) builder.Username = node.Username;
        if (!string.IsNullOrEmpty(node.Password)) builder.Password = node.Password;

        builder.Pooling = config.Pooling;
        builder.MinPoolSize = config.MinPoolSize;
        builder.MaxPoolSize = config.MaxPoolSize;
        builder.ConnectionLifetime = config.ConnectionLifetimeSeconds;
        builder.Timeout = Math.Min(config.ConnectTimeoutSeconds, 1024);
        builder.CommandTimeout = config.CommandTimeoutSeconds;
        builder.MaxAutoPrepare = config.PrepareStatements ? options.MaxAutoPrepare : 0;
        builder.AutoPrepareMinUsages = Math.Max(1, options.AutoPrepareMinUsages);
        // Npgsql's reset on close (DISCARD ALL or its equivalent) costs server work on every command; with WhenDirty CL.Data
        // resets only dirty sessions.
        builder.NoResetOnClose = options.ConnectionReset != ConnectionResetMode.Always;
        if (config.IncludeSensitiveErrorDetails) builder.IncludeErrorDetail = true;

        switch (config.SslMode)
        {
            case DataSslMode.Disable: builder.SslMode = SslMode.Disable; break;
            case DataSslMode.Prefer: builder.SslMode = SslMode.Prefer; break;
            case DataSslMode.Require: builder.SslMode = SslMode.Require; break;
            case DataSslMode.VerifyCA: builder.SslMode = SslMode.VerifyCA; break;
            case DataSslMode.VerifyFull: builder.SslMode = SslMode.VerifyFull; break;
        }
        if (!string.IsNullOrWhiteSpace(config.SslCaCertificatePath)) builder.RootCertificate = config.SslCaCertificatePath;
        return builder.ConnectionString;
    }

    /// <inheritdoc />
    public override string? WithPassword(string connectionString, string password) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Password = password }.ConnectionString;

    /// <inheritdoc />
    public override DbDataSource CreateDataSource(DataConnectionConfig config, NodeEndpoint node, string connectionString)
    {
        var source = NpgsqlDataSource.Create(connectionString);
        DataSources.Add(source, Registered);
        return source;
    }

    // The data sources this provider created, so a connection's pool can be found again. NpgsqlConnection.ClearPool and
    // ClearAllPools only know the pools Npgsql makes for connections created from a connection string; a data source's pool
    // is cleared through the data source alone, and a connection does not say which one it came from. Entries go away with
    // their data source.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NpgsqlDataSource, object> DataSources = new();
    private static readonly object Registered = new();

    /// <summary>
    /// Clears the pool <paramref name="connection"/> came from: idle sessions close now, sessions in use (this one included)
    /// close when they are returned. Data sources sharing the connection string are cleared together.
    /// </summary>
    internal static void ClearPoolOf(NpgsqlConnection connection)
    {
        // A data source's connections report the data source's connection string.
        var connectionString = connection.ConnectionString;
        foreach (var (source, _) in DataSources)
        {
            if (!string.Equals(source.ConnectionString, connectionString, StringComparison.Ordinal)) continue;
            try { source.Clear(); }
            catch (ObjectDisposedException) { /* its sessions are closed already */ }
        }
        NpgsqlConnection.ClearPool(connection);   // a connection made from a connection string
    }

    /// <summary>Clears the pools of every data source connected to <paramref name="database"/> on <paramref name="host"/>:<paramref name="port"/>.</summary>
    internal static void ClearPoolsOf(string database, string? host, int port)
    {
        foreach (var (source, _) in DataSources)
        {
            try
            {
                var target = new NpgsqlConnectionStringBuilder(source.ConnectionString);
                if (string.Equals(target.Database, database, StringComparison.Ordinal)
                    && string.Equals(target.Host, host, StringComparison.OrdinalIgnoreCase) && target.Port == port)
                    source.Clear();
            }
            catch (ObjectDisposedException) { /* its sessions are closed already */ }
        }
    }

    // Raw statements that leave no session state: one plain query, DML or DDL statement without advisory locks, set_config or
    // temporary objects (TEMP, TEMPORARY, or anything in the pg_temp schema). Anything else (SET, RESET, DISCARD, BEGIN/START, LOCK, LISTEN, PREPARE, DECLARE, DO, CALL, COPY,
    // several statements) may change the session. '@' is an operator here (@>, <@), not a variable.
    private static readonly SessionSqlRules SessionRules = new(
        ["SELECT", "WITH", "VALUES", "TABLE", "SHOW", "EXPLAIN", "INSERT", "UPDATE", "DELETE", "MERGE",
         "CREATE", "ALTER", "DROP", "TRUNCATE", "COMMENT", "ANALYZE", "REINDEX", "CLUSTER", "GRANT", "REVOKE"],
        ["pg_advisory_lock", "pg_advisory_lock_shared", "pg_try_advisory_lock", "pg_try_advisory_lock_shared", "set_config",
         "TEMP", "TEMPORARY", "pg_temp"],
        parameterPrefix: '@', lexicon: SqlLexicon.PostgreSql, atIsVariable: false);

    /// <inheritdoc />
    public override bool ResetsDirtySessions(DataConnectionConfig config) =>
        config.Pooling && (config.PostgreSql?.ConnectionReset ?? ConnectionResetMode.WhenDirty) == ConnectionResetMode.WhenDirty;

    /// <inheritdoc />
    public override bool MayChangeSession(string sql) => SessionRules.MayChangeSession(sql);

    /// <inheritdoc />
    /// <remarks>
    /// The statements Npgsql itself sends on close when the connection has prepared statements: everything but the prepared
    /// statements is reset (auto-prepared statements stay valid, so Npgsql's cache of them stays correct). An open transaction
    /// left by a raw <c>BEGIN</c> is rolled back first (a <c>ROLLBACK</c> outside one only warns).
    /// </remarks>
    public override async Task ResetSessionAsync(DbConnection connection, DataConnectionConfig config, bool handedToUser, CancellationToken ct)
    {
        var command = ((NpgsqlConnection)connection).CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText =
                "ROLLBACK; CLOSE ALL; SET SESSION AUTHORIZATION DEFAULT; RESET ALL; UNLISTEN *; SELECT pg_advisory_unlock_all(); DISCARD SEQUENCES; DISCARD TEMP";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Clears the pool of the data source the connection came from: idle sessions close, and sessions in use (this one) close
    /// when they are returned.
    /// </remarks>
    public override Task DiscardSessionAsync(DbConnection connection, DataConnectionConfig config, CancellationToken ct)
    {
        ClearPoolOf((NpgsqlConnection)connection);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void Validate(DataConnectionConfig config, string path, List<ConfigFieldError> errors)
    {
        if (config.PostgreSql is { DefaultSchema: { Length: 0 } })
            errors.Add(new($"{path}.postgreSql.defaultSchema", "A default schema is required."));
    }
}

/// <summary>
/// PostgreSQL type mapping: native <c>boolean</c>, <c>uuid</c>, <c>timestamptz</c> (UTC), <c>jsonb</c> and <c>bytea</c>.
/// Parameters for JSON columns are typed <c>jsonb</c>; time values are sent as UTC (Npgsql rejects other offsets for
/// <c>timestamptz</c>).
/// </summary>
public sealed class PostgreSqlTypeMapper : ITypeMapper
{
    /// <inheritdoc />
    public string GetStoreType(ColumnMap column, DataConnectionConfig config)
    {
        if (column.Hint<PostgresColumnAttribute>()?.Type is { } hinted) return hinted;
        if (column.NativeType is { } native) return native;
        var size = column.Size > 0 ? column.Size : config.DefaultStringSize;
        var fraction = column.Precision is >= 0 and <= 6 ? column.Precision : 6;
        var identity = column.Has(ColumnRoles.Identity);
        return column.DataType switch
        {
            DataType.Boolean => "boolean",
            DataType.TinyInt or DataType.SmallInt => identity ? "smallserial" : "smallint",
            DataType.Int => identity ? "serial" : "integer",
            DataType.BigInt => identity ? "bigserial" : "bigint",
            DataType.Decimal => string.Create(CultureInfo.InvariantCulture,
                $"numeric({(column.Precision > 0 ? column.Precision : 18)},{(column.Scale >= 0 ? column.Scale : 2)})"),
            DataType.Real => "real",
            DataType.Double => "double precision",
            DataType.String when column.Size < 0 => "text",
            DataType.String => string.Create(CultureInfo.InvariantCulture, $"varchar({size})"),
            DataType.FixedString => string.Create(CultureInfo.InvariantCulture, $"char({(column.Size > 0 ? column.Size : 1)})"),
            DataType.Text or DataType.Xml => column.DataType == DataType.Xml ? "xml" : "text",
            DataType.Binary or DataType.FixedBinary or DataType.Blob => "bytea",
            DataType.Guid => "uuid",
            DataType.Date => "date",
            DataType.Time => string.Create(CultureInfo.InvariantCulture, $"time({fraction})"),
            DataType.DateTime or DataType.DateTimeOffset => string.Create(CultureInfo.InvariantCulture, $"timestamptz({fraction})"),
            DataType.Interval => "interval",
            DataType.Json => "jsonb",
            DataType.RowVersion => "bigint",
            DataType.Geometry or DataType.Geography => "bytea",
            _ => string.Create(CultureInfo.InvariantCulture, $"varchar({size})"),
        };
    }

    /// <inheritdoc />
    public DbParameter CreateParameter<TValue>(string name, TValue value, ColumnMap? column)
    {
        var plainTimestamp = IsPlainTimestamp(column);
        var parameter = value switch
        {
            null => new NpgsqlParameter(name, DBNull.Value),
            // Without a time zone the column stores the UTC wall clock. Sent as timestamptz, the server would shift the
            // value by the session's time zone.
            DateTime or DateTimeOffset when plainTimestamp => new NpgsqlParameter<DateTime>(name, NpgsqlDbType.Timestamp)
            {
                TypedValue = (DateTime)GetStoreValue(value, column),
            },
            DateTimeOffset dto => new NpgsqlParameter<DateTimeOffset>(name, dto.ToUniversalTime()),
            DateTime dt => new NpgsqlParameter<DateTime>(name, dt.Kind switch
            {
                DateTimeKind.Utc => dt,
                DateTimeKind.Local => dt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
            }),
            // PostgreSQL has no unsigned types and Npgsql does not accept them: send the next wider signed one.
            uint u => new NpgsqlParameter<long>(name, u),
            ushort u => new NpgsqlParameter<int>(name, u),
            sbyte s => new NpgsqlParameter<short>(name, s),
            ulong u and <= long.MaxValue => new NpgsqlParameter<long>(name, (long)u),
            ulong u => new NpgsqlParameter<decimal>(name, u),
            _ => new NpgsqlParameter<TValue>(name, value),
        };
        if (column?.DataType == DataType.Json) parameter.NpgsqlDbType = NpgsqlDbType.Jsonb;
        else if (column is not null && (column.DataType == DataType.Xml || "xml".Equals(DeclaredType(column), StringComparison.OrdinalIgnoreCase))) parameter.NpgsqlDbType = NpgsqlDbType.Xml;
        // char(n) pads with spaces and ignores them when it is compared with a char(n), but not with a text.
        else if (value is string or char && column is not null && IsFixedText(column)) parameter.NpgsqlDbType = NpgsqlDbType.Char;
        return parameter;
    }

    /// <inheritdoc />
    public object GetStoreValue<TValue>(TValue value, ColumnMap? column) => value switch
    {
        null => DBNull.Value,
        DateTimeOffset dto when IsPlainTimestamp(column) => dto.DateTime - dto.Offset,
        DateTimeOffset dto => dto.ToUniversalTime(),
        DateTime dt => DateTime.SpecifyKind(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt,
            IsPlainTimestamp(column) ? DateTimeKind.Unspecified : DateTimeKind.Utc),
        uint u => (long)u,
        ushort u => (int)u,
        sbyte s => (short)s,
        ulong u and <= long.MaxValue => (long)u,
        ulong u => (decimal)u,
        _ => value,
    };

    private static bool IsFixedText(ColumnMap column) => DeclaredType(column) is { } type
        ? type.TrimStart().StartsWith("char(", StringComparison.OrdinalIgnoreCase) || type.TrimStart().StartsWith("character(", StringComparison.OrdinalIgnoreCase)
        : column.DataType == DataType.FixedString;

    private static string? DeclaredType(ColumnMap column) => column.Hint<PostgresColumnAttribute>()?.Type ?? column.NativeType;

    /// <summary>True for a column declared as <c>timestamp</c> (without time zone) through its native type.</summary>
    private static bool IsPlainTimestamp(ColumnMap? column) =>
        column is not null && DeclaredType(column) is { } type &&
        type.TrimStart().StartsWith("timestamp", StringComparison.OrdinalIgnoreCase) &&
        !type.Contains("timestamptz", StringComparison.OrdinalIgnoreCase) && !type.Contains("with time zone", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Maps PostgreSQL SQLSTATE codes to CL.Data errors.</summary>
public sealed class PostgreSqlErrorClassifier : IErrorClassifier
{
    /// <inheritdoc />
    public ErrorClassification Classify(Exception exception)
    {
        if (exception is PostgresException pg)
        {
            var details = $"PostgreSQL SQLSTATE {pg.SqlState}." + (pg.ConstraintName is null ? "" : $" Constraint: {pg.ConstraintName}.");
            if (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
                details = DataErrors.WithConstraint(details, pg.ConstraintName, pg.TableName, pg.ColumnName is null ? null : [pg.ColumnName]);
            return pg.SqlState switch
            {
                "23505" => new(DataErrors.DuplicateKey("A row with the same key already exists.", details), false),
                "23503" or "23001" => new(DataErrors.ForeignKeyViolation("A foreign key constraint rejected the change.", details), false),
                "23502" or "23514" or "23P01" => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
                "22001" or "22003" or "22008" => new(DataErrors.ValueOutOfRange(details), false),
                // A serialization failure is retried like a deadlock: the transaction can succeed on a new attempt.
                "40P01" or "40001" => new(DataErrors.Deadlock(details), true),
                "55P03" => new(DataErrors.LockNotAcquired("A requested row is locked by another transaction.", details), false),
                "57014" => new(DataErrors.Timeout("The PostgreSQL statement was cancelled or timed out.", details), true),
                "28000" or "28P01" or "42501" => new(DataErrors.AccessDenied("The database refused the credentials or permission.", details), false),
                "25006" => new(DataErrors.Unavailable("The PostgreSQL server is read-only (a standby or failover in progress).", details), true),
                "57P01" or "57P02" or "57P03" or "53300" => new(DataErrors.Unavailable("The PostgreSQL server is not accepting connections.", details), true),
                _ when pg.SqlState.StartsWith("23", StringComparison.Ordinal) => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
                _ when pg.SqlState.StartsWith("08", StringComparison.Ordinal) =>
                    new(DataErrors.Unavailable("The PostgreSQL server could not be reached.", details), true),
                _ => new(DataErrors.ProviderError("The PostgreSQL operation failed.", details), pg.IsTransient),
            };
        }

        if (exception is NpgsqlException npgsql)
        {
            return npgsql.InnerException is TimeoutException
                ? new(DataErrors.Timeout("The PostgreSQL operation timed out.", DataErrors.DriverExceptionContext(npgsql)), true)
                : new(DataErrors.Unavailable("The PostgreSQL server could not be reached.", DataErrors.DriverExceptionContext(npgsql)), npgsql.IsTransient);
        }

        return new(DataErrors.FromDriverException(exception), exception is TimeoutException);
    }
}

/// <summary>CodeLogic library that registers the PostgreSQL provider with CL.Data.</summary>
public sealed class PostgreSqlDataLibrary : ILibrary
{
    /// <inheritdoc />
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Data.PostgreSql",
        Name = "CL.Data PostgreSQL provider",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "PostgreSQL provider for CL.Data (Npgsql).",
        Author = "Zyntal.com",
        Tags = ["database", "postgresql", "cl.data"],
        Dependencies = [LibraryDependency.Required("CL.Data")],
    };

    /// <inheritdoc />
    public Task OnConfigureAsync(LibraryContext context)
    {
        var registered = DataProviderRegistry.Register(PostgreSqlDataProvider.Instance);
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
    public Task<HealthStatus> HealthCheckAsync() => Task.FromResult(HealthStatus.Healthy("PostgreSQL provider registered"));

    /// <inheritdoc />
    public void Dispose() { }
}

/// <summary>
/// PostgreSQL replica lag: 0 on a primary or when everything received is replayed, otherwise the age of the last replayed
/// transaction (<c>pg_last_xact_replay_timestamp()</c>; unknown while nothing was replayed since the standby started).
/// A streaming standby whose WAL receiver is not running (<c>pg_stat_wal_receiver</c>) has lost its primary and is reported
/// as <see cref="CL.Data.Routing.ReplicaProbe.Broken"/>: everything it received is replayed, however far the primary is ahead.
/// </summary>
/// <remarks>
/// A standby that never streamed (<c>pg_last_wal_receive_lsn()</c> is NULL: WAL comes from an archive) has no WAL receiver
/// by design and is measured by the age of its last replayed transaction. The receiver's <c>status</c> is only visible to
/// members of <c>pg_read_all_stats</c>; other users see whether a receiver process exists, which is what is used then.
/// </remarks>
public sealed class PostgreSqlReplicaProbe : CL.Data.Routing.ReplicaProbe, CL.Data.Routing.IReplicaRecoveryProbe, CL.Data.Routing.ISynchronousWriterProbe,
    CL.Data.Routing.IReplicaPositionProbe
{
    /// <inheritdoc />
    public string PrimaryPositionSql => "SELECT CAST(CASE WHEN pg_is_in_recovery() THEN pg_last_wal_replay_lsn() ELSE pg_current_wal_lsn() END AS text)";

    /// <inheritdoc />
    public string ReachedSql(string parameter) =>
        $"SELECT CASE WHEN NOT pg_is_in_recovery() OR pg_last_wal_replay_lsn() >= CAST({parameter} AS pg_lsn) THEN 1 ELSE 0 END";

    /// <inheritdoc />
    public void ObserveCommitWarnings(DbConnection connection)
    {
        if (connection is NpgsqlConnection npgsql) npgsql.Notice += OnNotice;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DbConnection, object> Unconfirmed = new();

    /// <summary>PostgreSQL sends a warning followed by command success when a synchronous commit wait is cancelled.</summary>
    private static void OnNotice(object sender, NpgsqlNoticeEventArgs args)
    {
        if (args.Notice.Routine == "SyncRepWaitForLSN")
            Unconfirmed.GetOrCreateValue((DbConnection)sender);
    }

    /// <inheritdoc />
    public bool HasUnconfirmedCommit(DbConnection connection) => Unconfirmed.Remove(connection);

    /// <inheritdoc />
    public string SynchronousWriterSql => """
        SELECT system_identifier::text, left(pg_walfile_name(pg_current_wal_insert_lsn()),8) FROM pg_control_system()
        WHERE NOT pg_is_in_recovery() AND current_setting('transaction_read_only') = 'off'
          AND current_setting('client_min_messages') <> 'error'
          AND current_setting('fsync') = 'on' AND current_setting('synchronous_commit') IN ('on','remote_apply')
          AND current_setting('synchronous_standby_names') <> ''
          AND EXISTS (SELECT 1 FROM pg_stat_replication WHERE state = 'streaming' AND sync_state IN ('sync','quorum'))
        """;

    /// <inheritdoc />
    public string WriterCheckpointSql => """
        SELECT left(pg_walfile_name(pg_current_wal_insert_lsn()), 8),
               system_identifier::text, pg_current_wal_insert_lsn()::text
        FROM pg_control_system() WHERE NOT pg_is_in_recovery()
        """;

    /// <inheritdoc />
    public string ReplicaAppliedSql => """
        SELECT CASE WHEN pg_is_in_recovery() AND system_identifier::text = @p1
           AND EXISTS (SELECT 1 FROM pg_stat_wal_receiver WHERE status = 'streaming'
                       AND lpad(upper(to_hex(received_tli)), 8, '0') = @p0)
           AND pg_last_wal_replay_lsn() >= CAST(@p2 AS pg_lsn)
           THEN 1 ELSE 0 END FROM pg_control_system()
        """;

    /// <inheritdoc />
    public override string Sql =>
        "SELECT CASE WHEN NOT pg_is_in_recovery() THEN 0 " +
        "WHEN pg_last_wal_receive_lsn() <= pg_last_wal_replay_lsn() THEN 0 " +
        "ELSE EXTRACT(EPOCH FROM (now() - pg_last_xact_replay_timestamp())) * 1000 END AS lag_ms, " +
        "CASE WHEN pg_is_in_recovery() AND pg_last_wal_receive_lsn() IS NOT NULL AND NOT EXISTS " +
        "(SELECT 1 FROM pg_stat_wal_receiver WHERE pid IS NOT NULL AND (status IS NULL OR status = 'streaming')) " +
        "THEN 1 ELSE 0 END AS receiver_stopped";

    /// <inheritdoc />
    public override ValueTask<long?> ReadLagMsAsync(System.Data.Common.DbDataReader reader, CancellationToken ct)
    {
        if (Number(reader, "receiver_stopped") is > 0) return ValueTask.FromResult<long?>(Broken);
        // The replay timestamp is the primary's commit time: with clock skew the difference can be negative.
        return ValueTask.FromResult(Number(reader, "lag_ms") is { } ms ? (long?)(long)Math.Max(0, ms) : null);
    }
}

/// <summary>
/// PostgreSQL bulk copy through <c>COPY ... FROM STDIN (FORMAT BINARY)</c>. Each value is written with the column's own type
/// (read from <c>pg_attribute</c>), so numeric, timestamp, uuid, jsonb and enum columns get exactly their binary form.
/// </summary>
public sealed class PostgreSqlBulkCopier : CL.Data.Bulk.BulkCopier
{
    /// <inheritdoc />
    public override async Task<long?> CopyAsync(CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)request.Connection;
        var identities = request.KeepIdentity
            ? request.Columns.Where((_, i) => request.Maps[i].Has(CL.Data.Mapping.ColumnRoles.Identity)).ToArray()
            : [];
        if (identities.Length == 0) return await ImportAsync(connection, request, ct).ConfigureAwait(false);

        var owned = request.Transaction is null ? await connection.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        var transaction = owned ?? (NpgsqlTransaction)request.Transaction!;
        var savepoint = owned is null ? $"cl_bulk_{Guid.NewGuid():N}" : null;
        if (savepoint is not null) await transaction.SaveAsync(savepoint, ct).ConfigureAwait(false);
        try
        {
            // Keep ordinary inserts and other bulk imports from interleaving with the sequence restart.
            var command = new NpgsqlCommand($"LOCK TABLE {request.QuotedTable} IN SHARE ROW EXCLUSIVE MODE", connection, transaction)
            {
                CommandTimeout = request.TimeoutSeconds,
            };
            await using var lifetime = command.ConfigureAwait(false);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            var rows = await ImportAsync(connection, request, ct).ConfigureAwait(false);
            foreach (var column in identities)
                await AdvanceIdentityAsync(command, request, column, ct).ConfigureAwait(false);
            if (owned is not null) await owned.CommitAsync(ct).ConfigureAwait(false);
            else await transaction.ReleaseAsync(savepoint!, ct).ConfigureAwait(false);
            return rows;
        }
        catch
        {
            if (savepoint is not null)
            {
                await transaction.RollbackAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                await transaction.ReleaseAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task AdvanceIdentityAsync(NpgsqlCommand command, CL.Data.Bulk.BulkCopyRequest request, string column, CancellationToken ct)
    {
        command.CommandText = "SELECT pg_get_serial_sequence($1, $2)";
        command.Parameters.Clear();
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = request.QuotedTable });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = column });
        var sequence = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        if (sequence is null) return;

        var quotedColumn = request.Database.Provider.Dialect.QuoteIdentifier(column);
        // PostgreSQL returns a qualified, quoted sequence identifier. Read its state even before nextval has been called.
        command.CommandText = $"""
            SELECT stat.last_value, stat.is_called, s.seqincrement, s.seqmin, s.seqmax, s.seqcache,
                   (SELECT CASE WHEN s.seqincrement > 0 THEN MAX({quotedColumn}) ELSE MIN({quotedColumn}) END FROM {request.QuotedTable})
            FROM {sequence} stat CROSS JOIN pg_sequence s
            WHERE s.seqrelid = to_regclass($1)
            """;
        command.Parameters.Clear();
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = sequence });
        decimal restart;
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) || reader.IsDBNull(6)) return;
            var last = (decimal)reader.GetInt64(0);
            var called = reader.GetBoolean(1);
            var increment = (decimal)reader.GetInt64(2);
            var boundary = Convert.ToInt64(reader.GetValue(6), System.Globalization.CultureInfo.InvariantCulture);
            restart = called ? last + increment : last;
            var steps = decimal.Floor((boundary - restart) / increment) + 1;
            if (steps > 0) restart += steps * increment;
            else if (!called || reader.GetInt64(5) == 1) return;
            if (restart < reader.GetInt64(3) || restart > reader.GetInt64(4))
                throw new InvalidOperationException($"The identity sequence for '{column}' cannot advance past the copied values.");
        }

        command.Parameters.Clear();
        command.CommandText = FormattableString.Invariant($"ALTER SEQUENCE {sequence} RESTART WITH {restart:0}");
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<long> ImportAsync(NpgsqlConnection connection, CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        var dialect = request.Database.Provider.Dialect;
        var types = await ColumnTypesAsync(connection, request.QuotedTable, ct).ConfigureAwait(false);
        var typeNames = new string?[request.Columns.Count];
        for (var c = 0; c < typeNames.Length; c++) typeNames[c] = types.GetValueOrDefault(request.Columns[c]);

        var columns = string.Join(", ", request.Columns.Select(dialect.QuoteIdentifier));
        var writer = await connection.BeginBinaryImportAsync($"COPY {request.QuotedTable} ({columns}) FROM STDIN (FORMAT BINARY)", ct)
            .ConfigureAwait(false);
        await using var writerLifetime = writer.ConfigureAwait(false);
        for (var row = 0; row < request.Rows.Count; row++)
        {
            await writer.StartRowAsync(ct).ConfigureAwait(false);
            for (var c = 0; c < typeNames.Length; c++)
            {
                var value = request.StoreValue(row, c);
                // The table decides here: COPY refuses a UTC value for a column without a time zone and the reverse.
                if (value is DateTime time && typeNames[c] is "timestamp without time zone") value = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
                else if (value is DateTimeOffset offset && typeNames[c] is "timestamp without time zone") value = offset.DateTime - offset.Offset;
                if (value is DBNull) await writer.WriteNullAsync(ct).ConfigureAwait(false);
                else if (typeNames[c] is { } typeName) await writer.WriteAsync(value, typeName, ct).ConfigureAwait(false);
                else await writer.WriteAsync(value, ct).ConfigureAwait(false);
            }
        }
        return (long)await writer.CompleteAsync(ct).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> ColumnTypesAsync(NpgsqlConnection connection, string quotedTable, CancellationToken ct)
    {
        var command = new NpgsqlCommand(
            "SELECT attname, format_type(atttypid, NULL) FROM pg_attribute WHERE attrelid = to_regclass($1) AND attnum > 0 AND NOT attisdropped",
            connection);
        await using var commandLifetime = command.ConfigureAwait(false);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = quotedTable });
        Dictionary<string, string> types = new(StringComparer.Ordinal);
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) types[reader.GetString(0)] = reader.GetString(1);
        return types;
    }
}
