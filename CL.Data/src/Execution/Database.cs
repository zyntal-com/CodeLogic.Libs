using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Errors;
using System.Diagnostics;
using CL.Data.Mapping;
using CL.Data.Pipeline;
using CL.Data.Providers;
using CL.Data.Sql;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;

namespace CL.Data.Execution;

/// <summary>Settings for a <see cref="Database"/> that come from the host rather than the connection configuration.</summary>
public sealed record DatabaseOptions
{
    /// <summary>Clock for timestamps, caching and scheduling.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Application interceptors, run around every command (outermost).</summary>
    public IReadOnlyList<IDataInterceptor> Interceptors { get; init; } = [];

    /// <summary>Additional middleware, run inside the interceptors in this order.</summary>
    public IReadOnlyList<ICommandMiddleware> Middleware { get; init; } = [];

    /// <summary>Current user for <c>[CreatedBy]</c>/<c>[UpdatedBy]</c>.</summary>
    public CL.Data.Writes.IDataUserAccessor? UserAccessor { get; init; }

    /// <summary>Current tenant for <c>[TenantKey]</c> entities.</summary>
    public CL.Data.Writes.IDataTenantAccessor? TenantAccessor { get; init; }

    /// <summary>The result cache used by <c>WithCache</c> queries and the entity cache; null disables caching.</summary>
    public CL.Data.Caching.DataCache? Cache { get; init; }

    /// <summary>Standing conditions applied to every read of the entities they target (see <see cref="CL.Data.Query.DataFilter"/>).</summary>
    public IReadOnlyList<CL.Data.Query.DataFilter> Filters { get; init; } = [];

    /// <summary>Receives CL.Data events (schema sync, drift, ...). <c>DataLibrary</c> forwards them to the CodeLogic event bus.</summary>
    public Action<CL.Data.Events.DataEvent>? Events { get; init; }

    /// <summary>
    /// Key for signing paging cursors (HMAC-SHA256). With a key, a cursor that was not issued by this application, or
    /// was issued for another tenant, is refused with <c>data.invalid_cursor</c>; without one cursors are readable and
    /// can be edited by the client (which only moves the position inside the query the server runs anyway). Every
    /// instance that serves the same clients needs the same key. Wins over <c>DataConnectionConfig.CursorSigningKey</c>.
    /// </summary>
    public byte[]? CursorSigningKey { get; init; }

    /// <summary>
    /// Supplies the database password instead of the configuration: a vault, a rotated secret, or a cloud access token
    /// used as the password (Amazon RDS IAM, Azure Database for PostgreSQL and MySQL with Entra). It is called before
    /// the first connection, again once the password is older than <see cref="PasswordRefreshInterval"/>, and at once
    /// when a new connection is refused. A changed password gets a fresh pool; open sessions keep running. The same
    /// password is used for the primary, replicas and writer candidates. MySQL, PostgreSQL and SQL Server (which signs in
    /// with Entra itself through its <c>Authentication</c> setting); <c>data.unsupported</c> on SQLite.
    /// </summary>
    public Func<CancellationToken, ValueTask<string>>? PasswordProvider { get; init; }

    /// <summary>How long a password from <see cref="PasswordProvider"/> is used before it is asked for again. Default: five minutes.</summary>
    public TimeSpan PasswordRefreshInterval { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// One configured connection: its provider, its primary and replica nodes, and the entry point for queries,
/// repositories, transactions and raw SQL. Obtain it from <c>DataLibrary.Db(name)</c>, or create it directly
/// with <see cref="Create(string, DataConnectionConfig, DatabaseOptions?)"/> outside the CodeLogic framework.
/// </summary>
public sealed partial class Database : IAsyncDisposable
{
    private readonly CommandExecutor _executor;
    private readonly CommandPipeline _pipeline;
    private readonly DataTransaction? _transaction;

    /// <summary>Builds the root command pipeline and invalidates recovery proofs when the verified writer changes.</summary>
    private Database(string name, DataProvider provider, DataConnectionConfig config, DatabaseOptions options,
        DataNode primary, IReadOnlyList<DataNode> replicas)
    {
        Name = name;
        Provider = provider;
        Config = config;
        Options = options;
        Primary = primary;
        Replicas = replicas;
        Root = this;
        if (primary.DataSource is CL.Data.Routing.VerifiedWriterDataSource guarded)
            guarded.WriterChanged = () =>
            {
                foreach (var replica in replicas) replica.InvalidateRecovery(options.Time.GetUtcNow());
                InvalidateCache(["*"]);
            };
        DefaultSchema = provider.GetDefaultSchema(config);
        _executor = new CommandExecutor(provider, config.CommandTimeoutSeconds, config.IncludeSensitiveErrorDetails);
        List<ICommandMiddleware> middleware = [];
        if (options.Interceptors.Count > 0) middleware.Add(new InterceptorMiddleware(options.Interceptors));
        middleware.AddRange(options.Middleware);
        _routing = new CL.Data.Routing.RoutingState();
        if (replicas.Count > 0) middleware.Add(new CL.Data.Routing.RoutingMiddleware(_routing, options.Time));
        if (Resilience(config, options.Time) is { } resilience) middleware.Add(resilience);
        _pipeline = new CommandPipeline(middleware);
        if (config.CircuitBreakerThreshold > 0)
            foreach (var node in replicas.Prepend(primary))
                node.Breaker = new CL.Common.Resilience.CircuitBreaker($"{name}/{node.Name}", new CL.Common.Resilience.CircuitBreakerOptions
                {
                    FailureThreshold = config.CircuitBreakerThreshold,
                    BreakDuration = TimeSpan.FromSeconds(config.CircuitBreakSeconds),
                }, options.Time);
        foreach (var node in replicas.Prepend(primary))
            if (node.Breaker is { } breaker)
            {
                var nodeName = node.Name;
                breaker.StateChanged += change =>
                {
                    if (change.To == CL.Common.Resilience.CircuitState.Open) CL.Data.Telemetry.DataTelemetry.CircuitOpened.Add(1,
                        new KeyValuePair<string, object?>("db.namespace", name), new("cl.data.node", nodeName));
                    Publish(new CL.Data.Events.CircuitStateChangedEvent(name, provider.Name, nodeName, change.At, change.To.ToString()));
                };
            }
        _diagnostics = new CL.Data.Telemetry.QueryDiagnostics(this);
        CL.Data.Telemetry.DataTelemetry.Track(this);
    }

    private readonly CL.Data.Telemetry.QueryDiagnostics _diagnostics;

    /// <summary>The retry/breaker step for <paramref name="config"/>, or null when both are off.</summary>
    private static ResilienceMiddleware? Resilience(DataConnectionConfig config, TimeProvider time)
    {
        var retry = config.RetryCount > 0
            ? new CL.Common.Resilience.RetryPolicy(new CL.Common.Resilience.RetryOptions
            {
                MaxAttempts = config.RetryCount + 1,
                BaseDelay = TimeSpan.FromMilliseconds(config.RetryBaseDelayMs),
                MaxDelay = TimeSpan.FromSeconds(5),
            }, time)
            : null;
        return retry is null && config.CircuitBreakerThreshold == 0 ? null
            : new ResilienceMiddleware(retry, time, config.RetryBudgetMs > 0 ? TimeSpan.FromMilliseconds(config.RetryBudgetMs) : null);
    }

    /// <summary>A view of <paramref name="parent"/> whose commands all run in <paramref name="transaction"/>.</summary>
    private Database(Database parent, DataTransaction transaction)
    {
        Name = parent.Name;
        Provider = parent.Provider;
        Config = parent.Config;
        Options = parent.Options;
        Primary = parent.Primary;
        Replicas = parent.Replicas;
        Root = parent.Root;
        DefaultSchema = parent.DefaultSchema;
        _executor = parent._executor;
        _pipeline = parent._pipeline;
        _routing = parent._routing;
        _readFrom = parent._readFrom;
        _diagnostics = parent._diagnostics;
        _transaction = transaction;
    }

    /// <summary>The transaction this view is bound to, or null for the connection itself.</summary>
    public DataTransaction? Transaction => _transaction;

    internal Database BoundTo(DataTransaction transaction) => new(this, transaction);

    /// <summary>
    /// Starts the read-your-writes window (<c>StickyAfterWriteMs</c>) for writes that do not pass through the pipeline as a
    /// write statement of their own: a transaction's commit, a native bulk copy, caller code on a raw primary connection.
    /// </summary>
    internal void NoteWrite()
    {
        if (Replicas.Count > 0) Interlocked.Exchange(ref _routing.LastWriteTicks, Options.Time.GetUtcNow().UtcTicks);
    }

    /// <summary>A view of <paramref name="parent"/> with other host options; it shares the connection pools and owns none.</summary>
    private Database(Database parent, DatabaseOptions options)
    {
        Name = parent.Name;
        Provider = parent.Provider;
        Config = parent.Config;
        Options = options;
        Primary = parent.Primary;
        Replicas = parent.Replicas;
        Root = parent.Root;
        DefaultSchema = parent.DefaultSchema;
        _executor = parent._executor;
        _pipeline = parent._pipeline;
        _routing = parent._routing;
        _readFrom = parent._readFrom;
        _readAfter = parent._readAfter;
        _diagnostics = parent._diagnostics;
        _transaction = parent._transaction;
        _isView = true;
    }

    /// <summary>A view of <paramref name="parent"/> whose replica reads wait for <paramref name="token"/>.</summary>
    private Database(Database parent, CL.Data.Routing.WriteToken token) : this(parent, parent.Options) => _readAfter = token.Position;

    private readonly string? _readAfter;

    /// <summary>The position set by <see cref="ReadAfter"/>, or null.</summary>
    internal string? ReadAfterPosition => _readAfter;

    /// <summary>
    /// This database with reads that see the write <paramref name="token"/> stands for: a replica serves a read only
    /// once it has replayed up to the token; until then the read goes to the primary (<c>PreferReplica</c>) or fails with
    /// <c>data.no_healthy_node</c> (<c>ReplicaOnly</c>). Unlike <c>StickyAfterWriteMs</c> this holds across instances
    /// and requests: carry the token with the client. Checking a replica costs one small query until it has caught up.
    /// </summary>
    public Database ReadAfter(CL.Data.Routing.WriteToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token.Position);
        return new Database(this, token);
    }

    /// <summary>
    /// Where the primary's stream of changes stands now: take it after a write (outside a transaction, so the write is
    /// committed) and read with <see cref="ReadAfter"/>. PostgreSQL (WAL location) and MySQL with GTIDs on;
    /// <c>data.unsupported</c> elsewhere.
    /// </summary>
    public async ValueTask<Result<CL.Data.Routing.WriteToken>> GetWriteTokenAsync(CancellationToken ct = default)
    {
        if (Provider.ReplicaProbe is not CL.Data.Routing.IReplicaPositionProbe probe)
            return DataErrors.Unsupported($"{Provider.Name} has no replication position CL.Data can read.");
        if (_transaction is not null) return DataErrors.Validation("Take the write token after the transaction has committed.");
        var position = await SqlScalarAsync<string?>(SqlText.Raw(probe.PrimaryPositionSql), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (position.IsFailure) return position.Error!;
        return string.IsNullOrWhiteSpace(position.Value)
            ? DataErrors.Unsupported("The primary reports no replication position (MySQL: GTID mode is off).")
            : new CL.Data.Routing.WriteToken(position.Value);
    }

    /// <summary>A view of <paramref name="parent"/> whose reads use <paramref name="preference"/>.</summary>
    private Database(Database parent, CL.Data.Routing.ReadPreference preference) : this(parent, parent.Options) => _readFrom = preference;

    private readonly bool _isView;
    private readonly CL.Data.Routing.RoutingState _routing;
    private readonly CL.Data.Routing.ReadPreference? _readFrom;

    /// <summary>
    /// This database with reads routed by <paramref name="preference"/> instead of the connection's <c>ReadPreference</c>
    /// (for example <c>db.ReadFrom(ReadPreference.Primary)</c> for reads that must see the latest data). A cheap view that
    /// shares the connection pools; writes and transactions always use the primary.
    /// </summary>
    public Database ReadFrom(CL.Data.Routing.ReadPreference preference) => new(this, preference);

    /// <summary>The read preference set by <see cref="ReadFrom"/>, or null for the connection setting.</summary>
    public CL.Data.Routing.ReadPreference? ReadPreferenceOverride => _readFrom;

    /// <summary>The key paging cursors are signed with, or null.</summary>
    internal byte[]? CursorSigningKey =>
        Options.CursorSigningKey ?? (string.IsNullOrEmpty(Config.CursorSigningKey) ? null : System.Text.Encoding.UTF8.GetBytes(Config.CursorSigningKey));

    /// <summary>
    /// This database scoped to <paramref name="tenant"/>: <c>[TenantKey]</c> entities are filtered and stamped with it. A cheap
    /// view that shares this database's connection pools (disposing it does nothing).
    /// </summary>
    public Database ForTenant(object tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return new Database(this, Options with { TenantAccessor = new FixedTenant(tenant) });
    }

    private sealed class FixedTenant(object tenant) : CL.Data.Writes.IDataTenantAccessor
    {
        public object? CurrentTenant => tenant;
    }

    /// <summary>Connection name.</summary>
    public string Name { get; }

    // Tables on which the server refused to return columns from a write (SQL Server: triggers), kept on the root.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _readBack = new(StringComparer.Ordinal);

    /// <summary>True when generated values of <paramref name="table"/> must be read with a query after the write.</summary>
    internal bool ReadsBack(string table) => !Root._readBack.IsEmpty && Root._readBack.ContainsKey(table);

    /// <summary>Remembers <paramref name="table"/> when <paramref name="error"/> is that refusal. The statement did not run.</summary>
    internal bool NoteReadsBack(string table, CodeLogic.Core.Results.Error error)
    {
        if (error.Code != CL.Data.Errors.DataErrors.ReturningRefusedCode || !Provider.Dialect.CanReadBack) return false;
        Root._readBack[table] = true;
        return true;
    }

    /// <summary>The provider.</summary>
    public DataProvider Provider { get; }

    /// <summary>Connection settings.</summary>
    public DataConnectionConfig Config { get; }

    /// <summary>Host settings.</summary>
    public DatabaseOptions Options { get; }

    /// <summary>The primary node.</summary>
    public DataNode Primary { get; }

    /// <summary>Enabled replicas.</summary>
    public IReadOnlyList<DataNode> Replicas { get; }

    /// <summary>Naming policy of this connection.</summary>
    public NamingPolicy NamingPolicy => Config.NamingPolicy;

    /// <summary>
    /// The database that owns the connection pools: this one, or the one a view (transaction, <see cref="ReadFrom"/>,
    /// <see cref="ForTenant"/>) was made from. Caches that outlive a view are kept per root.
    /// </summary>
    internal Database Root { get; }

    /// <summary>The provider's default schema for this connection (null where there are no schemas), worked out once.</summary>
    internal string? DefaultSchema { get; }

    /// <summary>The table of <paramref name="map"/> on this connection: its declared schema, else the default one where schemas exist.</summary>
    internal TableRef TableOf(EntityMap map, CL.Data.Mapping.EntityNames names, string? alias = null) =>
        new(names.Table, Provider.Capabilities.Schemas ? map.Schema ?? DefaultSchema : null, alias);

    internal CommandExecutor Executor => _executor;

    /// <summary>The command pipeline of this database.</summary>
    public CommandPipeline Pipeline => _pipeline;

    /// <summary>
    /// Runs a command through the pipeline and then on its node (the primary unless routing chose another),
    /// recording the elapsed time.
    /// </summary>
    internal ValueTask<Result<TResult>> RunAsync<TState, TResult>(CommandContext context, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, Func<TResult, long>? rows = null,
        System.Data.IsolationLevel? transaction = null)
    {
        if (_transaction is not null) context.InTransaction = true;
        return CL.Data.Telemetry.DataTelemetry.Active
            ? ObservedAsync(context, state, body, rows, transaction)
            : RunPipelineAsync(context, state, body, rows, transaction);
    }

    /// <summary>
    /// The pipeline inside a span and the duration metrics. An async method of its own, so the span set as
    /// <c>Activity.Current</c> flows into the pipeline and the driver but never back into the caller.
    /// </summary>
    private async ValueTask<Result<TResult>> ObservedAsync<TState, TResult>(CommandContext context, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, Func<TResult, long>? rows,
        System.Data.IsolationLevel? transaction)
    {
        var started = Stopwatch.GetTimestamp();
        CL.Data.Telemetry.DataTelemetry.StartSpan(context);
        return await CL.Data.Telemetry.DataTelemetry.ObserveAsync(context, RunPipelineAsync(context, state, body, rows, transaction), started)
            .ConfigureAwait(false);
    }

    private ValueTask<Result<TResult>> RunPipelineAsync<TState, TResult>(CommandContext context, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, Func<TResult, long>? rows,
        System.Data.IsolationLevel? transaction)
    {
        // Pooled state machine: the terminal runs once per command and always awaits I/O.
        return _pipeline.ExecuteAsync(context, [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))] async ValueTask<Result<TResult>> (CommandContext ctx) =>
        {
            var started = Stopwatch.GetTimestamp();
            var node = ctx.Node ?? Primary;
            var result = _transaction is { } tx
                ? await tx.ExecuteAsync(ctx.Spec, state, body, ctx.CancellationToken, ctx).ConfigureAwait(false)
                : transaction is { } isolation
                    ? await ExecuteInTransactionAsync(node, ctx, state, body, isolation).ConfigureAwait(false)
                    : await _executor.ExecuteAsync(node, ctx.Spec, state, body, null, null, ctx.CancellationToken, ctx).ConfigureAwait(false);
            ctx.Elapsed = Stopwatch.GetElapsedTime(started);
            if (rows is not null && result.IsSuccess) ctx.Rows = rows(result.Value!);
            _diagnostics.After(ctx, node, result);
            return result;
        });
    }

    /// <summary>A context for a raw statement run as a write (<c>ExecuteSqlAsync</c>).</summary>
    private CommandContext Context(SqlText sql, CommandKind kind, CancellationToken ct, bool isWrite = false) =>
        new(this, new CommandSpec(sql.Render(Provider.Dialect), sql.Parameters), kind, ct) { IsWrite = isWrite, RawSql = true };

    /// <summary>A context for a raw statement with <paramref name="intent"/>: writes go to the primary, primary reads pin it.</summary>
    private CommandContext Context(SqlText sql, CommandKind kind, CancellationToken ct, SqlIntent intent)
    {
        var text = sql.Render(Provider.Dialect);
        var isWrite = SqlClassifier.IsWrite(intent, text, Provider.Dialect.Lexicon);
        return new(this, new CommandSpec(text, sql.Parameters), kind, ct)
        {
            IsWrite = isWrite,
            ReadFrom = intent == SqlIntent.ReadPrimary ? CL.Data.Routing.ReadPreference.Primary : null,
            RawSql = true,
        };
    }

    /// <summary>Creates a database for <paramref name="config"/>, resolving its provider from <see cref="DataProviderRegistry"/>.</summary>
    public static Result<Database> Create(string name, DataConnectionConfig config, DatabaseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var provider = DataProviderRegistry.Get(config.ProviderKey);
        return provider.IsSuccess ? Create(name, provider.Value!, config, options) : provider.Error!;
    }

    /// <summary>Creates a database for <paramref name="config"/> with an explicit provider.</summary>
    public static Result<Database> Create(string name, DataProvider provider, DataConnectionConfig config, DatabaseOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(config);

        if (provider.SpiVersion != DataPackage.SpiVersion)
            return DataErrors.ProviderIncompatible(provider.Name, provider.SpiVersion, DataPackage.SpiVersion);

        if (config.VerifyReplicaRecovery && provider.ReplicaProbe is not CL.Data.Routing.IReplicaRecoveryProbe)
            return DataErrors.Unsupported($"Provider '{provider.Name}' has no native recovery checkpoint probe.");
        if (config.RequireSynchronousWriter && provider.ReplicaProbe is not CL.Data.Routing.ISynchronousWriterProbe)
            return DataErrors.Unsupported($"Provider '{provider.Name}' has no synchronous writer probe.");
        if (config.WriterConnectionStrings.Count > 0 && !config.RequireSynchronousWriter)
            return DataErrors.Validation("Additional writer candidates require synchronous writer verification.");
        if (config.RequireSynchronousWriter && (string.IsNullOrWhiteSpace(config.ExpectedClusterId) || string.IsNullOrWhiteSpace(config.Database)))
            return DataErrors.Validation("Synchronous writer verification requires the expected cluster ID and database name.");

        List<ConfigFieldError> problems = [];
        config.Validate(name, problems);
        provider.Validate(config, name, problems);
        if (problems.Count > 0)
            return DataErrors.Validation($"Connection '{name}' is not configured correctly.",
                string.Join("; ", problems.Select(p => $"{p.Path}: {p.Message}")));

        List<DataNode> created = [];
        try
        {
            options ??= new DatabaseOptions();
            if (options.PasswordProvider is not null && provider.WithPassword("", "x") is null)
                return DataErrors.Unsupported($"Provider '{provider.Name}' takes no password; DatabaseOptions.PasswordProvider cannot be used with it.");
            var primary = CreateNode(name, provider, config, NodeEndpoint.Primary(config), options);
            if (primary.IsFailure) return primary.Error!;
            created.Add(primary.Value!);

            List<DataNode> replicas = [];
            foreach (var replica in config.Replicas.Where(r => r.Enabled))
            {
                var node = CreateNode(name, provider, config, NodeEndpoint.Replica(config, replica), options);
                if (node.IsFailure)
                {
                    DisposeAll(created);
                    return node.Error!;
                }
                created.Add(node.Value!);
                replicas.Add(node.Value!);
            }

            return new Database(name, provider, config, options ?? new DatabaseOptions(), primary.Value!, replicas);
        }
        catch (Exception ex)
        {
            DisposeAll(created);
            return DataErrors.WithDriverDetails(DataErrors.Validation($"Connection '{name}' could not be created.", DataErrors.DriverExceptionContext(ex)), ex, config.IncludeSensitiveErrorDetails);
        }
    }

    /// <summary>Sends <paramref name="event"/> to <see cref="DatabaseOptions.Events"/>; a failing handler never fails the operation.</summary>
    internal void Publish(CL.Data.Events.DataEvent @event)
    {
        try { Options.Events?.Invoke(@event); }
        catch { /* event handlers must not break data operations */ }
    }

    /// <summary>
    /// Takes the named advisory lock, waiting up to <paramref name="timeout"/>. The lock lives on its own connection
    /// until the returned <see cref="DataLock"/> is disposed. <c>data.unsupported</c> on providers without advisory
    /// locks (SQLite), <c>data.lock_not_acquired</c> on timeout.
    /// </summary>
    public ValueTask<Result<DataLock>> AcquireLockAsync(string name, TimeSpan timeout, CancellationToken ct = default) =>
        DataLock.AcquireAsync(this, name, timeout, ct);

    /// <summary>A migration runner for <paramref name="migrations"/> on this connection.</summary>
    public CL.Data.Migrations.MigrationRunner Migrations(IEnumerable<CL.Data.Migrations.IMigration> migrations, CL.Data.Migrations.MigrationOptions? options = null) =>
        new(this, migrations, options);

    /// <summary>Database and table administration for this connection.</summary>
    public CL.Data.Admin.DataAdmin Admin => field ??= new CL.Data.Admin.DataAdmin(this);

    /// <summary>Logical table backups and restores (and SQLite file snapshots) for this connection.</summary>
    public CL.Data.Backup.DataBackup Backup => field ??= new CL.Data.Backup.DataBackup(this);

    /// <summary>Retention purges (<c>[RetainDays]</c>) for this connection.</summary>
    public CL.Data.Retention.DataRetention Retention => field ??= new CL.Data.Retention.DataRetention(this);

    /// <summary>Runs a pre-rendered write through the pipeline (retention batches, admin statements).</summary>
    internal async ValueTask<Result<int>> ExecuteSpecAsync(CommandSpec spec, string operation, string? table, CancellationToken ct)
    {
        var result = await RunAsync(new CommandContext(this, spec, CommandKind.NonQuery, ct) { IsWrite = true, Operation = operation, Table = table }, 0,
            static async (cmd, _, token) => await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false),
            static affected => affected).ConfigureAwait(false);
        InvalidateCache([table is null ? "*" : CL.Data.Writes.DataTags.Table(table)]);
        return result;
    }

    /// <summary>A seed runner for <paramref name="seeds"/> on this connection (run it after schema sync).</summary>
    public CL.Data.Seeding.SeedRunner Seeds(IEnumerable<CL.Data.Seeding.IDataSeed> seeds, CL.Data.Seeding.SeedOptions? options = null) =>
        new(this, seeds, options);

    /// <summary>Schema sync and drift detection for this connection.</summary>
    public CL.Data.Schema.SchemaSync Schema => field ??= new CL.Data.Schema.SchemaSync(this);

    // ── Raw SQL ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs a query and reads every row. <typeparamref name="T"/> is either a scalar (read from the first column)
    /// or a mapped type (columns matched by name). Interpolated values become parameters. The statement's
    /// <see cref="SqlIntent"/> is worked out from its text (<see cref="SqlIntent.Auto"/>): anything but a plain read runs as a write.
    /// </summary>
    public ValueTask<Result<List<T>>> SqlQueryAsync<T>(SqlText sql, CancellationToken ct = default) =>
        QueryCoreAsync<T>(sql, SqlIntent.Auto, ct);

    /// <summary>
    /// Runs a query and reads every row (see <see cref="SqlQueryAsync{T}(SqlText, CancellationToken)"/>), with an explicit
    /// <paramref name="intent"/>: <see cref="SqlIntent.Write"/> for <c>INSERT ... RETURNING</c> and other statements that
    /// change data, <see cref="SqlIntent.ReadPrimary"/> for reads that must see the latest data.
    /// </summary>
    public ValueTask<Result<List<T>>> SqlQueryAsync<T>(SqlText sql, SqlIntent intent, CancellationToken ct = default) =>
        QueryCoreAsync<T>(sql, intent, ct);

    /// <summary>
    /// Runs a query and builds each row with <paramref name="read"/> (catalog queries, custom readers). The statement's
    /// <see cref="SqlIntent"/> is worked out from its text (<see cref="SqlIntent.Auto"/>).
    /// </summary>
    public ValueTask<Result<List<T>>> SqlReadAsync<T>(SqlText sql, Func<DbDataReader, T> read, CancellationToken ct = default) =>
        SqlReadAsync(sql, read, SqlIntent.Auto, ct);

    /// <summary>Runs a statement and builds each row with <paramref name="read"/>, with an explicit <paramref name="intent"/>.</summary>
    public async ValueTask<Result<List<T>>> SqlReadAsync<T>(SqlText sql, Func<DbDataReader, T> read, SqlIntent intent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        var context = Context(sql, CommandKind.Query, ct, intent);
        var result = await RunAsync(context, read,
            static async (cmd, build, token) =>
            {
                List<T> rows = [];
                var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using var readerLifetime = reader.ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) rows.Add(build(reader));
                return rows;
            },
            static list => list.Count).ConfigureAwait(false);
        AfterRaw(context, intent);
        return result;
    }

    /// <summary>Runs a statement and returns the number of affected rows. Raw statements are treated as writes.</summary>
    public ValueTask<Result<int>> ExecuteSqlAsync(SqlText sql, CancellationToken ct = default) => ExecuteSqlAsync(sql, ct, invalidate: true);

    /// <summary>
    /// Runs a statement that changes only <paramref name="tables"/> and returns the number of affected rows. Only cached
    /// results reading those tables are dropped, instead of the whole connection's (use it for batched maintenance such as
    /// pruning, where a full cache flush on every batch would cost more than the statement).
    /// </summary>
    /// <param name="sql">The statement.</param>
    /// <param name="tables">The tables the statement writes (database names, as in <c>[Table(Name = ...)]</c>).</param>
    /// <param name="ct">Cancellation.</param>
    public async ValueTask<Result<int>> ExecuteSqlAsync(SqlText sql, IReadOnlyList<string> tables, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var result = await ExecuteSqlAsync(sql, ct, invalidate: false).ConfigureAwait(false);
        InvalidateCache(tables.Count == 0 ? ["*"] : tables.Select(CL.Data.Writes.DataTags.Table).ToArray());
        return result;
    }

    /// <summary>Runs a raw statement; <paramref name="invalidate"/> false keeps the result cache (CL.Data's own bookkeeping writes).</summary>
    internal async ValueTask<Result<int>> ExecuteSqlAsync(SqlText sql, CancellationToken ct, bool invalidate)
    {
        var result = await RunAsync(Context(sql, CommandKind.NonQuery, ct, isWrite: true), 0,
            static async (cmd, _, token) => await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false),
            static affected => affected).ConfigureAwait(false);
        if (invalidate) InvalidateCache(["*"]);   // raw SQL may change any table
        return result;
    }

    /// <summary>
    /// Runs a query and returns the first column of the first row (default when there is no row or it is NULL). The
    /// statement's <see cref="SqlIntent"/> is worked out from its text (<see cref="SqlIntent.Auto"/>).
    /// </summary>
    public ValueTask<Result<T?>> SqlScalarAsync<T>(SqlText sql, CancellationToken ct = default) =>
        SqlScalarAsync<T>(sql, SqlIntent.Auto, ct);

    /// <summary>Runs a statement and returns the first column of the first row, with an explicit <paramref name="intent"/>.</summary>
    public async ValueTask<Result<T?>> SqlScalarAsync<T>(SqlText sql, SqlIntent intent, CancellationToken ct = default)
    {
        var context = Context(sql, CommandKind.Scalar, ct, intent);
        var result = await RunAsync(context, 0,
            static async (cmd, _, token) =>
            {
                var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using var readerLifetime = reader.ConfigureAwait(false);
                return await reader.ReadAsync(token).ConfigureAwait(false) && !reader.IsDBNull(0)
                    ? ValueReader<T>.Read(reader, 0)
                    : default;
            }).ConfigureAwait(false);
        AfterRaw(context, intent);
        return result;
    }

    /// <summary>Drops the whole connection's cached results after a raw statement that may have changed rows.</summary>
    private void AfterRaw(CommandContext context, SqlIntent intent)
    {
        if (context.IsWrite && SqlClassifier.Invalidates(intent, context.Spec.Sql, Provider.Dialect.Lexicon)) InvalidateCache(["*"]);
    }

    /// <summary>Checks that the primary answers (health checks).</summary>
    public async ValueTask<Result> PingAsync(CancellationToken ct = default) => await PingAsync(Primary, ct).ConfigureAwait(false);

    /// <summary>Checks that <paramref name="node"/> answers. Bypasses the pipeline, so health checks see the node itself.</summary>
    public async ValueTask<Result> PingAsync(DataNode node, CancellationToken ct = default)
    {
        var result = await _executor.ExecuteAsync(node, new CommandSpec(Provider.PingSql, []), 0,
            static async (cmd, _, token) => await cmd.ExecuteScalarAsync(token).ConfigureAwait(false),
            null, null, ct).ConfigureAwait(false);
        return result.ToResult();
    }

    private async ValueTask<Result<List<T>>> QueryCoreAsync<T>(SqlText sql, SqlIntent intent, CancellationToken ct)
    {
        var accessor = RowReader.AccessorFor<T>();
        if (accessor.IsFailure) return accessor.Error!;

        var context = Context(sql, CommandKind.Query, ct, intent);
        var result = await RunAsync(context, (Accessor: accessor.Value, Policy: NamingPolicy),
            static async (cmd, state, token) =>
            {
                var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using var readerLifetime = reader.ConfigureAwait(false);
                return await RowReader.ReadAllAsync(reader, state.Accessor, state.Policy, token).ConfigureAwait(false);
            },
            static list => list.Count).ConfigureAwait(false);
        AfterRaw(context, intent);
        return result;
    }

    /// <summary>Builds the endpoint pool and wraps writer candidates with native session verification when configured.</summary>
    private static Result<DataNode> CreateNode(string database, DataProvider provider, DataConnectionConfig config, NodeEndpoint endpoint, DatabaseOptions options)
    {
        var connectionString = provider.BuildConnectionString(config, endpoint);
        if (connectionString.IsFailure) return connectionString.Error!;
        // With a password provider the driver's data source is made per password, behind one that asks for it.
        DbDataSource Source(NodeEndpoint node, string cs) => options.PasswordProvider is { } password
            ? new RotatingDataSource(cs, secret => provider.CreateDataSource(config, node, provider.WithPassword(cs, secret)!), password, options.PasswordRefreshInterval, options.Time)
            : provider.CreateDataSource(config, node, cs);
        DbDataSource source = Source(endpoint, connectionString.Value!);
        if (endpoint.IsPrimary && config.RequireSynchronousWriter && provider.ReplicaProbe is CL.Data.Routing.ISynchronousWriterProbe probe)
        {
            List<DbDataSource> candidates = [source];
            try
            {
                foreach (var candidate in config.WriterConnectionStrings)
                {
                    if (string.IsNullOrWhiteSpace(candidate)) return DataErrors.Validation("Empty writer candidate connection string.");
                    var writer = endpoint with { ConnectionString = candidate, Host = null, Port = null, Username = null, Password = null };
                    var cs = provider.BuildConnectionString(config, writer);
                    if (cs.IsFailure) return cs.Error!;
                    candidates.Add(Source(writer, cs.Value!));
                }
                source = new CL.Data.Routing.VerifiedWriterDataSource(candidates.ToArray(), probe, config.ExpectedClusterId!, config.CommandTimeoutSeconds);
                candidates.Clear();
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        }
        return new DataNode(endpoint, source, provider, config, database);
    }

    private static void DisposeAll(List<DataNode> nodes)
    {
        foreach (var node in nodes) node.DataSource.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null || _isView) return;   // views own no data sources
        CL.Data.Telemetry.DataTelemetry.Untrack(this);
        await Primary.DisposeAsync().ConfigureAwait(false);
        foreach (var replica in Replicas) await replica.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Provider.Name})";
}
