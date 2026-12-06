using System.Data.Common;

namespace CL.Data.Routing;

/// <summary>Optional check executed on the leased writer connection in a natively fenced cluster.</summary>
public interface ISynchronousWriterProbe
{
    /// <summary>A read-only statement returning the cluster and writer identities for a writable primary with synchronous durability enabled.</summary>
    string SynchronousWriterSql { get; }

    /// <summary>Starts observing driver warnings about synchronous commits on a verified session.</summary>
    void ObserveCommitWarnings(DbConnection connection) { }

    /// <summary>
    /// True when the server reported that a local commit may have missed synchronous replication since the last call.
    /// Reading the flag clears it, so one interrupted commit fails once and later commands on the session run normally.
    /// </summary>
    bool HasUnconfirmedCommit(DbConnection connection) => false;
}

/// <summary>
/// Signals that no candidate session could prove synchronous writer authority. <see cref="Failures"/> holds each
/// candidate's failure (a driver exception, a timeout, or a rejection by the writer check), in the order tried.
/// </summary>
internal sealed class UnverifiedWriterException(IReadOnlyList<Exception>? failures = null)
    : Exception("The endpoint could not establish synchronous writer authority.",
        failures is { Count: > 0 } ? new AggregateException(failures) : null)
{
    /// <summary>Each candidate's failure, in the order the candidates were tried; empty for a single rejection.</summary>
    public IReadOnlyList<Exception> Failures { get; } = failures ?? [];
}

/// <summary>Opens writer connections from candidate pools and verifies authority on the leased session.</summary>
internal sealed class VerifiedWriterDataSource(DbDataSource[] drivers, ISynchronousWriterProbe probe, string expectedCluster, int timeout) : DbDataSource
{
    /// <summary>Checks the driver for a commit whose remote acknowledgement was interrupted.</summary>
    internal bool HasUnconfirmedCommit(DbConnection connection) => probe.HasUnconfirmedCommit(connection);

    private int _lastWriter;
    private string? _identity;
    /// <summary>Callback that invalidates earlier recovery proofs after a change of writer identity.</summary>
    internal Action? WriterChanged { get; set; }
    /// <inheritdoc />
    public override string ConnectionString => drivers[0].ConnectionString;
    /// <summary>Requires callers to open an already verified connection through this data source.</summary>
    protected override DbConnection CreateDbConnection() =>
        throw new NotSupportedException("Open a verified writer connection directly from the data source.");
    /// <summary>Opens a verified connection for synchronous callers.</summary>
    protected override DbConnection OpenDbConnection() => OpenDbConnectionAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>Tries the last successful candidate first and returns the first verified session.</summary>
    protected override async ValueTask<DbConnection> OpenDbConnectionAsync(CancellationToken cancellationToken = default)
    {
        var first = Volatile.Read(ref _lastWriter);
        var failures = new List<Exception>(drivers.Length);
        for (var attempt = 0; attempt < drivers.Length; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = (first + attempt) % drivers.Length;
            try
            {
                var connection = await VerifyAsync(drivers[index], cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _lastWriter, index);
                return connection;
            }
            catch (Exception ex) when (ex is DbException or TimeoutException or UnverifiedWriterException)
            {
                failures.Add(ex);   // keep the cause: a wrong password must not read as "no writer authority"
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new UnverifiedWriterException(failures);
    }

    /// <summary>Verifies cluster identity and synchronous writer status and disposes a rejected connection.</summary>
    private async ValueTask<DbConnection> VerifyAsync(DbDataSource driver, CancellationToken cancellationToken)
    {
        var connection = await driver.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var command = connection.CreateCommand();
            await using var lifetime = command.ConfigureAwait(false);
            command.CommandText = probe.SynchronousWriterSql;
            command.CommandTimeout = timeout;
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var readLifetime = reader.ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ||
                !string.Equals(reader.GetString(0), expectedCluster, StringComparison.OrdinalIgnoreCase) || reader.IsDBNull(1))
                throw new UnverifiedWriterException();
            probe.ObserveCommitWarnings(connection);
            var identity = reader.GetString(1);
            var previous = Interlocked.Exchange(ref _identity, identity);
            if (previous is not null && previous != identity) WriterChanged?.Invoke();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Releases the candidate pools owned by this data source.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var driver in drivers) driver.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Asynchronously releases every candidate pool.</summary>
    protected override async ValueTask DisposeAsyncCore()
    {
        foreach (var driver in drivers) await driver.DisposeAsync().ConfigureAwait(false);
    }
}
