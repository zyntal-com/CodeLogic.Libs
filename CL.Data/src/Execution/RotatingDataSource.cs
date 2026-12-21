using System.Data.Common;

namespace CL.Data.Execution;

/// <summary>
/// A data source whose password comes from a callback (<see cref="DatabaseOptions.PasswordProvider"/>): a vault, a
/// rotated secret, a cloud token that is valid for minutes. The password is asked for again once it is older than the
/// refresh interval, and at once when a new connection is refused; a changed password gets a pool of its own and the
/// old pool is closed. Sessions that are already open keep running.
/// </summary>
internal sealed class RotatingDataSource(
    string connectionString, Func<string, DbDataSource> create, Func<CancellationToken, ValueTask<string>> provider, TimeSpan refresh, TimeProvider time) : DbDataSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DbDataSource? _current;
    private string? _password;
    private long _fetchedAt;

    /// <summary>The connection string without the password.</summary>
    public override string ConnectionString { get; } = connectionString;

    private bool Fresh => _current is not null && time.GetElapsedTime(Volatile.Read(ref _fetchedAt)) < refresh;

    /// <summary>The pool for the current password; asks for the password when it is due (or <paramref name="force"/>d). </summary>
    private async ValueTask<DbDataSource> CurrentAsync(bool force, CancellationToken ct)
    {
        if (!force && Fresh) return _current!;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!force && Fresh) return _current!;
            string password;
            try
            {
                password = await provider(ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The password provider returned null.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException && _current is not null)
            {
                // The secret store is down: the password we have may well still be good.
                Volatile.Write(ref _fetchedAt, time.GetTimestamp());
                return _current;
            }
            Volatile.Write(ref _fetchedAt, time.GetTimestamp());
            if (_current is not null && string.Equals(password, _password, StringComparison.Ordinal)) return _current;
            var old = _current;
            _current = create(password);
            _password = password;
            if (old is not null) await old.DisposeAsync().ConfigureAwait(false);   // idle sessions close now, busy ones when returned
            return _current;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    protected override DbConnection CreateDbConnection() =>
        CurrentAsync(false, default).AsTask().GetAwaiter().GetResult().CreateConnection();

    /// <inheritdoc />
    protected override DbConnection OpenDbConnection() => OpenDbConnectionAsync(default).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    protected override async ValueTask<DbConnection> OpenDbConnectionAsync(CancellationToken cancellationToken = default)
    {
        var source = await CurrentAsync(false, cancellationToken).ConfigureAwait(false);
        try
        {
            return await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Refused: the password may have been rotated before its refresh was due. Ask once more, and go again only
            // when that gives another pool than the one that failed. Another caller may have renewed it meanwhile (and closed
            // the pool this one was opening from), so the pools are compared, not whether this call changed the password.
            var renewed = await CurrentAsync(true, cancellationToken).ConfigureAwait(false);
            if (ReferenceEquals(renewed, source)) throw;
            return await renewed.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) _current?.Dispose();
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        if (_current is not null) await _current.DisposeAsync().ConfigureAwait(false);
    }
}
