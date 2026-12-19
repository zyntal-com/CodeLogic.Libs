using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CodeLogic.Core.Results;

namespace CL.Data.Routing;

/// <summary>Routing state shared by a database and its views: when the last write happened (reads-your-writes).</summary>
internal sealed class RoutingState
{
    public long LastWriteTicks;
}

/// <summary>
/// Picks the node for each command, just outside the resilience step (so retries stay on the chosen node).
/// <list type="bullet">
/// <item>Writes, transactions and anything a middleware already routed (<see cref="CommandContext.Node"/>) are left alone:
/// writes and transactions run on the primary.</item>
/// <item>Reads follow the read preference: per query (<c>ReadFrom</c>), per view (<see cref="Database.ReadFrom"/>), then
/// the connection's <c>ReadPreference</c>. For <c>StickyAfterWriteMs</c> after a write, reads stay on the primary so
/// callers see their own writes.</item>
/// <item>A replica is chosen at random by weight among the healthy ones (circuit not open) within <c>MaxReplicaLagMs</c>.
/// None available: <c>PreferReplica</c> falls back to the primary, <c>ReplicaOnly</c> fails with <c>data.no_healthy_node</c>.</item>
/// <item>A read that fails because its replica is down (unreachable, circuit open) runs once more on the primary under
/// <c>PreferReplica</c>.</item>
/// </list>
/// Only added to the pipeline when the connection has replicas.
/// </summary>
internal sealed class RoutingMiddleware(RoutingState state, TimeProvider time) : ICommandMiddleware
{
    /// <inheritdoc />
    public async ValueTask<Result<T>> InvokeAsync<T>(CommandContext context, CommandNext<T> next)
    {
        var db = context.Database;
        if (context.IsWrite || context.InTransaction)
        {
            var written = await next.InvokeAsync(context).ConfigureAwait(false);
            if (context.IsWrite) Interlocked.Exchange(ref state.LastWriteTicks, time.GetUtcNow().UtcTicks);
            return written;
        }
        if (context.Node is not null) return await next.InvokeAsync(context).ConfigureAwait(false);

        var preference = context.ReadFrom ?? db.ReadPreferenceOverride ?? db.Config.ReadPreference;
        if (preference == ReadPreference.Primary || (preference == ReadPreference.PreferReplica && Sticky(db)))
            return await next.InvokeAsync(context).ConfigureAwait(false);

        var replica = Pick(db);
        // Read-your-writes by position: the replica must have replayed the caller's write.
        if (replica is not null && db.ReadAfterPosition is { } position && !await ReachedAsync(db, replica, position, context.CancellationToken).ConfigureAwait(false))
            replica = null;
        if (replica is null)
            return preference == ReadPreference.ReplicaOnly
                ? DataErrors.NoHealthyNode(db.Name, "No replica is healthy and within the lag limit.")
                : await next.InvokeAsync(context).ConfigureAwait(false);

        context.Node = replica;
        var result = await next.InvokeAsync(context).ConfigureAwait(false);
        if (result.IsSuccess || !NodeDown(context, result.Error!)) return result;
        if (db.Config.VerifyReplicaRecovery) replica.InvalidateRecovery(time.GetUtcNow());
        if (preference != ReadPreference.PreferReplica) return result;

        context.Node = null;   // the replica is down: read from the primary instead
        return await next.InvokeAsync(context).ConfigureAwait(false);
    }

    /// <summary>Whether <paramref name="node"/> has replayed up to <paramref name="position"/>; a node that cannot say has not.</summary>
    private static async ValueTask<bool> ReachedAsync(Database db, DataNode node, string position, CancellationToken ct)
    {
        if (string.Equals(node.ReachedPosition, position, StringComparison.Ordinal)) return true;
        if (db.Provider.ReplicaProbe is not IReplicaPositionProbe probe) return false;
        var dialect = db.Provider.Dialect;
        var spec = new CommandSpec(probe.ReachedSql(dialect.ParameterName(0)), [CL.Data.Sql.SqlParameterValue.Of(position)]);
        var reached = await db.Executor.ExecuteAsync(node, spec, 0,
            static async (cmd, _, token) => await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is { } value and not DBNull
                && Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) != 0,
            null, null, ct).ConfigureAwait(false);
        if (reached.IsFailure || !reached.Value) return false;   // also a token that is no position at all
        node.ReachedPosition = position;
        return true;
    }

    private bool Sticky(Database db)
    {
        var window = db.Config.StickyAfterWriteMs;
        if (window <= 0) return false;
        var last = Interlocked.Read(ref state.LastWriteTicks);
        return last != 0 && time.GetUtcNow().UtcTicks - last < TimeSpan.TicksPerMillisecond * window;
    }

    /// <summary>Selects an eligible replica by configured weight, returning null when no ticket can be assigned.</summary>
    private static DataNode? Pick(Database db)
    {
        var replicas = db.Replicas;
        var total = 0;
        foreach (var node in replicas)
            if (Usable(db, node)) total += node.Endpoint.Weight;
        if (total == 0) return null;

        var ticket = Random.Shared.Next(total);
        foreach (var node in replicas)
        {
            if (!Usable(db, node)) continue;
            ticket -= node.Endpoint.Weight;
            if (ticket < 0) return node;
        }
        return null;
    }

    private static bool NodeDown(CommandContext context, CodeLogic.Core.Results.Error error) =>
        context.FailedOpening || error.Code is DataErrors.UnavailableCode or DataErrors.CircuitOpenCode;

    /// <summary>Checks the node's circuit, lag and recovery sample before assigning it a read.</summary>
    private static bool Usable(Database db, DataNode node) =>
        node.IsHealthy && NodeHealth.AllowsReplicaLag(node.LagMs, db.Config) && ReplicaRecovery.Eligible(db, node);
}
