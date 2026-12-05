using System.Globalization;
using CL.Data.Execution;
using CL.Data.Sql;

namespace CL.Data.Routing;

/// <summary>Native replication position on a particular writer and replication history.</summary>
public sealed record ReplicationCheckpoint(string Writer, string History, string Position);

/// <summary>Optional provider extension for verifying that a replica has applied a fixed position.</summary>
public interface IReplicaRecoveryProbe
{
    /// <summary>Returns one row with three textual values: writer identity, history identity and committed position.</summary>
    string WriterCheckpointSql { get; }
    /// <summary>Returns 1 only when the receiving server is a replica on the indicated history and has applied the position.
    /// Parameters p0, p1 and p2 carry writer, history and position respectively.</summary>
    string ReplicaAppliedSql { get; }
}

/// <summary>Most recent native catch-up check for a read replica.</summary>
public sealed record ReplicaRecoveryStatus(ReplicationCheckpoint? Target, bool Applied, DateTimeOffset CheckedAt, string? Reason);

/// <summary>Checks native replication progress before a returning replica can serve reads.</summary>
internal static class ReplicaRecovery
{
    /// <summary>Checks a fixed writer position on the replica and reconfirms the writer history before admitting it.</summary>
    internal static async ValueTask VerifyAsync(Database db, DataNode node, IReplicaRecoveryProbe probe, CancellationToken ct)
    {
        var prior = node.Recovery;
        var writer = await ReadWriterAsync(db, probe, ct).ConfigureAwait(false);
        var now = db.Options.Time.GetUtcNow();
        if (writer.IsFailure || writer.Value is not { } latest)
        {
            node.SetRecovery(prior, new(null, false, now, writer.Error?.Code ?? "writer_unverified"));
            return;
        }
        var target = prior is { Applied: false, Target: { } pending } && pending.Writer == latest.Writer && pending.History == latest.History
            ? pending : latest;
        var check = new CommandSpec(probe.ReplicaAppliedSql,
            [SqlParameterValue.Of(target.Writer), SqlParameterValue.Of(target.History), SqlParameterValue.Of(target.Position)]);
        var result = await db.Executor.ExecuteAsync(node, check, 0,
            static async (cmd, _, token) => Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) == 1,
            null, null, ct).ConfigureAwait(false);
        var applied = result.IsSuccess && result.Value;
        if (applied)
        {
            var current = await ReadWriterAsync(db, probe, ct).ConfigureAwait(false);
            if (current.IsFailure || current.Value is not { } confirmed || confirmed.Writer != target.Writer || confirmed.History != target.History)
            {
                node.SetRecovery(prior, new(null, false, now, "writer_changed_or_unavailable"));
                return;
            }
        }
        node.SetRecovery(prior, new(target, applied, now, applied ? null : result.Error?.Code ?? "awaiting_replay"));
    }

    /// <summary>Reads the writer identity, replication history and current position from the primary.</summary>
    private static async ValueTask<CodeLogic.Core.Results.Result<ReplicationCheckpoint?>> ReadWriterAsync(Database db, IReplicaRecoveryProbe probe, CancellationToken ct) =>
        await db.Executor.ExecuteAsync(db.Primary, new CommandSpec(probe.WriterCheckpointSql, []), 0,
            static async (command, _, token) =>
            {
                var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using var lifetime = reader.ConfigureAwait(false);
                if (!await reader.ReadAsync(token).ConfigureAwait(false) || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2)) return null;
                return new ReplicationCheckpoint(reader.GetString(0), reader.GetString(1), reader.GetString(2));
            }, null, null, ct).ConfigureAwait(false);

    /// <summary>Evaluates the checkpoint proof and its age under the connection's recovery policy.</summary>
    internal static bool Eligible(Database db, DataNode node) => !db.Config.VerifyReplicaRecovery ||
        node.Recovery is { Applied: true } status && db.Options.Time.GetUtcNow() - status.CheckedAt <=
            TimeSpan.FromSeconds(2L * Math.Max(1, db.Config.ReplicaProbeIntervalSeconds));
}
