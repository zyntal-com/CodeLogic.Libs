using System.Data;
using System.Data.Common;
using CL.Data.Errors;
using CL.Data.Query;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Execution;

/// <summary>
/// A database transaction on one connection of the primary. Everything done through <see cref="Db"/> (repositories,
/// queries, raw SQL) runs inside it. Disposing without <see cref="CommitAsync"/> rolls back. A transaction is not
/// thread-safe: run its commands one at a time.
/// </summary>
public sealed class DataTransaction : IAsyncDisposable
{
    private readonly DbConnection _connection;
    private readonly DbTransaction _transaction;
    private readonly Database _owner;
    private readonly IReadOnlyList<string> _teardown;
    private List<string>? _deferredInvalidations;
    private bool _completed;
    private bool _commitRejected;
    private Error? _rollbackOnly;
    private Error? _aborted;
    private bool _committed;
    private Error? _unconfirmed;
    private bool _dirty;
    private bool _wrote;

    private DataTransaction(Database owner, DbConnection connection, DbTransaction transaction, IReadOnlyList<string> teardown)
    {
        _owner = owner;
        _connection = connection;
        _transaction = transaction;
        _teardown = teardown;
        Db = owner.BoundTo(this);
    }

    /// <summary>The database bound to this transaction.</summary>
    public Database Db { get; }

    /// <summary>True after a commit (including an unconfirmed outcome), rollback or disposal.</summary>
    public bool IsCompleted => _completed;

    /// <summary>
    /// True when a statement failed and the database ended or aborted the transaction: nothing more runs in it and it cannot
    /// commit. Roll it back; where the database only aborted it (PostgreSQL), a rollback to a savepoint makes it usable again.
    /// </summary>
    public bool IsAborted => !_completed && (_aborted ?? _rollbackOnly) is not null;

    /// <summary>True when <see cref="CommitAsync"/> ended the transaction (also with an unconfirmed outcome).</summary>
    internal bool Committed => _committed;

    /// <summary>True when the server ended the transaction itself: its savepoints are gone and only a full rollback is left.</summary>
    internal bool EndedByServer => _serverEnded;
    private bool _serverEnded;

    /// <summary>
    /// Runs every statement under a savepoint of its own where a failed statement would otherwise abort the whole
    /// transaction (PostgreSQL): the failed statement is undone, <see cref="IsAborted"/> stays false and the transaction
    /// carries on, as it does on MySQL, SQL Server and SQLite. Costs two extra round trips per statement on PostgreSQL
    /// and nothing elsewhere. Streaming reads and native bulk copy are not covered. Off by default.
    /// </summary>
    public bool StatementSavepoints { get; set; }

    /// <summary>A repository inside the transaction.</summary>
    public Repository<T> Repository<T>() => Db.Repository<T>();

    /// <summary>A query inside the transaction.</summary>
    public QueryBuilder<T> Query<T>() => Db.Query<T>();

    /// <summary>
    /// Opens a connection and begins a transaction. <paramref name="setup"/> runs on the connection before
    /// <c>BEGIN</c> and <paramref name="teardown"/> after the transaction ends (session settings such as SQLite
    /// <c>PRAGMA foreign_keys</c>, which cannot change inside a transaction).
    /// </summary>
    internal static async ValueTask<Result<DataTransaction>> BeginAsync(Database owner, IsolationLevel? isolation, CancellationToken ct,
        IReadOnlyList<string>? setup = null, IReadOnlyList<string>? teardown = null)
    {
        DbConnection? connection = null;
        try
        {
            connection = await owner.Primary.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            // Session setup changes the session on purpose; reset it before the connection returns to the pool.
            if (setup is { Count: > 0 }) SessionTracker.MarkDirty(connection);
            foreach (var statement in setup ?? [])
            {
                var command = connection.CreateCommand();
                await using var commandLifetime = command.ConfigureAwait(false);
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            var transaction = isolation is { } level
                ? await connection.BeginTransactionAsync(level, ct).ConfigureAwait(false)
                : await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            return new DataTransaction(owner, connection, transaction, teardown ?? []);
        }
        catch (Exception ex)
        {
            if (connection is not null) await owner.Primary.ReturnAsync(connection, dirty: true).ConfigureAwait(false);
            return owner.Executor.Map(ex, ct);
        }
    }

    /// <summary>A transaction that reads one snapshot of the database, or null when the provider offers none here.</summary>
    internal static async ValueTask<Result<DataTransaction?>> BeginSnapshotAsync(Database owner, CancellationToken ct)
    {
        DbConnection? connection = null;
        try
        {
            connection = await owner.Primary.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            if (await owner.Provider.BeginSnapshotAsync(connection, ct).ConfigureAwait(false) is { } transaction)
                return new DataTransaction(owner, connection, transaction, []);
            await owner.Primary.ReturnAsync(connection).ConfigureAwait(false);
            return Result<DataTransaction?>.Success(null);
        }
        catch (Exception ex)
        {
            if (connection is not null) await owner.Primary.ReturnAsync(connection, dirty: true).ConfigureAwait(false);
            return owner.Executor.Map(ex, ct);
        }
    }

    /// <summary>Commits.</summary>
    public async ValueTask<Result> CommitAsync(CancellationToken ct = default)
    {
        if (Inactive is { } inactive) return inactive;
        var result = await _owner.Executor.CommitAsync(_owner.Primary, _connection, _transaction, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            if (result.Error!.Code != DataErrors.CommitUnconfirmedCode)
            {
                _commitRejected = result.Error.Code != DataErrors.CancelledCode;   // a cancelled commit was never sent
                return result;
            }
            _dirty = true;
            _unconfirmed = result.Error;
        }
        _completed = true;
        _committed = true;

        // The database may have committed. Keep the outcome even if cache invalidation fails.
        // The rows become visible now, not when their statements ran: the read-your-writes window starts here.
        if (_wrote) _owner.NoteWrite();
        InvalidateDeferred();
        return result;
    }

    private void InvalidateDeferred()
    {
        if (_deferredInvalidations is not { Count: > 0 } tags) return;
        try { _owner.Options.Cache?.Invalidate(tags.Distinct().ToArray()); }
        catch { Telemetry.DataTelemetry.RecoveryFailed("cache.invalidate"); }
    }

    /// <summary>Records that the transaction changed rows outside the pipeline (native bulk copy, caller code on its connection).</summary>
    internal void MarkWritten() => _wrote = true;

    /// <summary>Queues cache invalidations until the transaction commits (a rollback changed nothing).</summary>
    internal void DeferInvalidation(IEnumerable<string> tags) => (_deferredInvalidations ??= []).AddRange(tags);

    /// <summary>Rolls back.</summary>
    public async ValueTask<Result> RollbackAsync(CancellationToken ct = default)
    {
        if (_unconfirmed is not null) return _unconfirmed;
        if (_completed) return Result.Success();
        try
        {
            await _transaction.RollbackAsync(ct).ConfigureAwait(false);
            _completed = true;
            return Result.Success();
        }
        catch (InvalidOperationException) when (_commitRejected)
        {
            // The database rolled back when it rejected the commit; the driver has nothing left to roll back.
            _completed = true;
            return Result.Success();
        }
        catch (Exception ex)
        {
            _dirty = true;
            _rollbackOnly = _owner.Executor.Map(ex, ct);
            return _rollbackOnly;
        }
    }

    /// <summary>Creates a savepoint you can roll back to without ending the transaction.</summary>
    public ValueTask<Result> SavepointAsync(string name, CancellationToken ct = default) =>
        SavepointCoreAsync(name, static (t, n, token) => t.SaveAsync(n, token), "SAVEPOINT ", ct);

    /// <summary>On success the transaction stays usable. Failure requires a full rollback.</summary>
    public async ValueTask<Result> RollbackToSavepointAsync(string name, CancellationToken ct = default)
    {
        var result = await SavepointCoreAsync(name, static (t, n, token) => t.RollbackAsync(n, token),
            "ROLLBACK TO SAVEPOINT ", ct, whileAborted: true).ConfigureAwait(false);
        if (result.IsSuccess) _aborted = null;   // the database accepts statements again
        else if (InactiveExceptAborted is null)
        {
            _dirty = true;
            _rollbackOnly = Error.Internal(DataErrors.RollbackFailedCode,
                "Savepoint rollback failed. Roll back the entire transaction.", null, result.Error);
        }
        return result;
    }

    /// <summary>Releases a savepoint (a no-op where the provider has no release).</summary>
    public ValueTask<Result> ReleaseSavepointAsync(string name, CancellationToken ct = default) =>
        SavepointCoreAsync(name, static async (t, n, token) =>
        {
            try { await t.ReleaseAsync(n, token).ConfigureAwait(false); }
            catch (NotSupportedException) { }
        }, null, ct);

    private async ValueTask<Result> SavepointCoreAsync(string name, Func<DbTransaction, string, CancellationToken, Task> action,
        string? fallbackSql, CancellationToken ct, bool whileAborted = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if ((whileAborted ? InactiveExceptAborted : Inactive) is { } inactive) return inactive;
        if (!_owner.Provider.Capabilities.Savepoints)
            return DataErrors.Unsupported($"Provider '{_owner.Provider.Name}' does not support savepoints.");
        try
        {
            try
            {
                await action(_transaction, name, ct).ConfigureAwait(false);
            }
            catch (NotSupportedException) when (fallbackSql is not null)
            {
                // The driver has no savepoint API; use the standard statements.
                var command = _connection.CreateCommand();
                await using var commandLifetime = command.ConfigureAwait(false);
                command.Transaction = _transaction;
                command.CommandText = fallbackSql + _owner.Provider.Dialect.QuoteIdentifier(name);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
        catch (Exception ex)
        {
            return _owner.Executor.Map(ex, ct);
        }
    }

    /// <summary>Runs a command on the transaction's connection.</summary>
    internal ValueTask<Result<TResult>> ExecuteAsync<TState, TResult>(CommandSpec spec, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, CancellationToken ct,
        CL.Data.Pipeline.CommandContext? context = null)
    {
        if (Inactive is { } inactive) return ValueTask.FromResult<Result<TResult>>(inactive);
        if (context is null or { IsWrite: true }) _wrote = true;
        if (StatementSavepoints && _owner.Provider.Capabilities.ErrorAbortsTransaction)
            return GuardedAsync(spec, state, body, ct, context);
        var pending = _owner.Executor.ExecuteAsync(_owner.Primary, spec, state, body, _connection, _transaction, ct, context);
        if (!pending.IsCompletedSuccessfully) return Observed(pending);
        var result = pending.Result;
        if (result.IsFailure) NoteFailure(result.Error!);
        return ValueTask.FromResult(result);
    }

    private const string StatementSavepoint = "cl_stmt";

    // One statement under a savepoint: when it fails, only the statement is undone and the transaction stays usable.
    private async ValueTask<Result<TResult>> GuardedAsync<TState, TResult>(CommandSpec spec, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body, CancellationToken ct, CL.Data.Pipeline.CommandContext? context)
    {
        var saved = await SavepointAsync(StatementSavepoint, ct).ConfigureAwait(false);
        if (saved.IsFailure) return saved.Error!;
        var result = await _owner.Executor.ExecuteAsync(_owner.Primary, spec, state, body, _connection, _transaction, ct, context).ConfigureAwait(false);
        if (result.IsFailure)
        {
            NoteFailure(result.Error!);
            // A failed rollback leaves the transaction rollback-only (RollbackToSavepointAsync records that); the
            // statement's own error is what the caller needs either way.
            if (!_serverEnded) await RollbackToSavepointAsync(StatementSavepoint, CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        var released = await ReleaseSavepointAsync(StatementSavepoint, ct).ConfigureAwait(false);
        return released.IsFailure ? released.Error! : result;
    }

    private async ValueTask<Result<TResult>> Observed<TResult>(ValueTask<Result<TResult>> pending)
    {
        var result = await pending.ConfigureAwait(false);
        if (result.IsFailure) NoteFailure(result.Error!);
        return result;
    }

    /// <summary>
    /// Records what a failed statement did to the transaction on the server, so later statements and the commit report it
    /// instead of running outside the transaction or "committing" what the server already rolled back.
    /// </summary>
    internal void NoteFailure(Error error)
    {
        var capabilities = _owner.Provider.Capabilities;
        if (capabilities.DeadlockEndsTransaction && error.Code == DataErrors.DeadlockCode)
        {
            _serverEnded = true;
            _rollbackOnly ??= DataErrors.TransactionAborted(error);
        }
        else if (capabilities.ErrorAbortsTransaction)
        {
            _aborted ??= DataErrors.TransactionAborted(error);
        }
    }

    /// <summary>
    /// The connection and transaction, for work that does not go through <see cref="ExecuteAsync"/> (streaming, native bulk
    /// copy, caller code). Check <see cref="Inactive"/> first: after a commit or rollback the connection is no longer
    /// inside the transaction the caller asked for.
    /// </summary>
    internal (DbConnection Connection, DbTransaction Transaction) Handles => (_connection, _transaction);

    /// <summary>Blocks work after completion or failed recovery while still permitting a full rollback.</summary>
    internal Error? Inactive => InactiveExceptAborted ?? _aborted;

    private Error? InactiveExceptAborted => _unconfirmed ?? (_completed
        ? DataErrors.Validation("The transaction is already completed.")
        : _rollbackOnly);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (!_completed)
        {
            try { await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (InvalidOperationException) when (_commitRejected) { /* rolled back with the rejected commit */ }
            catch { _dirty = true; Telemetry.DataTelemetry.RecoveryFailed("transaction.rollback"); }
            _completed = true;
        }
        if (!await DataNode.DisposeTransactionAsync(_transaction).ConfigureAwait(false)) _dirty = true;
        foreach (var statement in _teardown)
        {
            try
            {
                var command = _connection.CreateCommand();
                await using var commandLifetime = command.ConfigureAwait(false);
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch { _dirty = true; Telemetry.DataTelemetry.RecoveryFailed("session.teardown"); }
        }
        await _owner.Primary.ReturnAsync(_connection, _dirty).ConfigureAwait(false);
    }
}
