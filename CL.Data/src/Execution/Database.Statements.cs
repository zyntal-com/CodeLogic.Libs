using System.Data;
using System.Data.Common;
using System.Diagnostics;
using CL.Data.Caching;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Pipeline;
using CL.Data.Query;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Execution;

public sealed partial class Database
{
    /// <summary>The current tenant (from <see cref="DatabaseOptions.TenantAccessor"/>), or null.</summary>
    public object? CurrentTenant => Options.TenantAccessor?.CurrentTenant;

    /// <summary>The current user (from <see cref="DatabaseOptions.UserAccessor"/>), or null.</summary>
    public string? CurrentUser => Options.UserAccessor?.CurrentUser;

    /// <summary>Context for planning writes on this connection.</summary>
    internal WriteContext WriteContext => new()
    {
        Dialect = Provider.Dialect,
        Capabilities = Provider.Capabilities,
        Policy = NamingPolicy,
        DefaultSchema = DefaultSchema,
        MaxBatchSize = Config.MaxBatchSize,
        Time = Options.Time,
        User = CurrentUser,
        Tenant = CurrentTenant,
    };

    /// <summary>A repository for <typeparamref name="T"/>: key lookups and entity writes.</summary>
    public Repository<T> Repository<T>() => new(this);

    /// <summary>A query over <typeparamref name="T"/>.</summary>
    public QueryBuilder<T> Query<T>() => new(this);

    /// <summary>Creates a separate scope for identity resolution and deferred transactional writes.</summary>
    public DataUnitOfWork CreateUnitOfWork() => new(this);

    /// <summary>Starts a standard LINQ query translated through the CL.Data SQL pipeline.</summary>
    public IQueryable<T> AsQueryable<T>() => new DataLinqQuery<T>(new DataLinqProvider<T>(this));

    /// <summary>
    /// Runs <paramref name="work"/> with a raw driver connection: the transaction's connection inside a transaction view,
    /// otherwise a pooled connection of the primary, closed afterwards. An escape hatch for driver features CL.Data does not
    /// wrap; nothing runs through the command pipeline, and the result cache is not invalidated
    /// (call <c>Options.Cache?.Invalidate</c> after writing). Exceptions become CL.Data errors.
    /// </summary>
    public async ValueTask<Result<T>> WithConnectionAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, ValueTask<T>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        DbConnection? owned = null;
        try
        {
            if (_transaction is { } tx)
            {
                if (tx.Inactive is { } completed) return completed;
                // User code may change the session or prepare statements: the transaction resets it (clearing the driver's
                // prepared-statement cache too) before its connection returns to the pool.
                if (Primary.TracksSessions) SessionTracker.MarkHandedToUser(tx.Handles.Connection);
                tx.MarkWritten();   // the caller may write: reads stay on the primary after the commit
                return Primary.ConfirmResult(tx.Handles.Connection, await work(tx.Handles.Connection, tx.Handles.Transaction, ct).ConfigureAwait(false));
            }
            owned = await Primary.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            return Primary.ConfirmResult(owned, await work(owned, null, ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            var error = Executor.Map(ex, ct);
            // A failed statement of the caller's ends the transaction on the server as one of CL.Data's own does. An
            // exception that did not come from the driver says nothing about the transaction.
            if (ex is DbException or OperationCanceledException or TimeoutException) _transaction?.NoteFailure(error);
            return error;
        }
        finally
        {
            if (owned is not null)
            {
                NoteWrite();   // the caller may have written: reads stay on the primary for the sticky window
                await Primary.ReturnAsync(owned, dirty: true, handedToUser: true).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Bulk inserts for <typeparamref name="T"/> through the provider's native bulk path.</summary>
    public CL.Data.Bulk.DataBulk<T> Bulk<T>() => new(this);

    /// <summary>A batch of queries sent in one round trip.</summary>
    public DataBatch Batch() => new(this);

    // ── Transactions ────────────────────────────────────────────────────────

    /// <summary>
    /// Starts a transaction on the primary. Run work through <see cref="DataTransaction.Db"/> (or its
    /// <c>Repository</c>/<c>Query</c>), then commit; disposing without committing rolls back.
    /// </summary>
    public ValueTask<Result<DataTransaction>> BeginTransactionAsync(System.Data.IsolationLevel? isolation = null, CancellationToken ct = default)
    {
        if (_transaction is not null)
            return ValueTask.FromResult<Result<DataTransaction>>(
                DataErrors.Validation("This database is already inside a transaction; use savepoints for nested work."));
        return DataTransaction.BeginAsync(this, isolation, ct);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction: commits when it succeeds, rolls back when it fails or throws, and
    /// retries the whole unit (up to <paramref name="maxAttempts"/>) after a deadlock, serialization failure or lock timeout of the work or
    /// of the commit (when the database definitely rejected it) and a successful rollback. Inside an existing
    /// transaction the work joins it instead.
    /// </summary>
    public async ValueTask<Result<TResult>> InTransactionAsync<TResult>(Func<DataTransaction, CancellationToken, ValueTask<Result<TResult>>> work,
        System.Data.IsolationLevel? isolation = null, int maxAttempts = 3, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_transaction is not null) return await work(_transaction, ct).ConfigureAwait(false);

        var unitStarted = Options.Time.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            var begun = await DataTransaction.BeginAsync(this, isolation, ct).ConfigureAwait(false);
            if (begun.IsFailure) return begun.Error!;

            var transaction = begun.Value!;
            await using var transactionLifetime = transaction.ConfigureAwait(false);
            Result<TResult> result;
            try
            {
                result = await work(transaction, ct).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            Error failure;
            if (result.IsSuccess)
            {
                if (transaction.Committed) return result;   // the work committed itself
                var committed = await transaction.CommitAsync(ct).ConfigureAwait(false);
                if (committed.IsSuccess) return result;
                // Only a definite rejection can run again: an unconfirmed commit has its own code and may have taken effect.
                failure = committed.Error!;
                if (!IsRetryable(failure)) return failure;
            }
            else
            {
                if (transaction.IsCompleted) return result;
                failure = result.Error!;
            }
            var rolledBack = await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            if (rolledBack.IsFailure) return DataErrors.RollbackFailed(failure, rolledBack.Error!);

            if (attempt >= maxAttempts || !IsRetryable(failure)) return failure;
            try
            {
                // Jitter: units that deadlocked with each other must not come back at the same moment.
                var delay = (double)Math.Max(1, Config.RetryBaseDelayMs) * attempt * (0.5 + Random.Shared.NextDouble());
                if (Config.RetryBudgetMs > 0 && Options.Time.GetElapsedTime(unitStarted).TotalMilliseconds + delay >= Config.RetryBudgetMs) return failure;
                await Task.Delay(TimeSpan.FromMilliseconds(delay), Options.Time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return DataErrors.Cancelled();
            }
        }
    }

    /// <summary>Runs <paramref name="work"/> in a transaction (see the generic overload).</summary>
    public async ValueTask<Result> InTransactionAsync(Func<DataTransaction, CancellationToken, ValueTask<Result>> work,
        System.Data.IsolationLevel? isolation = null, int maxAttempts = 3, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var result = await InTransactionAsync<bool>(async (tx, token) =>
        {
            var inner = await work(tx, token).ConfigureAwait(false);
            return inner.IsSuccess ? Result<bool>.Success(true) : inner.Error!;
        }, isolation, maxAttempts, ct).ConfigureAwait(false);
        return result.ToResult();
    }

    // An aborted transaction is as retryable as the statement that aborted it: everything was rolled back.
    private static bool IsRetryable(Error error) =>
        error.Code is DataErrors.DeadlockCode or DataErrors.LockTimeoutCode
        || (error.Code is DataErrors.TransactionAbortedCode or DataErrors.BulkFailedCode && error.InnerError is { } cause && IsRetryable(cause));

    // ── Statements ──────────────────────────────────────────────────────────

    /// <summary>Renders <paramref name="statement"/>, or <c>data.unsupported</c> when the dialect cannot express it.</summary>
    internal Result<RenderedSql> Render(SqlStatement statement)
    {
        try
        {
            var rendered = SqlWriter.Render(statement, Provider.Dialect);
            // A clear error instead of the driver's (SQL Server stops at 2100 parameters): split the IN list or use a join.
            var limit = Provider.Capabilities.ParameterLimit;
            return rendered.Parameters.Count > limit ? DataErrors.ParameterLimit(rendered.Parameters.Count, limit) : rendered;
        }
        catch (SqlRenderException ex)
        {
            return DataErrors.Unsupported(ex.Message);
        }
    }

    /// <summary>Runs a SELECT and materializes every row; with <paramref name="cache"/>, through the result cache.</summary>
    internal async ValueTask<Result<List<T>>> QueryAsync<T>(SqlStatement statement, IEntityAccessor<T>? accessor, string? table,
        IReadOnlyList<string> tags, CancellationToken ct, CachePolicy? cache = null)
    {
        var rendered = Render(statement);
        if (rendered.IsFailure) return rendered.Error!;
        return await QuerySpecAsync(new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), statement is not SelectStatement,
            accessor, table, tags, ct, cache, statement, SelectsColumnsInOrder(statement, accessor?.Map)).ConfigureAwait(false);
    }

    /// <summary>
    /// True when <paramref name="statement"/> selects exactly the columns of <paramref name="map"/>, in mapping order: its
    /// projection is the entity's shared whole-entity projection (<see cref="EntityNames.Projection"/>), which every read
    /// planner uses unless columns were excluded. Rows of such a result are read by position, without column names.
    /// </summary>
    internal bool SelectsColumnsInOrder(SqlStatement statement, EntityMap? map) =>
        map is not null && statement is SelectStatement select
        && ReferenceEquals(select.Projection, map.GetNames(NamingPolicy).Projection(select.From.Alias));

    /// <summary>Runs a pre-rendered query and materializes every row (compiled queries).</summary>
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<Result<List<T>>> QuerySpecAsync<T>(CommandSpec spec, bool isWrite, IEntityAccessor<T>? accessor, string? table,
        IReadOnlyList<string> tags, CancellationToken ct, CachePolicy? cache = null, SqlStatement? tablesFrom = null, bool columnOrder = false)
    {
        if (!isWrite && Cached(spec, CommandKind.Query, cache, table) is { } hit)
        {
            if (cache!.ShareInstances && accessor is not null)
                return new List<T>(hit.Shared<T>() ?? SharedRows(hit, accessor));   // a list of the caller's own, shared elements
            var replay = hit.RentReader();
            try
            {
                var rows = new List<T>(hit.Rows.Length);
                if (accessor is null)
                {
                    while (replay.Read()) rows.Add(ValueReader<T>.Read(replay, 0));
                }
                else
                {
                    var ordinals = RowReader.Ordinals(replay, accessor.Map, NamingPolicy);
                    while (replay.Read()) rows.Add(accessor.Materialize(replay, ordinals));
                }
                return rows;
            }
            finally
            {
                BufferedResultSet.Return(replay);
            }
        }

        var context = new CommandContext(this, spec, CommandKind.Query, ct)
        {
            Operation = isWrite ? "update" : "select",
            Table = table,
            Tags = tags,
            IsWrite = isWrite,
        };
        // An interceptor may replace the SQL while the command runs; the column order is only trusted when none did.
        var result = await ReadAsync(context, isWrite ? null : cache, tablesFrom, table,
            (Accessor: accessor, Policy: NamingPolicy, Context: columnOrder ? context : null),
            static (reader, state, token) => RowReader.ReadAllAsync(reader, state.Accessor, state.Policy, token,
                state.Context is { SqlRewritten: false }),
            static list => list.Count).ConfigureAwait(false);
        if (isWrite) InvalidateCache(tags);
        return result;
    }

    /// <summary>Runs a SELECT and materializes its first row without allocating a result list.</summary>
    internal ValueTask<Result<T?>> QueryFirstAsync<T>(SelectStatement statement, IEntityAccessor<T>? accessor, string? table,
        IReadOnlyList<string> tags, CancellationToken ct, CachePolicy? cache = null)
    {
        var rendered = Render(statement);
        if (rendered.IsFailure) return new(rendered.Error!);
        return QueryFirstSpecAsync(new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), accessor, table, tags, ct,
            cache, statement, SelectsColumnsInOrder(statement, accessor?.Map));
    }

    /// <summary>Runs a pre-rendered SELECT and materializes its first row, or default when there is none.</summary>
    internal ValueTask<Result<T?>> QueryFirstSpecAsync<T>(CommandSpec spec, IEntityAccessor<T>? accessor, string? table,
        IReadOnlyList<string> tags, CancellationToken ct, CachePolicy? cache = null, SqlStatement? tablesFrom = null,
        bool columnOrder = true)
    {
        if (TryCachedFirst(spec, accessor, table, cache, out var cached)) return cached;

        var context = new CommandContext(this, spec, CommandKind.Query, ct)
        {
            Operation = "select",
            Table = table,
            Tags = tags,
        };
        // Trust the planned column order only while the SQL is unchanged; exclusions and replayed results match by name.
        return ReadAsync(context, cache, tablesFrom, table, (Accessor: accessor, Policy: NamingPolicy, Context: columnOrder ? context : null),
            static (reader, state, token) => RowReader.ReadFirstAsync(reader, state.Accessor, state.Policy, token,
                state.Context is { SqlRewritten: false }),
            static row => row is null ? 0 : 1);
    }

    /// <summary>Runs a SELECT and builds each row with <paramref name="materialize"/> (projections, joins, groups).</summary>
    internal async ValueTask<Result<List<TResult>>> QueryProjectedAsync<TResult>(SelectStatement statement, Func<DbDataReader, TResult> materialize,
        string? table, IReadOnlyList<string> tags, CancellationToken ct, CachePolicy? cache = null)
    {
        var rendered = Render(statement);
        if (rendered.IsFailure) return rendered.Error!;
        var context = new CommandContext(this, new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), CommandKind.Query, ct)
        {
            Operation = "select",
            Table = table,
            Tags = tags,
        };
        return await ReadAsync(context, cache, statement, table,
            async (reader, token) =>
            {
                List<TResult> rows = [];
                while (await reader.ReadAsync(token).ConfigureAwait(false)) rows.Add(materialize(reader));
                return rows;
            },
            static list => list.Count).ConfigureAwait(false);
    }

    /// <summary>Runs a statement that returns one value (aggregates, EXISTS).</summary>
    internal async ValueTask<Result<T?>> ScalarAsync<T>(SqlStatement statement, string? table, IReadOnlyList<string> tags, CancellationToken ct,
        CachePolicy? cache = null)
    {
        var rendered = Render(statement);
        if (rendered.IsFailure) return rendered.Error!;
        return await ScalarSpecAsync<T>(new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), table, tags, ct,
            cache, statement).ConfigureAwait(false);
    }

    /// <summary>Runs a pre-rendered statement that returns one value (compiled queries).</summary>
    internal async ValueTask<Result<T?>> ScalarSpecAsync<T>(CommandSpec spec, string? table, IReadOnlyList<string> tags, CancellationToken ct,
        CachePolicy? cache = null, SqlStatement? tablesFrom = null)
    {
        if (Cached(spec, CommandKind.Scalar, cache, table) is { } hit)
        {
            var replay = hit.RentReader();
            try
            {
                return replay.Read() && !replay.IsDBNull(0) ? ValueReader<T>.Read(replay, 0) : default;
            }
            finally
            {
                BufferedResultSet.Return(replay);
            }
        }

        var context = new CommandContext(this, spec, CommandKind.Scalar, ct)
        {
            Operation = "select",
            Table = table,
            Tags = tags,
        };
        return await ReadAsync(context, cache, tablesFrom, table,
            static async (reader, token) => await reader.ReadAsync(token).ConfigureAwait(false) && !reader.IsDBNull(0) ? ValueReader<T>.Read(reader, 0) : default,
            null).ConfigureAwait(false);
    }

    // ── Result cache ────────────────────────────────────────────────────────

    /// <summary>
    /// Runs a reading command and builds its result with <paramref name="read"/>. With a cache policy (outside transactions,
    /// when <see cref="DatabaseOptions.Cache"/> is set) the result set is buffered once and replayed through
    /// <paramref name="read"/> on every hit, so callers always get fresh objects.
    /// </summary>
    /// <remarks>
    /// The cache tags (the tables a statement reads, from <paramref name="tablesFrom"/>, else <paramref name="table"/>) are only
    /// worked out when a result is loaded and stored; a hit never walks the statement.
    /// </remarks>
    private ValueTask<Result<TResult>> ReadAsync<TResult>(CommandContext context, CachePolicy? cache, SqlStatement? tablesFrom, string? table,
        Func<DbDataReader, CancellationToken, ValueTask<TResult>> read, Func<TResult, long>? rows) =>
        ReadAsync(context, cache, tablesFrom, table, read, static (reader, build, token) => build(reader, token), rows);

    /// <summary>
    /// Runs a reading command, through the result cache when <paramref name="cache"/> is set. <paramref name="state"/> is passed
    /// to <paramref name="read"/>, so callers need no closure.
    /// </summary>
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<Result<TResult>> ReadAsync<TState, TResult>(CommandContext context, CachePolicy? cache, SqlStatement? tablesFrom,
        string? table, TState state, Func<DbDataReader, TState, CancellationToken, ValueTask<TResult>> read, Func<TResult, long>? rows)
    {
        if (cache is not null && !CacheHashAlgorithms.IsSupported(cache.HashAlgorithm))
            return DataErrors.CacheHashUnsupported(cache.HashAlgorithm);
        if (cache is null || ReadCache is not { } store)
        {
            return await RunAsync(context, (State: state, Read: read),
                static async (cmd, s, token) =>
                {
                    var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                    await using var readerLifetime = reader.ConfigureAwait(false);
                    return await s.Read(reader, s.State, token).ConfigureAwait(false);
                }, rows).ConfigureAwait(false);
        }

        // A hit needs neither the loader nor its closure (which is why the miss path is a method of its own): look the
        // result up first. A warm or shielded query is looked up this way once it is tracked.
        var key = CacheKey(context.Spec, context.Kind, context.ReadFrom, cache, out var rented);
        var plain = cache.Refresh is null && cache.InvalidateOnWrite;
        var lookedUp = plain;
        object? cached;
        bool hit;
        try
        {
            hit = plain ? store.TryGetPlain(key, out cached) : store.TryGetTracked(key, out cached, out lookedUp);
            if (!hit && rented is not null) key = key with { Verification = key.Verification.ToArray() };
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
        if (hit)
        {
            if (store.Config.PublishEvents)
                Publish(new CL.Data.Events.CacheHitEvent(Name, Provider.Name, Options.Time.GetUtcNow(), context.Table));
        }
        else
        {
            var loaded = await LoadCachedAsync(store, key, context, cache, tablesFrom, table, lookedUp).ConfigureAwait(false);
            if (loaded.IsFailure) return loaded.Error!;
            cached = loaded.Value;
        }

        var replay = ((BufferedResultSet)cached!).CreateReader();
        await using var replayLifetime = replay.ConfigureAwait(false);
        return Result<TResult>.Success(await read(replay, state, context.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The result cache when reads of this database (view) may use it: not inside a transaction, and not with interceptors or
    /// middleware that must see every command.
    /// </summary>
    private DataCache? ReadCache =>
        // A cached result says nothing about the position a ReadAfter view has to see.
        Options.Cache is not { } store || _transaction is not null || _readAfter is not null
        || (Options.Interceptors.Count > 0 && Options.Interceptors.Any(static hook => !hook.AllowsCachedReads))
        || Options.Middleware.Count > 0 || Config.RequireSynchronousWriter || Config.VerifyReplicaRecovery
            ? null
            : store;

    /// <summary>
    /// The cached result of a command under an ordinary policy, or null. This is all a hit costs: the key and one lookup,
    /// before any command context is built. A miss is not counted here; the caller goes on to <see cref="ReadAsync{TState, TResult}"/>,
    /// which looks again, counts and loads.
    /// </summary>
    /// <summary>
    /// The first row of a command's cached result under an ordinary policy; false when it is not cached. Needs nothing but
    /// the command: callers that have more to prepare for a database read (tags, a context) can ask this first.
    /// </summary>
    internal bool TryCachedFirst<T>(in CommandSpec spec, IEntityAccessor<T>? accessor, string? table, CachePolicy? cache,
        out ValueTask<Result<T?>> result)
    {
        if (Cached(spec, CommandKind.Query, cache, table) is not { } hit)
        {
            result = default;
            return false;
        }

        if (cache!.ShareInstances && accessor is not null)
        {
            try
            {
                var shared = hit.Shared<T>() ?? SharedRows(hit, accessor);
                result = new(Result<T?>.Success(shared.Length == 0 ? default : shared[0]));
            }
            catch (Exception ex)
            {
                result = ValueTask.FromException<Result<T?>>(ex);
            }
            return true;
        }

        var replay = hit.RentReader();
        try
        {
            var row = !replay.Read() ? default
                : accessor is null ? ValueReader<T>.Read(replay, 0)
                : accessor.Materialize(replay, RowReader.Ordinals(replay, accessor.Map, NamingPolicy));
            result = new(Result<T?>.Success(row));
        }
        catch (Exception ex)
        {
            result = ValueTask.FromException<Result<T?>>(ex);   // as the awaited path reports it
        }
        finally
        {
            BufferedResultSet.Return(replay);
        }
        return true;
    }

    /// <summary>Builds the entities of a cached result once, for every caller that may share them (<see cref="CachePolicy.ShareInstances"/>).</summary>
    private T[] SharedRows<T>(BufferedResultSet hit, IEntityAccessor<T> accessor)
    {
        var replay = hit.RentReader();
        try
        {
            var rows = new T[hit.Rows.Length];
            var ordinals = RowReader.Ordinals(replay, accessor.Map, NamingPolicy);
            for (var i = 0; i < rows.Length && replay.Read(); i++) rows[i] = accessor.Materialize(replay, ordinals);
            return hit.Share(rows);
        }
        finally
        {
            BufferedResultSet.Return(replay);
        }
    }

    private BufferedResultSet? Cached(in CommandSpec spec, CommandKind kind, CachePolicy? cache, string? table)
    {
        if (cache is null || !CacheHashAlgorithms.IsSupported(cache.HashAlgorithm) || cache.Refresh is not null || !cache.InvalidateOnWrite || ReadCache is not { } store)
            return null;
        var key = CacheKey(spec, kind, null, cache, out var rented);
        object? cached;
        try
        {
            if (!store.TryProbe(key, out cached)) return null;
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
        if (store.Config.PublishEvents)
            Publish(new CL.Data.Events.CacheHitEvent(Name, Provider.Name, Options.Time.GetUtcNow(), table));
        return (BufferedResultSet)cached!;
    }

    /// <summary>The buffered result of <paramref name="context"/> from the cache, loading (and storing) it on a miss.</summary>
    private ValueTask<Result<object>> LoadCachedAsync(DataCache store, ResultCacheKey key, CommandContext context, CachePolicy cache,
        SqlStatement? tablesFrom, string? table, bool lookedUp)
    {
        return store.GetOrLoadAsync(key, cache, async token =>
        {
            // Background refreshes run later with their own token; the caller's request may be long gone.
            var run = token == context.CancellationToken ? context : context.Renew(token);
            var buffered = await RunAsync(run, 0,
                static async (cmd, _, token) =>
                {
                    var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                    await using var readerLifetime = reader.ConfigureAwait(false);
                    return await BufferedResultSet.CaptureAsync(reader, token).ConfigureAwait(false);
                }, static set => set.Rows.Length).ConfigureAwait(false);
            if (buffered.IsFailure) return buffered.Error!;
            var tables = tablesFrom is not null ? SqlTables.Of(tablesFrom) : table is null ? [] : [table];
            return Result<(object, long, IReadOnlyList<string>)>.Success((buffered.Value!, buffered.Value!.Size, CacheTags(tables, context)));
        }, context.CancellationToken, store.Config.PublishEvents ? hit => Publish(hit
            ? new CL.Data.Events.CacheHitEvent(Name, Provider.Name, Options.Time.GetUtcNow(), context.Table)
            : new CL.Data.Events.CacheMissEvent(Name, Provider.Name, Options.Time.GetUtcNow(), context.Table)) : null, lookedUp);
    }

    /// <summary>
    /// The cache key of a command: connection, kind, SQL, parameter values and the policy's freshness settings. Queries that
    /// differ only in policy must not share an entry: one stored under <c>InvalidateOnWrite = false</c> (or with a refresh, a
    /// longer TTL or other tags) survives writes that a default-policy caller expects to drop it.
    /// </summary>
    private ResultCacheKey CacheKey(in CommandSpec spec, CommandKind kind, CL.Data.Routing.ReadPreference? readFrom, CachePolicy policy, out byte[]? rented)
    {
        // Written as bytes on the stack and hashed once: no text is built. The SQL goes in as its own hash, which compiled
        // queries and key lookups carry with the text; a command whose text is another string (an interceptor rewrote it)
        // gets the hash of the text it actually has.
        var writer = new CL.Data.Caching.CacheKeyWriter(stackalloc byte[512]);
        try
        {
            if (spec.Parameters is CompiledCacheParameters prepared && spec.Key is { } planned &&
                ReferenceEquals(planned.Sql, spec.Sql) && policy.Tags.Count == 0)
            {
                prepared.WriteKey(ref writer);
                if (Replicas.Count > 0)
                    writer.WriteReadPreference((int)(readFrom ?? ReadPreferenceOverride ?? Config.ReadPreference));
                return writer.Finish(policy.HashAlgorithm, out rented) with { Strategy = CacheKeyStrategy.CompiledArguments };
            }
            writer.WriteUInt128((_nameKey ??= CL.Data.Caching.SqlKey.Of(Name)).Hash);
            writer.WriteInt32((int)kind);
            writer.WriteUInt128(spec.Key is { } known && ReferenceEquals(known.Sql, spec.Sql) ? known.Hash : CL.Data.Caching.SqlKey.HashOf(spec.Sql));
            if (Replicas.Count > 0)
                writer.WriteReadPreference((int)(readFrom ?? ReadPreferenceOverride ?? Config.ReadPreference));
            var parameters = spec.Parameters;
            for (var i = 0; i < parameters.Count; i++)
            {
                writer.BeginParameter();
                parameters[i].WriteKey(ref writer);
            }
            writer.WritePolicy(policy);
            return writer.Finish(policy.HashAlgorithm, out rented);
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>Hash of <see cref="Name"/> (the first part of every cache key of this database).</summary>
    private CL.Data.Caching.SqlKey? _nameKey;

    /// <summary>
    /// Tags of a cached result: one per table read, plus the connection-wide tag. A key lookup that reads only its own table
    /// (the entity cache) is tagged with its row and with <see cref="DataTags.Entities"/> instead of the table, so writes to
    /// other rows keep it.
    /// </summary>
    private string[] CacheTags(IReadOnlyList<string> tables, CommandContext context)
    {
        if (tables.Count == 1 && context.Table == tables[0] && context.Tags is [var only]
            && only.StartsWith("entity:", StringComparison.Ordinal))
            return [Name + "|" + only, Name + "|" + DataTags.Entities(tables[0]), Name + "|*"];
        var tags = new string[tables.Count + 1];
        for (var i = 0; i < tables.Count; i++) tags[i] = Name + "|" + DataTags.Table(tables[i]);
        tags[^1] = Name + "|*";
        return tags;
    }

    /// <summary>
    /// Drops cached results tagged with any of <paramref name="tags"/> (<c>table:...</c>, <c>entity:...</c>, or <c>*</c> for the whole
    /// connection). Inside a transaction the invalidation waits for commit.
    /// </summary>
    internal void InvalidateCache(IReadOnlyList<string> tags)
    {
        if (Options.Cache is null || tags.Count == 0) return;
        var prefixed = new string[tags.Count];
        for (var i = 0; i < tags.Count; i++) prefixed[i] = Name + "|" + tags[i];
        if (_transaction is not { } transaction)
        {
            Options.Cache.Invalidate(prefixed);
            return;
        }
        // Whether a write names its rows is decided per write, here: at commit the tags of all the transaction's writes are
        // invalidated together, and a row named by one write must not keep the key lookups a set-based write of the same
        // table has to drop.
        transaction.DeferInvalidation(prefixed);
        transaction.DeferInvalidation(DataCache.WholeTableEntityTags(prefixed));
    }

    /// <summary>
    /// Runs planned writes in order and returns the total affected rows. Generated values (RETURNING/OUTPUT or the
    /// last-insert-id) are written back to <paramref name="entities"/>; row checks turn a missing row into
    /// <c>data.concurrency</c> or <c>data.not_found</c>; success hooks run after each statement succeeds.
    /// </summary>
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<Result<int>> ExecuteWritesAsync<T>(IReadOnlyList<WriteCommand> commands, IReadOnlyList<T> entities,
        IEntityAccessor<T> accessor, CancellationToken ct)
    {
        try
        {
            return await ExecuteWritesCoreAsync(commands, entities, accessor, ct).ConfigureAwait(false);
        }
        finally
        {
            // Even a partly failed batch may have changed rows (outside a transaction): drop what it touched. Inserted rows
            // are named by key (a key lookup may have cached "not found" for them); when a key is not known, the table tag
            // alone drops every key lookup of the table.
            if (Options.Cache is not null) InvalidateCache(WriteTags(commands, entities, accessor));
        }
    }

    private const int MaxNamedInsertRows = 64;

    private static IReadOnlyList<string> WriteTags<T>(IReadOnlyList<WriteCommand> commands, IReadOnlyList<T> entities, IEntityAccessor<T> accessor)
    {
        // The usual write is one command with its own tags and no inserted rows to name.
        if (commands.Count == 1 && commands[0].Kind != WriteKind.Insert) return commands[0].Tags;

        HashSet<string> tags = [];
        string? named = null;   // the table whose inserted rows are already named (every insert command covers all entities)
        foreach (var command in commands)
        {
            foreach (var tag in command.Tags) tags.Add(tag);
            // A large insert drops the table's key lookups as a whole (the table tag alone does that) instead of one tag per row.
            if (command.Kind != WriteKind.Insert || entities.Count > MaxNamedInsertRows || command.Table == named) continue;
            named = command.Table;
            List<string> keys = new(entities.Count);
            foreach (var entity in entities)
            {
                var key = accessor.GetKey(entity);
                if (!IsKnownKey(key)) { keys.Clear(); break; }
                keys.Add(DataTags.Entity(command.Table, key));
            }
            foreach (var key in keys) tags.Add(key);
        }
        return [.. tags];
    }

    // A key with no value, or an identity that was not read back (0), names no row.
    private static bool IsKnownKey(EntityKey key)
    {
        if (key.IsDefault) return false;
        for (var i = 0; i < key.Count; i++)
            if (key[i] is null or 0L or 0) return false;
        return true;
    }

    /// <summary>Runs a <c>SELECT 1 ... LIMIT 1</c> on the primary (inside the current transaction, if any).</summary>
    private async ValueTask<Result<bool>> RowExistsAsync(SqlStatement check, string table, CancellationToken ct)
    {
        var rendered = Render(check);
        if (rendered.IsFailure) return rendered.Error!;
        var context = new CommandContext(this, new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), CommandKind.Query, ct)
        {
            Operation = "select",
            Table = table,
            IsWrite = true,   // read your own write: always the primary
        };
        return await RunAsync(context, 0, static async (cmd, _, token) =>
        {
            var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
            await using var readerLifetime = reader.ConfigureAwait(false);
            return await reader.ReadAsync(token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<Result<int>> ExecuteWritesCoreAsync<T>(IReadOnlyList<WriteCommand> commands, IReadOnlyList<T> entities,
        IEntityAccessor<T> accessor, CancellationToken ct)
    {
        var total = 0;
        foreach (var command in commands)
        {
            var readBack = command is { Returns: true, Rows: 1 } && ReadsBack(command.Table);
        retry:
            var rendered = Render(readBack ? WritePlanner.ReadBack(command, accessor, entities[command.EntityIndex(0)], WriteContext) : command.Statement);
            if (rendered.IsFailure) return rendered.Error!;

            // Without RETURNING only the first identity of a multi-row INSERT is reported. Where the provider's identities
            // need not be consecutive, the step between them is read in the same round trip.
            var stepSql = command is { IdentityFromLastInsertId: not null, Rows: > 1 } ? Provider.IdentityStepSql : null;
            var text = stepSql is null ? rendered.Value!.Text : rendered.Value!.Text + ";\n" + stepSql;
            var context = new CommandContext(this, new CommandSpec(text, rendered.Value.Parameters), CommandKind.NonQuery, ct)
            {
                Operation = command.Kind switch
                {
                    WriteKind.Insert => "insert",
                    WriteKind.Update => "update",
                    WriteKind.Delete => "delete",
                    WriteKind.Upsert => "upsert",
                    _ => command.Kind.ToString().ToLowerInvariant(),
                },
                Table = command.Table,
                IsWrite = true,
                Tags = command.Tags,
                RepeatOnDeadlock = command.RepeatOnDeadlock,
            };

            var transaction = command.RequiresTransaction ? _transaction : null;
            var savepoint = "";
            if (transaction is not null)
            {
                savepoint = "cl_" + Guid.NewGuid().ToString("N")[..29];
                var saved = await transaction.SavepointAsync(savepoint, ct).ConfigureAwait(false);
                if (saved.IsFailure) return saved.Error!;
            }

            var state = (Command: command, Entities: entities, Accessor: accessor, Provider, ReadsStep: stepSql is not null);
            var result = await RunAsync(context, state, [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))] static async ValueTask<int> (cmd, s, token) =>
                {
                    var c = s.Command;
                    if (c.Check == RowCheck.Empty)
                    {
                        var guard = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                        await using var guardLifetime = guard.ConfigureAwait(false);
                        return await guard.ReadAsync(token).ConfigureAwait(false) ? 1 : 0;
                    }
                    if (c.Returns)
                    {
                        var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                        await using var readerLifetime = reader.ConfigureAwait(false);
                        var row = 0;
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            var entity = s.Entities[c.EntityIndex(row++)];
                            for (var i = 0; i < c.ReturnedColumns.Count; i++)
                                if (!reader.IsDBNull(i)) s.Accessor.SetValue(entity, c.ReturnedColumns[i].Ordinal, reader.GetValue(i));
                        }
                        // A statement with RETURNING affected the rows it returned.
                        return row;
                    }

                    int affected;
                    var step = 1L;
                    if (s.ReadsStep)
                    {
                        // INSERT; SELECT <step>: the INSERT has no rows of its own, the query's single row is the step.
                        var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                        await using var readerLifetime = reader.ConfigureAwait(false);
                        do
                        {
                            if (reader.FieldCount > 0 && await reader.ReadAsync(token).ConfigureAwait(false) && !reader.IsDBNull(0))
                                step = Math.Max(1, Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
                        }
                        while (await reader.NextResultAsync(token).ConfigureAwait(false));
                        affected = reader.RecordsAffected;
                    }
                    else
                    {
                        affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    if (c.IdentityFromLastInsertId is { } identity && s.Provider.ReadLastInsertId(cmd) is { } first)
                    {
                        // A multi-row INSERT gets identities one step apart, starting at the first one.
                        var start = Convert.ToInt64(first, System.Globalization.CultureInfo.InvariantCulture);
                        for (var i = 0; i < c.Rows; i++) s.Accessor.SetValue(s.Entities[c.EntityIndex(i)], identity.Ordinal, start + i * step);
                    }
                    return affected;
                },
                static affected => affected,
                command.RequiresTransaction ? IsolationLevel.Serializable : null).ConfigureAwait(false);

            if (transaction is not null)
            {
                if (result.IsFailure)
                {
                    // The server ended the transaction (a deadlock): the savepoint went with it and there is nothing to recover.
                    if (transaction.EndedByServer) return result.Error!;
                    var recovered = await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                    // A deadlock victim's whole transaction is already rolled back on MySQL and SQL Server, savepoint included.
                    // Report the deadlock, so InTransactionAsync runs the block again; the transaction is rollback-only either way.
                    if (recovered.IsFailure)
                        return result.Error!.Code == DataErrors.DeadlockCode ? result.Error! : DataErrors.RollbackFailed(result.Error!, recovered.Error!);
                }
                var released = await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                if (result.IsSuccess && released.IsFailure) return released.Error!;
            }
            if (result.IsFailure)
            {
                if (readBack || command is not { Returns: true, Rows: 1 } || !NoteReadsBack(command.Table, result.Error!)) return result.Error!;
                readBack = true;
                goto retry;   // refused before it ran
            }
            if (command.Check == RowCheck.Empty)
            {
                if (result.Value != 0) return DataErrors.Conflict(command.ConflictMessage ?? $"A row in '{command.Table}' with the same key belongs to another tenant.");
                continue;
            }
            if (command.Check == RowCheck.ExactlyOne && result.Value == 0 && command.MatchCheck is { } match
                && Provider.Capabilities.AffectedRowsCountChangesOnly)
            {
                // The provider counts changed rows only: the row may have matched with nothing to change.
                var matched = await RowExistsAsync(match, command.Table, ct).ConfigureAwait(false);
                if (matched.IsFailure) return matched.Error!;
                if (matched.Value) result = 1;
            }
            if (command.Check == RowCheck.ExactlyOne && result.Value != 1)
                return accessor.Map.ConcurrencyToken is not null
                    ? DataErrors.Concurrency(command.Table)
                    : DataErrors.NotFound($"The row in '{command.Table}' no longer exists.");

            command.OnSuccess?.Invoke();
            total += result.Value;
        }
        return total;
    }

    /// <summary>
    /// Streams the rows of a SELECT, holding one connection while the caller enumerates. Opening the stream runs through the
    /// pipeline like every other read: interceptors, telemetry, routing (read preference, replicas, stickiness) and
    /// resilience (retry, breaker, timeout) all apply. Only the open and the first execute can be retried; a failure while
    /// rows are being read is thrown, since rows may already have been handed out.
    /// </summary>
    internal async IAsyncEnumerable<T> StreamAsync<T>(SelectStatement statement, IEntityAccessor<T> accessor, string? table,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var rendered = Render(statement);
        if (rendered.IsFailure) throw new DataQueryException(rendered.Error!);
        var context = new CommandContext(this, new CommandSpec(rendered.Value!.Text, rendered.Value.Parameters), CommandKind.Query, ct)
        {
            Operation = "select",
            Table = table,
            Tags = table is null ? [] : DataTags.TableOnly(table),
        };

        var opened = await OpenStreamAsync(context, accessor.Map).ConfigureAwait(false);
        if (opened.IsFailure) throw new DataQueryException(opened.Error!);
        var stream = opened.Value!;
        await using var streamLifetime = stream.ConfigureAwait(false);
        while (true)
        {
            T row;
            try
            {
                if (!await stream.Reader.ReadAsync(ct).ConfigureAwait(false)) yield break;
                row = accessor.Materialize(stream.Reader, stream.Ordinals);
            }
            catch (Exception ex)
            {
                stream.Dirty = true;
                var error = Executor.Map(ex, ct);
                _transaction?.NoteFailure(error);   // a stream reads outside DataTransaction.ExecuteAsync, which notes other failures
                throw new DataQueryException(error);
            }
            yield return row;
        }
    }

    /// <summary>An open reader and what it needs; disposing it closes the reader, the command and an owned connection.</summary>
    private sealed class OpenStream(DataNode node, DbConnection? connection, DbCommand command, DbDataReader reader, int[] ordinals, bool dirty)
        : IAsyncDisposable
    {
        // The transaction's connection when the stream runs inside one (captured before the command is disposed).
        private readonly DbConnection? _shared = connection is null ? command.Connection : null;

        public DbDataReader Reader { get; } = reader;
        public int[] Ordinals { get; } = ordinals;

        /// <summary>Set when reading failed half-way: the session is reset before the connection is reused.</summary>
        public bool Dirty { get; set; } = dirty;

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Reader.DisposeAsync().ConfigureAwait(false);
                await command.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                Dirty = true;
                throw;
            }
            finally
            {
                if (connection is not null) await node.ReturnAsync(connection, Dirty).ConfigureAwait(false);
                else if (Dirty && node.TracksSessions && _shared is not null) SessionTracker.MarkDirty(_shared);
            }
        }
    }

    private ValueTask<Result<OpenStream>> OpenStreamAsync(CommandContext context, EntityMap map)
    {
        if (_transaction is not null) context.InTransaction = true;
        if (!CL.Data.Telemetry.DataTelemetry.Active) return OpenStreamPipelineAsync(context, map);
        var started = Stopwatch.GetTimestamp();
        CL.Data.Telemetry.DataTelemetry.StartSpan(context);
        return CL.Data.Telemetry.DataTelemetry.ObserveAsync(context, OpenStreamPipelineAsync(context, map), started);
    }

    private ValueTask<Result<OpenStream>> OpenStreamPipelineAsync(CommandContext context, EntityMap map) =>
        _pipeline.ExecuteAsync(context, async ctx =>
        {
            var started = Stopwatch.GetTimestamp();
            var node = ctx.Node ?? Primary;
            var result = await OpenOnNodeAsync(node, ctx, map).ConfigureAwait(false);
            ctx.Elapsed = Stopwatch.GetElapsedTime(started);
            _diagnostics.After(ctx, node, result);
            return result;
        });

    private async ValueTask<Result<OpenStream>> OpenOnNodeAsync(DataNode node, CommandContext ctx, EntityMap map)
    {
        var ct = ctx.CancellationToken;
        DbConnection? owned = null;
        DbCommand? command = null;
        DbDataReader? reader = null;
        var opening = false;
        var dirty = node.TracksSessions && ctx.MayDirtySession(Provider);
        try
        {
            if (_transaction is { } tx)
            {
                if (tx.Inactive is { } completed) return completed;
                command = tx.Handles.Connection.CreateCommand();
                command.Transaction = tx.Handles.Transaction;
            }
            else
            {
                opening = true;
                owned = await node.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                opening = false;
                command = owned.CreateCommand();
            }
            _executor.Prepare(command, ctx.Spec);
            reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return new OpenStream(node, owned, command, reader, RowReader.Ordinals(reader, map, NamingPolicy), dirty);
        }
        catch (Exception ex)
        {
            var error = _executor.Fail(ctx, ex, opening, ct);
            _transaction?.NoteFailure(error);
            if (node.TracksSessions && !opening && !CommandExecutor.IsStatementError(error)) dirty = true;
            // Closing a broken reader can throw too: the first error is the one to report, and the connection still goes back.
            try
            {
                if (reader is not null) await reader.DisposeAsync().ConfigureAwait(false);
                if (command is not null) await command.DisposeAsync().ConfigureAwait(false);
            }
            catch { dirty = true; }
            if (owned is not null) await node.ReturnAsync(owned, dirty).ConfigureAwait(false);
            else if (dirty && _transaction is { } tx) SessionTracker.MarkDirty(tx.Handles.Connection);
            return error;
        }
    }

    private async ValueTask<Result<TResult>> ExecuteInTransactionAsync<TState, TResult>(DataNode node, CommandContext ctx, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, IsolationLevel isolation)
    {
        DbConnection connection;
        try
        {
            connection = await node.DataSource.OpenConnectionAsync(ctx.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Executor.Fail(ctx, ex, opening: true, ctx.CancellationToken);
        }

        var dirty = false;
        try
        {
            DbTransaction transaction;
            try
            {
                transaction = await connection.BeginTransactionAsync(isolation, ctx.CancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                dirty = true;
                return Executor.Map(ex, ctx.CancellationToken);
            }

            try
            {
                var result = await Executor.ExecuteAsync(node, ctx.Spec, state, body, connection, transaction, ctx.CancellationToken, ctx).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    var committed = await Executor.CommitAsync(node, connection, transaction, ctx.CancellationToken).ConfigureAwait(false);
                    if (committed.IsSuccess) return result;
                    dirty = true;
                    ctx.FailedTransient = false;
                    return committed.Error!;
                }
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    dirty = true;
                    var error = Executor.Map(ex, ctx.CancellationToken);
                    ctx.FailedTransient = false;
                    return DataErrors.RollbackFailed(result.Error!, error);
                }
                return result;
            }
            finally
            {
                if (!await DataNode.DisposeTransactionAsync(transaction).ConfigureAwait(false)) dirty = true;
            }
        }
        finally
        {
            await node.ReturnAsync(connection, dirty).ConfigureAwait(false);
        }
    }
}
