using System.Data.Common;
using CL.Data.Errors;
using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace CL.Data.Routing;

/// <summary>Lag and any provider-confirmed reason native replay stopped.</summary>
public readonly record struct ReplicaLagSample(long? LagMs, bool SourceHistoryMissing = false);

/// <summary>
/// Measures how far a replica is behind its primary. Each server provider supplies one (<c>DataProvider.ReplicaProbe</c>);
/// SQLite has none.
/// </summary>
public abstract class ReplicaProbe
{
    /// <summary>The query run on the replica.</summary>
    public abstract string Sql { get; }

    /// <summary>
    /// Reads the lag in milliseconds from the query's result: 0 when caught up, <see cref="Broken"/> when replication is
    /// stopped, null when the server reports nothing (not set up as a replica; routing then treats it as usable).
    /// </summary>
    public abstract ValueTask<long?> ReadLagMsAsync(DbDataReader reader, CancellationToken ct);

    /// <summary>Reads lag and optional diagnostics from the same probe result.</summary>
    public virtual async ValueTask<ReplicaLagSample> ReadSampleAsync(DbDataReader reader, CancellationToken ct) =>
        new(await ReadLagMsAsync(reader, ct).ConfigureAwait(false));

    /// <summary>Lag reported when replication is configured but not running; always above any lag limit.</summary>
    public const long Broken = long.MaxValue;

    /// <summary>Reads column <paramref name="name"/> of the current row as a number, or null (missing column, NULL).</summary>
    protected static double? Number(DbDataReader reader, string name)
    {
        for (var i = 0; i < reader.FieldCount; i++)
        {
            if (!string.Equals(reader.GetName(i), name, StringComparison.OrdinalIgnoreCase)) continue;
            return reader.IsDBNull(i) ? null : Convert.ToDouble(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }
}

/// <summary>
/// A position in the primary's stream of changes (<see cref="Database.GetWriteTokenAsync"/>): hand it to the client after
/// a write and read with <see cref="Database.ReadAfter"/>, on any instance, to see that write from a replica. The text is
/// the database's own position (PostgreSQL: a WAL location; MySQL: a GTID set) and may be stored or sent anywhere; a
/// token that was changed only makes the read go to the primary.
/// </summary>
/// <param name="Position">The position, in the database's notation.</param>
public readonly record struct WriteToken(string Position);

/// <summary>A replica probe that can also say where the primary's change stream stands and whether a node has replayed up to there.</summary>
public interface IReplicaPositionProbe
{
    /// <summary>A query for the primary: its current position as one text value (NULL or empty when the server keeps none).</summary>
    string PrimaryPositionSql { get; }

    /// <summary>
    /// A query for a replica that returns true (or 1) when it has replayed everything up to the position bound as
    /// <paramref name="parameter"/>. A server that is no replica answers true.
    /// </summary>
    string ReachedSql(string parameter);
}

/// <summary>Probes the replicas of a database, updating <see cref="DataNode.LagMs"/> and feeding their circuit breakers.</summary>
public static class ReplicaProbes
{
    /// <summary>
    /// Probes every replica once. A replica that cannot be reached counts as a node failure for its breaker; a successful
    /// probe counts as a success (so an open circuit closes again once the replica is back). Replicas whose circuit is
    /// open are skipped until it lets a trial call through. Returns the replicas probed successfully.
    /// </summary>
    public static async ValueTask<int> ProbeReplicasAsync(this Database db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Provider.ReplicaProbe is not { } probe) return 0;
        // At the same time: one replica that does not answer must not delay what is known about the others.
        var probes = new Task<bool>[db.Replicas.Count];
        for (var i = 0; i < probes.Length; i++) probes[i] = ProbeAsync(db, db.Replicas[i], probe, ct);
        return (await Task.WhenAll(probes).ConfigureAwait(false)).Count(static reached => reached);
    }

    private static async Task<bool> ProbeAsync(Database db, DataNode node, ReplicaProbe probe, CancellationToken ct)
    {
        CL.Common.Resilience.CircuitLease lease = default;
        if (node.Breaker is { } breaker && !breaker.TryAcquire(out lease)) return false;

        var lag = await db.Executor.ExecuteAsync(node, new CommandSpec(probe.Sql, []), probe,
            static async (cmd, p, token) =>
            {
                var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using var readerLifetime = reader.ConfigureAwait(false);
                return await reader.ReadAsync(token).ConfigureAwait(false) ? await p.ReadSampleAsync(reader, token).ConfigureAwait(false) : default;
            }, null, null, ct).ConfigureAwait(false);

        if (lag.IsSuccess)
        {
            node.LagMs = lag.Value.LagMs;
            if (db.Config.VerifyReplicaRecovery && probe is IReplicaRecoveryProbe recovery)
            {
                if (lag.Value.SourceHistoryMissing)
                    node.InvalidateRecovery(db.Options.Time.GetUtcNow(), "source_history_missing");
                else if (lag.Value.LagMs == ReplicaProbe.Broken || (lag.Value.LagMs is null && db.Config.RequireKnownReplicaLag))
                    node.InvalidateRecovery(db.Options.Time.GetUtcNow());
                else await ReplicaRecovery.VerifyAsync(db, node, recovery, ct).ConfigureAwait(false);
            }
            lease.Success();
            return true;
        }
        else if (lag.Error!.Code == DataErrors.UnavailableCode)
        {
            node.LagMs = null;
            if (db.Config.VerifyReplicaRecovery) node.InvalidateRecovery(db.Options.Time.GetUtcNow());
            lease.Failure();
        }
        else
        {
            // Reachable, but the probe itself failed (missing privilege, unsupported view): say nothing about the lag.
            node.LagMs = null;
            if (db.Config.VerifyReplicaRecovery) node.InvalidateRecovery(db.Options.Time.GetUtcNow());
            lease.Ignore();
        }
        return false;
    }

    /// <summary>Probes the replicas on <paramref name="scheduler"/> every <c>ReplicaProbeIntervalSeconds</c>; no-op without replicas.</summary>
    public static IDisposable? StartReplicaProbes(this Database db, DataScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scheduler);
        if (db.Replicas.Count == 0 || db.Provider.ReplicaProbe is null) return null;
        return scheduler.Every($"replica-probe-{db.Name}", TimeSpan.FromSeconds(db.Config.ReplicaProbeIntervalSeconds),
            async token => await db.ProbeReplicasAsync(token).ConfigureAwait(false));
    }
}
