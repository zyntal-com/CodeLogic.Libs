using System.Data;
using System.Data.Common;
using CL.Data.Errors;
using CL.Data.Providers;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Execution;

/// <summary>A command ready to run: SQL text and its parameters.</summary>
/// <param name="Sql">SQL text with dialect placeholders.</param>
/// <param name="Parameters">Parameter values, in placeholder order (<c>p0</c>, <c>p1</c>, ...).</param>
/// <param name="Timeout">Command timeout; null uses the connection default.</param>
public readonly record struct CommandSpec(string Sql, IReadOnlyList<SqlParameterValue> Parameters, TimeSpan? Timeout = null)
{
    /// <summary>The hash of <see cref="Sql"/> for the result-cache key, when the text is reused between calls (compiled queries, key lookups).</summary>
    internal CL.Data.Caching.SqlKey? Key { get; init; }
}

/// <summary>
/// Runs commands on a node: opens a pooled connection (or uses the caller's), builds the command, binds
/// parameters through the provider's type mapper and maps every failure to a CL.Data error. It never throws
/// for database or cancellation failures.
/// </summary>
internal sealed class CommandExecutor(DataProvider provider, int defaultTimeoutSeconds, bool includeSensitiveErrorDetails = false)
{
    public DataProvider Provider { get; } = provider;

    /// <summary>
    /// Runs <paramref name="body"/> with an open command. When <paramref name="connection"/> is given the command
    /// runs on it (and in <paramref name="transaction"/>); otherwise a pooled connection is opened and closed.
    /// </summary>
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<Result<TResult>> ExecuteAsync<TState, TResult>(
        DataNode node, CommandSpec spec, TState state,
        Func<DbCommand, TState, CancellationToken, ValueTask<TResult>> body,
        DbConnection? connection, DbTransaction? transaction, CancellationToken ct, CL.Data.Pipeline.CommandContext? context = null)
    {
        DbConnection? owned = null;
        var opening = false;
        // Session tracking (providers that reset dirty sessions themselves): raw or rewritten SQL that may change the
        // session, or a command interrupted by anything but a plain statement error, leaves the connection dirty.
        var dirty = node.TracksSessions && context is not null && context.MayDirtySession(Provider);
        try
        {
            if (connection is null)
            {
                opening = true;
                owned = await node.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                opening = false;
                connection = owned;
            }

            var command = connection.CreateCommand();
            await using var commandLifetime = command.ConfigureAwait(false);
            command.Transaction = transaction;
            Prepare(command, spec);
            return Result<TResult>.Success(node.ConfirmResult(connection, await body(command, state, ct).ConfigureAwait(false)));
        }
        catch (Exception ex)
        {
            var error = Fail(context, ex, opening, ct);
            if (node.TracksSessions && !opening && !IsStatementError(error)) dirty = true;
            return error;
        }
        finally
        {
            if (owned is not null) await node.ReturnAsync(owned, dirty).ConfigureAwait(false);
            else if (dirty && connection is not null) SessionTracker.MarkDirty(connection);
        }
    }

    /// <summary>
    /// True for errors the server raised for one statement and that leave the session as it was (constraint violations,
    /// deadlocks, lock waits, permissions). Anything else (timeouts, cancellation, lost connections, driver or mapping
    /// failures) may have interrupted a command half-way.
    /// </summary>
    internal static bool IsStatementError(Error error) => error.Code is
        DataErrors.DuplicateKeyCode or DataErrors.ForeignKeyViolationCode or DataErrors.ConstraintViolationCode or
        DataErrors.ConflictCode or DataErrors.ConcurrencyCode or DataErrors.DeadlockCode or DataErrors.LockTimeoutCode or
        DataErrors.LockNotAcquiredCode or DataErrors.AccessDeniedCode or DataErrors.ValidationCode or DataErrors.ParameterLimitCode;

    /// <summary>Maps <paramref name="exception"/> and records on <paramref name="context"/> whether it is worth retrying.</summary>
    public Error Fail(CL.Data.Pipeline.CommandContext? context, Exception exception, bool opening, CancellationToken ct)
    {
        var error = Map(exception, ct);
        if (context is not null && !ct.IsCancellationRequested)
        {
            context.FailedOpening = opening;
            context.FailedTransient = IsTransient(exception);
        }
        return error;
    }

    /// <summary>Only a definite rejection proves a dispatched commit did not take effect.</summary>
    internal async ValueTask<Result> CommitAsync(DataNode node, DbConnection connection, DbTransaction transaction, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return DataErrors.Cancelled();
        try
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            node.ConfirmResult(connection, true);
            return Result.Success();
        }
        catch (Exception ex)
        {
            var error = Map(ex, ct);
            if (error.Code is DataErrors.CommitUnconfirmedCode or DataErrors.DuplicateKeyCode or
                DataErrors.ForeignKeyViolationCode or DataErrors.ConstraintViolationCode or DataErrors.DeadlockCode or
                DataErrors.LockTimeoutCode or DataErrors.LockNotAcquiredCode or DataErrors.AccessDeniedCode)
                return error;
            return DataErrors.CommitUnconfirmed(error.Code) with { InnerError = error };
        }
    }

    /// <summary>Maps an exception to a CL.Data error (cancellation by <paramref name="ct"/> → <c>data.cancelled</c>).</summary>
    public Error Map(Exception exception, CancellationToken ct)
    {
        if (exception is DataNode.UnconfirmedCommitException) return DataErrors.CommitUnconfirmed();
        if (exception is CL.Data.Routing.UnverifiedWriterException unverified) return MapUnverified(unverified, ct);
        if (exception is OperationCanceledException && ct.IsCancellationRequested) return DataErrors.Cancelled();
        // A full pool is the application's own queue, not a sick database: it has a code of its own.
        if (DataErrors.IsPoolExhausted(exception)) return DataErrors.PoolExhausted(includeSensitiveErrorDetails ? exception.Message : null);
        try
        {
            if (ct.IsCancellationRequested && Provider.Errors.IsCancellation(exception)) return DataErrors.Cancelled();
            return Provider.Errors.Classify(exception, includeSensitiveErrorDetails).Error;
        }
        catch
        {
            // A classifier bug must not hide the original failure.
            return DataErrors.WithDriverDetails(DataErrors.FromDriverException(exception), exception, includeSensitiveErrorDetails);
        }
    }

    /// <summary>
    /// Maps a failed writer verification. When every candidate failed in the driver (unreachable, wrong credentials), the
    /// driver's own classified error is returned, so <c>data.access_denied</c> stays recognisable. When at least one
    /// candidate connected but was rejected, the result is <c>data.unavailable</c> with each candidate's outcome in Details.
    /// </summary>
    private Error MapUnverified(CL.Data.Routing.UnverifiedWriterException exception, CancellationToken ct)
    {
        var failures = exception.Failures;
        if (failures.Count > 0 && failures.All(f => f is not CL.Data.Routing.UnverifiedWriterException))
            return Map(failures[^1], ct);
        var outcomes = failures.Select((f, i) => $"candidate {i + 1}: " + (f is CL.Data.Routing.UnverifiedWriterException
            ? "not a synchronous writer of the expected cluster"
            : Map(f, ct).Code));
        return Error.Unavailable(DataErrors.UnavailableCode, exception.Message, failures.Count > 0 ? string.Join("; ", outcomes) : null);
    }

    /// <summary>True when the provider classifies <paramref name="exception"/> as transient.</summary>
    public bool IsTransient(Exception exception)
    {
        if (exception is DataNode.UnconfirmedCommitException) return false;
        try { return Provider.Errors.Classify(exception).IsTransient; }
        catch { return false; }
    }

    /// <summary>Sets the text, timeout and bound parameters of <paramref name="command"/> from <paramref name="spec"/>.</summary>
    public void Bind(DbCommand command, CommandSpec spec) => Prepare(command, spec);

    internal void Prepare(DbCommand command, CommandSpec spec)
    {
        command.CommandText = spec.Sql;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = spec.Timeout is { } t ? Math.Max(1, (int)Math.Ceiling(t.TotalSeconds)) : defaultTimeoutSeconds;
        var dialect = Provider.Dialect;
        var types = Provider.Types;
        for (var i = 0; i < spec.Parameters.Count; i++)
            command.Parameters.Add(spec.Parameters[i].Create(types, dialect.ParameterName(i)));
    }
}
