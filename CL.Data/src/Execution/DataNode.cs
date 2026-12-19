using System.Data.Common;
using CL.Data.Providers;

namespace CL.Data.Execution;

/// <summary>One server of a connection (the primary or a replica) with its pooled data source.</summary>
public sealed class DataNode : IAsyncDisposable
{
    internal DataNode(NodeEndpoint endpoint, DbDataSource dataSource, DataProvider? provider = null,
        CL.Data.Configuration.DataConnectionConfig? config = null, string? database = null)
    {
        Endpoint = endpoint;
        DataSource = dataSource;
        if (provider is not null && config is not null && provider.ResetsDirtySessions(config))
        {
            _provider = provider;
            _config = config;
            _tags = [new("db.namespace", database), new("cl.data.node", endpoint.Name)];
        }
    }

    /// <summary>Rejects a locally committed result when the verified writer lost synchronous acknowledgement.</summary>
    internal T ConfirmResult<T>(DbConnection connection, T result)
    {
        if (DataSource is CL.Data.Routing.VerifiedWriterDataSource verified && verified.HasUnconfirmedCommit(connection))
            throw new UnconfirmedCommitException();
        return result;
    }

    /// <summary>The caller must reconcile this commit before retrying.</summary>
    internal sealed class UnconfirmedCommitException() : Exception("The server committed locally but could not confirm synchronous replication. Reconcile the outcome before retrying.");

    private int _explaining;
    internal bool TryStartExplain() => Interlocked.CompareExchange(ref _explaining, 1, 0) == 0;
    internal void EndExplain() => Volatile.Write(ref _explaining, 0);

    private readonly KeyValuePair<string, object?>[]? _tags;

    // Set only when CL.Data resets dirty sessions itself (MySQL ConnectionReset = WhenDirty).
    private readonly DataProvider? _provider;
    private readonly CL.Data.Configuration.DataConnectionConfig? _config;

    /// <summary>True when CL.Data tracks dirty sessions on this node and resets them before they return to the pool.</summary>
    internal bool TracksSessions => _provider is not null;

    /// <summary><c>primary</c> or the replica name.</summary>
    public string Name => Endpoint.Name;

    /// <summary>True for the primary.</summary>
    public bool IsPrimary => Endpoint.IsPrimary;

    /// <summary>Endpoint settings.</summary>
    public NodeEndpoint Endpoint { get; }

    /// <summary>The driver data source (connection pool) of this node.</summary>
    public DbDataSource DataSource { get; }

    /// <summary>
    /// The node's circuit breaker (null when <c>CircuitBreakerThreshold</c> is 0). It opens after repeated node failures
    /// (unreachable, connection lost); commands then fail fast with <c>data.circuit_open</c> until a trial call succeeds.
    /// </summary>
    public CL.Common.Resilience.CircuitBreaker? Breaker { get; internal set; }

    /// <summary>The last <see cref="CL.Data.Routing.WriteToken"/> position this node is known to have replayed (it stays replayed).</summary>
    internal volatile string? ReachedPosition;

    /// <summary>
    /// Replication lag in milliseconds (replicas); null when unknown. Set by the replica probe; hosts with their own
    /// monitoring may set it too. Routing skips replicas lagging more than <c>MaxReplicaLagMs</c>.
    /// </summary>
    public long? LagMs
    {
        get { lock (_lagLock) return _lagMs; }
        set { lock (_lagLock) _lagMs = value; }
    }

    private readonly Lock _lagLock = new();
    private long? _lagMs;

    private CL.Data.Routing.ReplicaRecoveryStatus? _recovery;

    /// <summary>Latest fixed-position catch-up check when replica recovery verification is enabled.</summary>
    public CL.Data.Routing.ReplicaRecoveryStatus? Recovery => Volatile.Read(ref _recovery);

    /// <summary>Publishes a probe result only if the previous recovery sample still owns the slot.</summary>
    internal void SetRecovery(CL.Data.Routing.ReplicaRecoveryStatus? previous, CL.Data.Routing.ReplicaRecoveryStatus status) =>
        Interlocked.CompareExchange(ref _recovery, status, previous);

    /// <summary>Immediately removes the replica's checkpoint proof and records the reason.</summary>
    internal void InvalidateRecovery(DateTimeOffset now, string reason = "replica_unavailable") =>
        Interlocked.Exchange(ref _recovery, new(null, false, now, reason));

    /// <summary>True unless the node's circuit is open.</summary>
    public bool IsHealthy => Breaker is null || Breaker.State != CL.Common.Resilience.CircuitState.Open;

    /// <summary>
    /// Returns a pooled connection opened from <see cref="DataSource"/>. When the node tracks sessions and the connection is
    /// <paramref name="dirty"/> (or was marked through <see cref="SessionTracker"/>), its session is reset first; after a
    /// failed reset the provider makes sure the session is not reused as it is. Never throws.
    /// </summary>
    internal ValueTask ReturnAsync(DbConnection connection, bool dirty = false, bool handedToUser = false)
    {
        if (_provider is null) return CloseAsync(connection);
        var mark = SessionTracker.Take(connection);
        dirty |= mark != SessionMark.None;
        handedToUser |= mark == SessionMark.HandedToUser;
        return dirty && connection.State == System.Data.ConnectionState.Open
            ? ResetAndReturnAsync(connection, handedToUser)
            : CloseAsync(connection);
    }

    private static async ValueTask CloseAsync(DbConnection connection)
    {
        try { await connection.DisposeAsync().ConfigureAwait(false); }
        catch { Telemetry.DataTelemetry.RecoveryFailed("connection.dispose"); }
    }

    internal static async ValueTask<bool> DisposeTransactionAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        catch
        {
            Telemetry.DataTelemetry.RecoveryFailed("transaction.dispose");
            return false;
        }
    }

    private async ValueTask ResetAndReturnAsync(DbConnection connection, bool handedToUser)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(_config!.CommandTimeoutSeconds, 1, 30));
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            await _provider!.ResetSessionAsync(connection, _config, handedToUser, cts.Token).ConfigureAwait(false);
            CL.Data.Telemetry.DataTelemetry.SessionResets.Add(1, _tags!);
        }
        catch
        {
            CL.Data.Telemetry.DataTelemetry.SessionResetFailures.Add(1, _tags!);
            if (connection.State == System.Data.ConnectionState.Open)
            {
                try
                {
                    using var cts = new CancellationTokenSource(timeout);
                    await _provider!.DiscardSessionAsync(connection, _config, cts.Token).ConfigureAwait(false);
                }
                catch { /* a session that cannot be talked to is dropped by the driver */ }
            }
        }
        finally
        {
            await CloseAsync(connection).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => DataSource.DisposeAsync();

    /// <inheritdoc />
    public override string ToString() => Name;
}
