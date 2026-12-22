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
using MySqlConnector;

namespace CL.Data.MySql;

/// <summary>The MySQL / MariaDB provider for CL.Data (MySqlConnector).</summary>
public sealed class MySqlDataProvider : DataProvider
{
    /// <summary>Provider name used in configuration.</summary>
    public const string ProviderName = "mysql";

    /// <summary>The shared instance.</summary>
    public static MySqlDataProvider Instance { get; } = new();

    private MySqlDataProvider() { }

    /// <inheritdoc />
    public override string Name => ProviderName;

    /// <inheritdoc />
    public override int DefaultPort => 3306;

    /// <inheritdoc />
    public override ProviderCapabilities Capabilities { get; } = new()
    {
        DeadlockEndsTransaction = true,
        ParameterLimit = 65535,
        AffectedRowsCountChangesOnly = true,   // UseAffectedRows: insert-ignore needs it to tell duplicates apart
        MaxIdentifierLength = 64,
        Returning = false,
        NativeUpsert = true,
        Schemas = false,
        RowLocks = true,
        SkipLocked = true,
        NoWait = true,
        AdvisoryLocks = true,
        DbBatch = true,
        MultipleResultSets = true,
        Savepoints = true,
        TransactionalDdl = false,
        Replicas = true,
        NativeBulkCopy = true,
        Json = true,
        FullText = true,
        IncludeColumns = false,
        FilteredIndexes = false,
    };

    /// <inheritdoc />
    public override SqlDialect Dialect { get; } = new MySqlSqlDialect();

    /// <inheritdoc />
    public override ITypeMapper Types { get; } = new MySqlTypeMapper();

    /// <inheritdoc/>
    public override string? GetColumnCollation(ColumnMap column) => column.Hint<MySqlColumnAttribute>()?.Collation;

    /// <inheritdoc />
    public override string? GetColumnCharacterSet(ColumnMap column) => column.Hint<MySqlColumnAttribute>()?.Charset is { } charset
        ? (charset.Equals("utf8", StringComparison.OrdinalIgnoreCase) ? "utf8mb3" : charset) : null;

    /// <inheritdoc />
    public override IErrorClassifier Errors { get; } = new MySqlErrorClassifier();

    /// <inheritdoc />
    public override CL.Data.Schema.DdlGenerator Ddl => field ??= new MySqlDdlGenerator(Dialect);

    /// <inheritdoc />
    public override CL.Data.Schema.SchemaIntrospector Introspector { get; } = new MySqlSchemaIntrospector();

    /// <inheritdoc />
    public override CL.Data.Routing.ReplicaProbe ReplicaProbe { get; } = new MySqlReplicaProbe();

    /// <inheritdoc />
    public override string ServerVersionSql => "SELECT VERSION()";

    /// <inheritdoc />
    public override CL.Data.Bulk.BulkCopier BulkCopier { get; } = new MySqlBulkCopier();

    /// <inheritdoc />
    public override CL.Data.Telemetry.QueryExplainer Explainer { get; } = new CL.Data.Telemetry.PrefixExplainer("EXPLAIN FORMAT=TREE ");

    /// <inheritdoc />
    public override CL.Data.Admin.DatabaseAdmin DatabaseAdmin { get; } = new MySqlDatabaseAdmin();

    // MySQL lock names are limited to 64 characters.
    private static string LockName(string name) => name.Length <= 64 ? name : CL.Data.Schema.SchemaBuilder.Identifier(name, 64);

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText TryLockSql(string name) => $"SELECT GET_LOCK({LockName(name)}, 0)";

    /// <inheritdoc />
    public override CL.Data.Sql.SqlText UnlockSql(string name) => $"SELECT RELEASE_LOCK({LockName(name)})";

    /// <inheritdoc />
    public override string NormalizeStoreType(string storeType) => NormalizeMembers(storeType) ?? CL.Data.Schema.StoreTypeNormalizer.MySql(base.NormalizeStoreType(storeType));

    // enum('Active','On hold'), set(...): the members are values, kept as they are; only the spaces around them go.
    private static string? NormalizeMembers(string storeType)
    {
        var open = storeType.IndexOf('(', StringComparison.Ordinal);
        if (open < 0) return null;
        var keyword = storeType[..open].Trim().ToLowerInvariant();
        if (keyword is not ("enum" or "set")) return null;
        var result = new System.Text.StringBuilder(keyword, storeType.Length);
        var quoted = false;
        foreach (var c in storeType.AsSpan(open))
        {
            if (c == '\'') quoted = !quoted;   // a doubled quote toggles twice
            if (quoted || !char.IsWhiteSpace(c)) result.Append(c);
        }
        return result.ToString();
    }

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, string> TableOptions(EntityMap map, DataConnectionConfig config) =>
        MySqlTableOptions.For(map, config);

    /// <inheritdoc />
    public override Result<string> BuildConnectionString(DataConnectionConfig config, NodeEndpoint node)
    {
        var options = config.MySql ?? new MySqlOptions();
        if (!MySqlDdlToken.IsValid(options.CharacterSet) || !MySqlDdlToken.IsValid(options.Collation) ||
            !MySqlDdlToken.IsValid(options.DefaultEngine))
            return DataErrors.Validation("MySQL character set, collation and engine must be names containing only letters, digits and underscores.");

        MySqlConnectionStringBuilder builder;
        try
        {
            builder = new MySqlConnectionStringBuilder(node.ConnectionString ?? "");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            return DataErrors.InvalidConnectionString("MySQL", node.ConnectionString, ex, static () => new MySqlConnectionStringBuilder(), config.IncludeSensitiveErrorDetails);
        }

        if (!string.IsNullOrWhiteSpace(node.Host))
        {
            // Extra hosts give driver-level failover of the primary.
            var hosts = node.IsPrimary ? [node.Host, .. config.FailoverHosts] : new List<string> { node.Host };
            builder.Server = string.Join(",", hosts);
            if (hosts.Count > 1) builder.LoadBalance = MySqlLoadBalance.FailOver;
        }
        if (node.Port is { } port) builder.Port = (uint)port;
        if (!string.IsNullOrWhiteSpace(config.Database)) builder.Database = config.Database;
        if (!string.IsNullOrEmpty(node.Username)) builder.UserID = node.Username;
        if (!string.IsNullOrEmpty(node.Password)) builder.Password = node.Password;

        builder.Pooling = config.Pooling;
        builder.MinimumPoolSize = (uint)config.MinPoolSize;
        builder.MaximumPoolSize = (uint)config.MaxPoolSize;
        builder.ConnectionLifeTime = (uint)config.ConnectionLifetimeSeconds;
        builder.ConnectionTimeout = (uint)config.ConnectTimeoutSeconds;
        builder.DefaultCommandTimeout = (uint)config.CommandTimeoutSeconds;
        builder.CharacterSet = options.CharacterSet;
        builder.AllowPublicKeyRetrieval = options.AllowPublicKeyRetrieval;
        builder.AllowLoadLocalInfile = options.AllowLoadLocalInfile;
        builder.IgnorePrepare = !config.PrepareStatements;
        // The driver's reset on every open costs a full round trip; with WhenDirty CL.Data resets only dirty sessions.
        builder.ConnectionReset = options.ConnectionReset == ConnectionResetMode.Always;
        builder.ConnectionIdleTimeout = (uint)options.ConnectionIdleTimeoutSeconds;

        // Fixed by CL.Data: affected rows (not found rows) so insert-ignore can tell duplicates apart; GUIDs as
        // BINARY(16) in RFC byte order (time-ordered for version 7); date/times read as UTC.
        builder.UseAffectedRows = true;
        builder.GuidFormat = MySqlGuidFormat.Binary16;
        builder.DateTimeKind = MySqlDateTimeKind.Utc;

        switch (config.SslMode)
        {
            case DataSslMode.Disable: builder.SslMode = MySqlSslMode.None; break;
            case DataSslMode.Prefer: builder.SslMode = MySqlSslMode.Preferred; break;
            case DataSslMode.Require: builder.SslMode = MySqlSslMode.Required; break;
            case DataSslMode.VerifyCA: builder.SslMode = MySqlSslMode.VerifyCA; break;
            case DataSslMode.VerifyFull: builder.SslMode = MySqlSslMode.VerifyFull; break;
        }
        if (!string.IsNullOrWhiteSpace(config.SslCaCertificatePath)) builder.SslCa = config.SslCaCertificatePath;
        return builder.ConnectionString;
    }

    /// <inheritdoc />
    public override string? WithPassword(string connectionString, string password) =>
        new MySqlConnectionStringBuilder(connectionString) { Password = password }.ConnectionString;

    /// <inheritdoc />
    public override DbDataSource CreateDataSource(DataConnectionConfig config, NodeEndpoint node, string connectionString) =>
        new MySqlDataSource(connectionString);

    // Raw statements that leave no session state: one plain query, DML or DDL statement without user variables, executable
    // comments, locks or temporary tables. Anything else (SET, CALL, DO, START TRANSACTION, LOCK TABLES, USE, PREPARE, HANDLER,
    // LOAD DATA, several statements) may change the session.
    private static readonly SessionSqlRules SessionRules = new(
        ["SELECT", "WITH", "VALUES", "TABLE", "SHOW", "EXPLAIN", "DESCRIBE", "DESC", "INSERT", "REPLACE", "UPDATE", "DELETE",
         "CREATE", "ALTER", "DROP", "TRUNCATE", "RENAME", "OPTIMIZE", "ANALYZE"],
        ["GET_LOCK", "TEMPORARY", "LAST_INSERT_ID", "SQL_LOG_BIN"],
        parameterPrefix: '@', lexicon: SqlLexicon.MySql);

    /// <inheritdoc />
    public override bool ResetsDirtySessions(DataConnectionConfig config) =>
        config.Pooling && (config.MySql?.ConnectionReset ?? ConnectionResetMode.WhenDirty) == ConnectionResetMode.WhenDirty;

    /// <inheritdoc />
    public override bool MayChangeSession(string sql) => SessionRules.MayChangeSession(sql);

    /// <inheritdoc />
    /// <remarks>
    /// <c>COM_RESET_CONNECTION</c> (MySQL 5.7.3+, MariaDB 10.2.4+) drops user variables, temporary tables, prepared statements and
    /// locks, rolls back an open transaction and restores session variables to the global defaults. It keeps the current
    /// database and, unlike the driver's own reset, does not restore the connection character set: <c>SET NAMES utf8mb4</c>
    /// follows (what the driver sends after its reset), and the database is switched back when a raw <c>USE</c> changed it.
    /// When user code could prepare statements, retire sessions through the driver so its cached handles are cleared too.
    /// </remarks>
    public override async Task ResetSessionAsync(DbConnection connection, DataConnectionConfig config, bool handedToUser, CancellationToken ct)
    {
        var mysql = (MySqlConnection)connection;
        if (handedToUser && config.PrepareStatements && await HasPreparedAsync(mysql, ct).ConfigureAwait(false))
        {
            await MySqlConnection.ClearPoolAsync(mysql, ct).ConfigureAwait(false);
            return;
        }
        await mysql.ResetConnectionAsync(ct).ConfigureAwait(false);
        string? current;
        var command = mysql.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = "SET NAMES utf8mb4; SELECT DATABASE()";
            current = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        var database = new MySqlConnectionStringBuilder(mysql.ConnectionString).Database;
        if (string.IsNullOrEmpty(database)) return;
        if (!string.Equals(current, database, StringComparison.Ordinal))
            await mysql.ChangeDatabaseAsync(database, ct).ConfigureAwait(false);
    }

    // The session's own count of prepares through the protocol (DbCommand.Prepare): the driver caches those handles per
    // session and a reset invalidates them. CL.Data prepares nothing on MySQL, so any count is the caller's.
    private static async Task<bool> HasPreparedAsync(MySqlConnection connection, CancellationToken ct)
    {
        var command = connection.CreateCommand();
        await using var lifetime = command.ConfigureAwait(false);
        command.CommandText = "SHOW SESSION STATUS LIKE 'Com_stmt_prepare'";
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        return !await reader.ReadAsync(ct).ConfigureAwait(false) || reader.GetString(1) != "0";   // unknown counts as prepared
    }

    /// <inheritdoc />
    /// <remarks>
    /// MySqlConnector clears the owning data source's pool, retiring any checked-out sessions when they are returned.
    /// </remarks>
    public override Task DiscardSessionAsync(DbConnection connection, DataConnectionConfig config, CancellationToken ct) =>
        MySqlConnection.ClearPoolAsync((MySqlConnection)connection, ct);

    /// <inheritdoc />
    public override object? ReadLastInsertId(DbCommand command) =>
        command is MySqlCommand { LastInsertedId: > 0 } mysql ? mysql.LastInsertedId : null;

    /// <inheritdoc />
    /// <remarks>
    /// A multi-row INSERT's identities are <c>auto_increment_increment</c> apart, which is above 1 on Galera and
    /// group-replication multi-primary servers.
    /// </remarks>
    public override string? IdentityStepSql => "SELECT @@SESSION.auto_increment_increment";

    /// <inheritdoc />
    public override void Validate(DataConnectionConfig config, string path, List<ConfigFieldError> errors)
    {
        if (config.MySql is { } options)
        {
            if (!MySqlDdlToken.IsValid(options.CharacterSet))
                errors.Add(new($"{path}.mySql.characterSet", "A character set name is required (letters, digits and underscores only)."));
            if (!MySqlDdlToken.IsValid(options.Collation))
                errors.Add(new($"{path}.mySql.collation", "A collation name is required (letters, digits and underscores only)."));
            if (!MySqlDdlToken.IsValid(options.DefaultEngine))
                errors.Add(new($"{path}.mySql.defaultEngine", "A storage engine name is required (letters, digits and underscores only)."));
        }
        if (config.MySql is { ConnectionIdleTimeoutSeconds: < 1 })
            errors.Add(new($"{path}.mySql.connectionIdleTimeoutSeconds", "The idle timeout must be at least 1 second."));
    }
}

/// <summary>
/// MySQL type mapping: <c>TINYINT(1)</c> booleans, <c>DATETIME(6)</c> UTC time values, <c>BINARY(16)</c> GUIDs, native
/// <c>JSON</c>; unsigned integers through <c>[MySqlColumn(Unsigned = true)]</c>.
/// </summary>
public sealed class MySqlTypeMapper : ITypeMapper
{
    /// <inheritdoc />
    public string GetStoreType(ColumnMap column, DataConnectionConfig config)
    {
        var hint = column.Hint<MySqlColumnAttribute>();
        if (hint?.Type is { } hinted) return hinted;
        if (column.NativeType is { } native) return native;
        var unsigned = hint?.Unsigned == true ? " UNSIGNED" : "";
        var size = column.Size > 0 ? column.Size : config.DefaultStringSize;
        var fraction = column.Precision is >= 0 and <= 6 ? column.Precision : 6;
        return column.DataType switch
        {
            DataType.Boolean => "TINYINT(1)",
            // A byte is 0 to 255; signed TINYINT stops at 127.
            DataType.TinyInt when IsByte(column) => "TINYINT UNSIGNED",
            DataType.TinyInt => "TINYINT" + unsigned,
            DataType.SmallInt => "SMALLINT" + unsigned,
            DataType.Int => "INT" + unsigned,
            DataType.BigInt => "BIGINT" + unsigned,
            DataType.Decimal => string.Create(CultureInfo.InvariantCulture,
                $"DECIMAL({(column.Precision > 0 ? column.Precision : 18)},{(column.Scale >= 0 ? column.Scale : 2)})"),
            DataType.Real => "FLOAT",
            DataType.Double => "DOUBLE",
            DataType.String when column.Size < 0 => "LONGTEXT",
            DataType.String => string.Create(CultureInfo.InvariantCulture, $"VARCHAR({size})"),
            DataType.FixedString => string.Create(CultureInfo.InvariantCulture, $"CHAR({(column.Size > 0 ? column.Size : 1)})"),
            DataType.Text => "LONGTEXT",
            DataType.Binary when column.Size > 0 => string.Create(CultureInfo.InvariantCulture, $"VARBINARY({column.Size})"),
            DataType.FixedBinary => string.Create(CultureInfo.InvariantCulture, $"BINARY({(column.Size > 0 ? column.Size : 16)})"),
            DataType.Binary or DataType.Blob => "LONGBLOB",
            DataType.Guid => "BINARY(16)",
            DataType.Date => "DATE",
            DataType.Time => string.Create(CultureInfo.InvariantCulture, $"TIME({fraction})"),
            DataType.DateTime or DataType.DateTimeOffset => string.Create(CultureInfo.InvariantCulture, $"DATETIME({fraction})"),
            DataType.Interval => "TIME(6)",
            DataType.Json => "JSON",
            DataType.Xml => "LONGTEXT",
            DataType.RowVersion => "BIGINT",
            DataType.Geometry or DataType.Geography => "GEOMETRY",
            _ => string.Create(CultureInfo.InvariantCulture, $"VARCHAR({size})"),
        };
    }

    private static bool IsByte(ColumnMap column) =>
        column.Converter is null && (column.ValueType.IsEnum ? Enum.GetUnderlyingType(column.ValueType) : column.ValueType) == typeof(byte);

    /// <inheritdoc />
    public DbParameter CreateParameter<TValue>(string name, TValue value, ColumnMap? column) =>
        new MySqlParameter(name, GetStoreValue(value, column));

    /// <inheritdoc />
    public object GetStoreValue<TValue>(TValue value, ColumnMap? column) => value switch
    {
        null => DBNull.Value,
        DateTimeOffset dto => dto.UtcDateTime,
        DateTime { Kind: DateTimeKind.Local } dt => dt.ToUniversalTime(),
        // MySQL has no NaN or infinity.
        float f when !float.IsFinite(f) => throw new OverflowException("MySQL cannot store NaN or infinity."),
        double d when !double.IsFinite(d) => throw new OverflowException("MySQL cannot store NaN or infinity."),
        _ => value,
    };
}

/// <summary>Maps MySQL server error numbers to CL.Data errors.</summary>
public sealed class MySqlErrorClassifier : IErrorClassifier
{
    // The name of the key, constraint or column from the server's message. Only the quoted name after a fixed phrase is
    // taken; the duplicate value in the same message is not.
    private static string WithConstraint(string details, MySqlException mysql)
    {
        static string? After(string message, string phrase, char close)
        {
            var at = message.LastIndexOf(phrase, StringComparison.Ordinal);
            if (at < 0) return null;
            var start = at + phrase.Length;
            var end = message.IndexOf(close, start);
            return end > start ? message[start..end] : null;
        }
        var message = mysql.Message;
        switch (mysql.Number)
        {
            case 1062 or 1586:   // Duplicate entry '...' for key 'users.uq_email'
                if (After(message, " for key '", '\'') is not { } key) return details;
                var dot = key.IndexOf('.');
                return dot > 0 ? DataErrors.WithConstraint(details, key[(dot + 1)..], key[..dot]) : DataErrors.WithConstraint(details, key);
            case 1451 or 1452:   // ... CONSTRAINT `fk_name` FOREIGN KEY (`col`) REFERENCES ...
                return DataErrors.WithConstraint(details, After(message, "CONSTRAINT `", '`'), null,
                    After(message, "FOREIGN KEY (`", '`') is { } column ? [column] : null);
            case 3819:           // Check constraint 'name' is violated.
                return DataErrors.WithConstraint(details, After(message, "Check constraint '", '\''));
            case 4025:           // CONSTRAINT `name` failed for `db`.`table`
                return DataErrors.WithConstraint(details, After(message, "CONSTRAINT `", '`'));
            case 1048:           // Column 'x' cannot be null
                return DataErrors.WithConstraint(details, null, null, After(message, "Column '", '\'') is { } nullColumn ? [nullColumn] : null);
            case 1364:           // Field 'x' doesn't have a default value
                return DataErrors.WithConstraint(details, null, null, After(message, "Field '", '\'') is { } field ? [field] : null);
            default:
                return details;
        }
    }

    /// <inheritdoc />
    public ErrorClassification Classify(Exception exception)
    {
        if (exception is MySqlBulkWarningException warning)
            return new(DataErrors.ProviderError("MySQL reported a bulk copy warning.", $"MySQL warning {warning.Number}."), false);
        if (exception is not MySqlException mysql)
            return new(DataErrors.FromDriverException(exception), exception is TimeoutException);

        var state = string.IsNullOrWhiteSpace(mysql.SqlState) ? "no SQLSTATE" : mysql.SqlState;
        var details = $"MySQL error {mysql.Number} ({state}; {mysql.ErrorCode}).";
        if (mysql.Number == 0) details += " Client-side failure without a server error code. Check connection settings, connectivity and TLS. " + DataErrors.DriverExceptionContext(mysql);
        details = WithConstraint(details, mysql);
        return mysql.Number switch
        {
            1062 or 1586 => new(DataErrors.DuplicateKey("A row with the same key already exists.", details), false),
            1451 or 1452 or 1216 or 1217 => new(DataErrors.ForeignKeyViolation("A foreign key constraint rejected the change.", details), false),
            1048 or 3819 or 1364 or 4025 => new(DataErrors.ConstraintViolation("A constraint rejected the change.", details), false),
            // Strict mode: data too long, out of range, truncated; 1525 is a time outside the type's range.
            1406 or 1264 or 1690 or 1265 or 1525 => new(DataErrors.ValueOutOfRange(details), false),
            1213 => new(DataErrors.Deadlock(details), true),
            3024 or 1969 => new(DataErrors.Timeout("The MySQL statement exceeded its execution time limit.", details), true),
            1836 => new(DataErrors.Unavailable("The MySQL server is read-only (a replica or failover in progress).", details), true),
            1205 => new(DataErrors.LockTimeout(details), true),
            3572 => new(DataErrors.LockNotAcquired("A requested row is locked by another transaction.", details), false),
            1044 or 1045 or 1142 or 1143 or 1227 => new(DataErrors.AccessDenied("The database refused the credentials or permission.", details), false),
            1317 => new(DataErrors.Cancelled(details), false),
            1040 or 1042 or 1043 or 1047 or 1053 or 1077 or 1152 or 1158 or 1159 or 1160 or 1161 or 2002 or 2003 or 2006 or 2013
                => new(DataErrors.Unavailable("The MySQL server could not be reached.", details), true),
            1290 when mysql.Message.Contains("read-only", StringComparison.OrdinalIgnoreCase) || mysql.Message.Contains("read only", StringComparison.OrdinalIgnoreCase)
                => new(DataErrors.Unavailable("The MySQL server is read-only (a replica or failover in progress).", details), true),
            _ when mysql.ErrorCode == MySqlErrorCode.CommandTimeoutExpired => new(DataErrors.Timeout("The MySQL command timed out.", details), true),
            _ when mysql.ErrorCode == MySqlErrorCode.UnableToConnectToHost => new(DataErrors.Unavailable("The MySQL server could not be reached.", details), true),
            _ => new(DataErrors.ProviderError("The MySQL operation failed.", details), mysql.IsTransient),
        };
    }
}

/// <summary>CodeLogic library that registers the MySQL provider with CL.Data.</summary>
public sealed class MySqlDataLibrary : ILibrary
{
    /// <inheritdoc />
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Data.MySql",
        Name = "CL.Data MySQL provider",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "MySQL / MariaDB provider for CL.Data (MySqlConnector).",
        Author = "Zyntal.com",
        Tags = ["database", "mysql", "cl.data"],
        Dependencies = [LibraryDependency.Required("CL.Data")],
    };

    /// <inheritdoc />
    public Task OnConfigureAsync(LibraryContext context)
    {
        var registered = DataProviderRegistry.Register(MySqlDataProvider.Instance);
        registered.ThrowIfFailure();
        context.Configuration.Register<MySqlTemplateConfig>("data.mysql.templates");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "ScanOnStartup is opt-in. Trimmed hosts must preserve their attributed fields or register per query.")]
    public Task OnInitializeAsync(LibraryContext context)
    {
        if (context.Configuration.Get<MySqlTemplateConfig>().ScanOnStartup)
            MySqlSqlCatalog.Shared.Scan();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task OnStartAsync(LibraryContext context) => Task.CompletedTask;

    /// <inheritdoc />
    public Task OnStopAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<HealthStatus> HealthCheckAsync() => Task.FromResult(HealthStatus.Healthy("MySQL provider registered"));

    /// <inheritdoc />
    public void Dispose() { }
}

/// <summary>
/// MySQL replica lag from <c>SHOW REPLICA STATUS</c> (<c>Seconds_Behind_Source</c>, MySQL 8.0.22+).
/// MariaDB reports <c>Seconds_Behind_Master</c>. Stopped or connecting threads and NULL lag count as broken;
/// with more than one returned channel, the largest lag wins.
/// </summary>
public sealed class MySqlReplicaProbe : CL.Data.Routing.ReplicaProbe, CL.Data.Routing.IReplicaRecoveryProbe, CL.Data.Routing.ISynchronousWriterProbe,
    CL.Data.Routing.IReplicaPositionProbe
{
    /// <inheritdoc />
    public string PrimaryPositionSql => "SELECT @@GLOBAL.gtid_executed";   // empty while GTID mode is off

    /// <inheritdoc />
    public string ReachedSql(string parameter) => $"SELECT GTID_SUBSET({parameter}, @@GLOBAL.gtid_executed)";

    /// <inheritdoc />
    public string SynchronousWriterSql => """
        SELECT @@global.group_replication_group_name, @@server_uuid WHERE @@global.group_replication_single_primary_mode = 1
           AND @@session.group_replication_consistency = 'BEFORE_AND_AFTER'
           AND @@global.innodb_flush_log_at_trx_commit = 1 AND @@global.sync_binlog = 1
           AND @@global.read_only = 0 AND @@global.super_read_only = 0
           AND EXISTS (SELECT 1 FROM performance_schema.replication_group_members
                       WHERE member_id = @@server_uuid AND member_role = 'PRIMARY' AND member_state = 'ONLINE')
           AND (SELECT COUNT(*) FROM performance_schema.replication_group_members WHERE member_state = 'ONLINE') >= 2
        """;

    /// <inheritdoc />
    public string WriterCheckpointSql => """
        SELECT @@server_uuid, COALESCE((SELECT VARIABLE_VALUE FROM performance_schema.global_variables
                   WHERE VARIABLE_NAME='group_replication_group_name' AND VARIABLE_VALUE <> ''), 'GTID'), @@global.gtid_executed
        WHERE @@global.gtid_mode = 'ON' AND @@global.read_only = 0 AND @@global.super_read_only = 0
        """;

    /// <inheritdoc />
    public string ReplicaAppliedSql => """
        SELECT @@global.super_read_only = 1 AND @@global.gtid_mode = 'ON'
           AND ((@p1 = 'GTID' AND EXISTS (SELECT 1 FROM performance_schema.replication_connection_status
                       WHERE SOURCE_UUID = @p0 AND SERVICE_STATE = 'ON'))
             OR (EXISTS (SELECT 1 FROM performance_schema.global_variables WHERE VARIABLE_NAME='group_replication_group_name' AND VARIABLE_VALUE=@p1)
                 AND EXISTS (SELECT 1 FROM performance_schema.replication_group_members WHERE MEMBER_ID=@@server_uuid AND MEMBER_ROLE='SECONDARY' AND MEMBER_STATE='ONLINE')
                 AND EXISTS (SELECT 1 FROM performance_schema.replication_group_members WHERE MEMBER_ID=@p0 AND MEMBER_ROLE='PRIMARY' AND MEMBER_STATE='ONLINE')))
           AND GTID_SUBSET(@p2, @@global.gtid_executed)
        """;

    /// <inheritdoc />
    public override string Sql => "SHOW REPLICA STATUS";

    /// <inheritdoc />
    public override async ValueTask<long?> ReadLagMsAsync(DbDataReader reader, CancellationToken ct) =>
        (await ReadSampleAsync(reader, ct).ConfigureAwait(false)).LagMs;

    /// <inheritdoc />
    public override async ValueTask<CL.Data.Routing.ReplicaLagSample> ReadSampleAsync(DbDataReader reader, CancellationToken ct)
    {
        long maximum = 0;
        do
        {
            if (!Running(reader, "Replica_IO_Running", "Slave_IO_Running") ||
                !Running(reader, "Replica_SQL_Running", "Slave_SQL_Running"))
            {
                var historyMissing = Number(reader, "Last_IO_Errno") == 1236 &&
                    reader["Last_IO_Error"] is string error && error.Contains("purged", StringComparison.OrdinalIgnoreCase);
                return new(Broken, historyMissing);
            }

            var seconds = Number(reader, "Seconds_Behind_Source") ?? Number(reader, "Seconds_Behind_Master");
            if (seconds is not { } lag || !double.IsFinite(lag) || lag < 0 || lag >= Broken / 1000d)
                return new(Broken);
            maximum = Math.Max(maximum, (long)(lag * 1000d));
        } while (await reader.ReadAsync(ct).ConfigureAwait(false));
        return new(maximum);
    }

    // Status fields are normally present; some servers omit them, so still use their lag field if available.
    private static bool Running(DbDataReader reader, string mysqlName, string mariaDbName)
    {
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            if (name.Equals(mysqlName, StringComparison.OrdinalIgnoreCase) || name.Equals(mariaDbName, StringComparison.OrdinalIgnoreCase))
                return !reader.IsDBNull(i) && string.Equals(reader.GetString(i), "Yes", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }
}

/// <summary>
/// MySQL bulk copy through <c>MySqlBulkCopy</c> (<c>LOAD DATA LOCAL INFILE</c>). Needs <c>MySql.AllowLoadLocalInfile</c> and the
/// server's <c>local_infile</c>; when either is off, CL.Data falls back to batched multi-row inserts.
/// </summary>
public sealed class MySqlBulkCopier : CL.Data.Bulk.BulkCopier
{
    /// <inheritdoc />
    public override async Task<long?> CopyAsync(CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        if (request.Database.Config.MySql?.AllowLoadLocalInfile != true) return null;
        var connection = (MySqlConnection)request.Connection;
        var existing = (MySqlTransaction?)request.Transaction;
        // LOAD DATA can turn invalid rows into warnings. Use it only when a rollback can discard those rows.
        var engine = new MySqlCommand(
            "SELECT MIN(e.TRANSACTIONS) FROM information_schema.TABLES t JOIN information_schema.ENGINES e ON e.ENGINE = t.ENGINE " +
            "WHERE t.TABLE_SCHEMA = COALESCE(@schema, DATABASE()) AND t.TABLE_NAME = @table",
            connection, existing)
        {
            CommandTimeout = request.TimeoutSeconds,
        };
        await using var engineLifetime = engine.ConfigureAwait(false);
        engine.Parameters.AddWithValue("@schema", (object?)request.Table.Schema ?? DBNull.Value);
        engine.Parameters.AddWithValue("@table", request.Table.Name);
        if (await engine.ExecuteScalarAsync(ct).ConfigureAwait(false) is not "YES") return null;

        var scales = await DecimalScalesAsync(connection, existing, request, ct).ConfigureAwait(false);

        var owned = existing is null ? await connection.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        var transaction = existing ?? owned!;
        var savepoint = existing is null ? null : $"cl_bulk_{Guid.NewGuid():N}";
        if (savepoint is not null) await transaction.SaveAsync(savepoint, ct).ConfigureAwait(false);

        var bulk = new MySqlBulkCopy(connection, transaction)
        {
            DestinationTableName = request.QuotedTable,
            BulkCopyTimeout = request.TimeoutSeconds,
        };
        for (var i = 0; i < request.Columns.Count; i++)
            bulk.ColumnMappings.Add(new MySqlBulkCopyColumnMapping(i, request.Columns[i]));   // MySqlBulkCopy quotes names itself
        try
        {
            var reader = scales.Count == 0 ? request.CreateReader()
                : request.CreateReader((c, value) => value is decimal m && scales.TryGetValue(c, out var scale) ? decimal.Round(m, scale, MidpointRounding.AwayFromZero) : value);
            await using var readerLifetime = reader.ConfigureAwait(false);
            var result = await bulk.WriteToServerAsync(reader, ct).ConfigureAwait(false);
            if (result.Warnings.Count > 0)
                throw new MySqlBulkWarningException((int)result.Warnings[0].ErrorCode, result.Warnings[0].Message);
            if (savepoint is not null) await transaction.ReleaseAsync(savepoint, ct).ConfigureAwait(false);
            else await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result.RowsInserted;
        }
        catch (MySqlException ex) when (ex.Number is 3948 or 1148)
        {
            if (savepoint is not null)
            {
                await transaction.RollbackAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                await transaction.ReleaseAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            }
            return null;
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

    /// <summary>
    /// The scale of each decimal column by index. LOAD DATA reports a decimal with more digits as a warning, which fails the
    /// copy; an insert rounds it, so the copy sends it rounded.
    /// </summary>
    private static async Task<Dictionary<int, int>> DecimalScalesAsync(MySqlConnection connection, MySqlTransaction? transaction,
        CL.Data.Bulk.BulkCopyRequest request, CancellationToken ct)
    {
        Dictionary<int, int> scales = [];
        if (!request.Maps.Any(m => (m.Converter?.StoreType ?? m.ValueType) == typeof(decimal))) return scales;
        var command = new MySqlCommand(
            "SELECT COLUMN_NAME, NUMERIC_SCALE FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = COALESCE(@schema, DATABASE()) AND TABLE_NAME = @table AND DATA_TYPE = 'decimal'",
            connection, transaction)
        {
            CommandTimeout = request.TimeoutSeconds,
        };
        await using var lifetime = command.ConfigureAwait(false);
        command.Parameters.AddWithValue("@schema", (object?)request.Table.Schema ?? DBNull.Value);
        command.Parameters.AddWithValue("@table", request.Table.Name);
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            for (var c = 0; c < request.Columns.Count; c++)
                if (string.Equals(request.Columns[c], reader.GetString(0), StringComparison.OrdinalIgnoreCase))
                    scales[c] = Math.Min(28, Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture));
        return scales;
    }
}

internal sealed class MySqlBulkWarningException(int number, string message) : Exception(message)
{
    public int Number { get; } = number;
}
