using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Npgsql;

namespace CL.Data.PostgreSql;

/// <summary>PostgreSQL-only operations on a CL.Data database: <c>db.Postgres</c>.</summary>
public static class PostgreSqlDatabaseExtensions
{
    extension(Database db)
    {
        /// <summary>PostgreSQL-only operations; each fails with <c>data.unsupported</c> on another provider.</summary>
        public PostgresFeatures Postgres => new(db);
    }
}

/// <summary>A notification received on a channel (<c>NOTIFY</c>).</summary>
/// <param name="Channel">Channel name.</param>
/// <param name="Payload">Payload text (empty when none was sent).</param>
/// <param name="ProcessId">Backend process that sent it.</param>
public sealed record PostgresNotification(string Channel, string Payload, int ProcessId);

/// <summary>PostgreSQL-only operations (<see cref="PostgreSqlDatabaseExtensions"/>).</summary>
public readonly struct PostgresFeatures(Database db)
{
    /// <summary>Sends <paramref name="payload"/> to every session listening on <paramref name="channel"/> (<c>pg_notify</c>).</summary>
    public async ValueTask<Result> NotifyAsync(string channel, string? payload = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (db.Provider is not PostgreSqlDataProvider) return Unsupported("NOTIFY");
        var sent = await db.SqlReadAsync($"SELECT pg_notify({channel}, {payload ?? ""})", static _ => 0, SqlIntent.SideEffect, ct).ConfigureAwait(false);
        return sent.IsFailure ? sent.Error! : Result.Success();
    }

    /// <summary>
    /// Listens on <paramref name="channel"/> on a dedicated connection of the primary and calls <paramref name="handler"/> for
    /// every notification until the returned listener is disposed. Handler exceptions are swallowed so one bad message does
    /// not stop the listener; a lost connection ends it (dispose and listen again). The handler may dispose the listener:
    /// that call returns at once, and the connection is released when the handler has finished.
    /// </summary>
    public ValueTask<Result<IAsyncDisposable>> ListenAsync(string channel, Func<PostgresNotification, ValueTask> handler, CancellationToken ct) =>
        ListenAsync(channel, handler, ct, null);

    /// <summary>
    /// Starts listening on <paramref name="channel"/> like <see cref="ListenAsync(string, Func{PostgresNotification, ValueTask}, CancellationToken)"/>,
    /// and reports a lost connection through <paramref name="onConnectionLost"/>.
    /// </summary>
    /// <param name="channel">Channel name.</param>
    /// <param name="handler">Called for every notification.</param>
    /// <param name="ct">Cancels opening the listener (not the listener itself).</param>
    /// <param name="onConnectionLost">
    /// Called once, with the driver's exception, when the listener ends because its connection was lost (server restart,
    /// failover, terminated backend); not called when the listener is disposed. No notification arrives after it: dispose the
    /// listener and listen again. Exceptions it throws are swallowed.
    /// </param>
    public async ValueTask<Result<IAsyncDisposable>> ListenAsync(string channel, Func<PostgresNotification, ValueTask> handler, CancellationToken ct = default,
        Func<Exception, ValueTask>? onConnectionLost = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(handler);
        if (db.Provider is not PostgreSqlDataProvider) return Unsupported("LISTEN");
        NpgsqlConnection? connection = null;
        try
        {
            connection = (NpgsqlConnection)await db.Primary.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            var command = new NpgsqlCommand($"LISTEN {db.Provider.Dialect.QuoteIdentifier(channel)}", connection);
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            return new Listener(connection, handler, onConnectionLost);
        }
        catch (Exception ex)
        {
            if (connection is not null)
            {
                // LISTEN may have taken effect even if the command failed or was cancelled before
                // the client received confirmation. Never return an uncertain session to the pool.
                PostgreSqlDataProvider.ClearPoolOf(connection);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            return db.Provider.Errors.Classify(ex, db.Config.IncludeSensitiveErrorDetails).Error;
        }
    }

    /// <summary>Reclaims space and refreshes planner statistics for <typeparamref name="T"/>'s table (<c>VACUUM (ANALYZE)</c>).</summary>
    public async ValueTask<Result> VacuumAnalyzeAsync<T>(CancellationToken ct = default)
    {
        if (db.Provider is not PostgreSqlDataProvider) return Unsupported("VACUUM");
        if (db.Transaction is not null) return DataErrors.Unsupported("VACUUM cannot run inside a transaction.");
        var table = db.Admin.QuotedTable<T>();
        if (table.IsFailure) return table.Error!;
        var done = await db.SqlReadAsync(SqlText.Raw($"VACUUM (ANALYZE) {table.Value}"), static _ => 0, SqlIntent.SideEffect, ct).ConfigureAwait(false);
        return done.IsFailure ? done.Error! : Result.Success();
    }

    private Error Unsupported(string what) => DataErrors.Unsupported($"{what} needs PostgreSQL; this connection uses {db.Provider.Name}.");

    private sealed class Listener : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly Lock _disposeLock = new();
        private Task? _disposeTask;
        // True in code the handler runs: the loop waits for it, so it must not wait for the loop.
        private readonly AsyncLocal<bool> _inHandler = new();

        public Listener(NpgsqlConnection connection, Func<PostgresNotification, ValueTask> handler, Func<Exception, ValueTask>? onConnectionLost)
        {
            _connection = connection;
            connection.Notification += (_, e) =>
            {
                if (_stop.IsCancellationRequested) return;   // disposed while this one was waiting
                _inHandler.Value = true;
                try { handler(new PostgresNotification(e.Channel, e.Payload, e.PID)).AsTask().GetAwaiter().GetResult(); }
                catch { /* a failing handler must not stop the listener */ }
                finally { _inHandler.Value = false; }
            };
            _loop = Task.Run(async () =>
            {
                try
                {
                    while (!_stop.IsCancellationRequested) await connection.WaitAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    // Connection lost: the listener ends. The callback runs on its own task, so it may dispose the
                    // listener (which waits for this loop).
                    if (onConnectionLost is not null && !_stop.IsCancellationRequested)
                    {
                        _ = Task.Run(async () =>
                        {
                            try { await onConnectionLost(ex).ConfigureAwait(false); }
                            catch { /* a failing callback has nobody to report to */ }
                        });
                    }
                }
            });
        }

        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= DisposeCoreAsync();
                return _inHandler.Value ? ValueTask.CompletedTask : new ValueTask(_disposeTask);
            }
        }

        private async Task DisposeCoreAsync()
        {
            try
            {
                await _stop.CancelAsync().ConfigureAwait(false);
                try { await _loop.ConfigureAwait(false); } catch { /* already reported as ended */ }
                // Pooled connections may skip Npgsql's reset on close (postgreSql.connectionReset): stop listening explicitly.
                try
                {
                    var unlisten = new NpgsqlCommand("UNLISTEN *", _connection);
                    await using (unlisten.ConfigureAwait(false)) await unlisten.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // A live session with an unsuccessful UNLISTEN must not re-enter the pool (the driver drops a lost one).
                    if (_connection.State == System.Data.ConnectionState.Open) PostgreSqlDataProvider.ClearPoolOf(_connection);
                }
            }
            finally
            {
                try { await _connection.DisposeAsync().ConfigureAwait(false); }
                finally { _stop.Dispose(); }
            }
        }
    }
}
