# Fail over a writer and recover a replica

CL.Data routes connections. The database engines replicate committed changes, including changes made by independent clients. The cluster manager elects and fences writers. Configure native replication, log retention and fencing before enabling strict routing.

## Configure the primary and its candidates

This PostgreSQL example assumes three externally fenced Patroni members serving the same database. Supply connection strings through host configuration and obtain the expected cluster identity from a trusted administration connection. Each candidate needs permission to read the provider's replication metadata.

```csharp
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.PostgreSql;
using CL.Data.Routing;
using CodeLogic.Core.Results;

var config = new DataConnectionConfig
{
    Provider = "postgresql", Database = "orders", ConnectionString = firstMember,
    WriterConnectionStrings = [secondMember, thirdMember],
    ExpectedClusterId = expectedSystemIdentifier, RequireSynchronousWriter = true,
    Replicas = [
        new ReplicaConfig { Name = "node1", ConnectionString = firstMember },
        new ReplicaConfig { Name = "node2", ConnectionString = secondMember },
        new ReplicaConfig { Name = "node3", ConnectionString = thirdMember }
    ],
    VerifyReplicaRecovery = true, ReplicaProbeIntervalSeconds = 10,
    ReadPreference = ReadPreference.PreferReplica
};
await using var db = Database.Create("orders", PostgreSqlDataProvider.Instance, config).ValueOrThrow();
```

The primary connection string and additional candidates form the writer pool. CL.Data verifies authority on the leased session before returning it. Listing all members as reader candidates lets a former writer later qualify as a replica. The current writer cannot pass the secondary checkpoint test. Writer verification and replica verification are separate switches. Use `RequireKnownReplicaLag` when even a verified replica must also report a measurable lag. Test that the native topology actually supplies that metric.

| Provider | Writer authority and durability | Replica checkpoint |
| --- | --- | --- |
| MySQL | Expected group UUID, writable ONLINE single primary, another ONLINE member, session consistency `BEFORE_AND_AFTER`, durable InnoDB and binlog commits | Required GTID set executed on a read-only replica of the expected source or group |
| PostgreSQL | Expected system identifier, writable primary, fsync, synchronous commit and a streaming synchronous or quorum peer; cluster manager provides fencing | Matching system identifier and WAL timeline, streaming receiver and replay LSN at or past the target |
| SQL Server | Expected AG group database ID, cluster-managed writable primary, synchronous durability and a required synchronized secondary | Expected primary replica and group database, active data movement and sufficient redo LSN |
| SQLite | Local or embedded database file | Native cluster probes are unavailable |

### Find the expected cluster identity

Run the matching query against the known cluster during provisioning and persist the value in your application configuration. Discovering the expected value from whichever candidate answers at application startup would also accept a misconfigured candidate.

```sql
-- MySQL, on the InnoDB Cluster
SELECT @@group_replication_group_name;

-- PostgreSQL, on the provisioned server
SELECT system_identifier::text FROM pg_control_system();

-- SQL Server, connected to the application database that belongs to the AG
SELECT CONVERT(varchar(36), group_database_id)
FROM sys.dm_hadr_database_replica_states
WHERE database_id = DB_ID() AND is_local = 1;
```

In SQL Server the expected ID belongs to the availability-group **database**. In PostgreSQL the system identifier is shared across the physical cluster and the recovery check also verifies the WAL timeline. In MySQL the strict writer setting expects the Group Replication group UUID. A standalone asynchronous MySQL primary/replica pair can use GTID catch-up verification separately from strict writer selection.

## Follow one outage

1. **Follower goes offline.** An unsuccessful probe invalidates its proof. A successful old sample also expires after twice the configured probe interval. With `PreferReplica`, eligible reads can fall back to the primary. With `ReplicaOnly`, a read fails if no replica qualifies.
2. **Writes continue on the writer.** Native replication retains the log needed by the missing follower, subject to the cluster's retention settings.
3. **Follower reconnects.** The probe captures a committed position on the writer, tests whether the follower has replayed it and rechecks the writer's identity and history. Keeping a pending target fixed gives a busy replica a point it can reach.
4. **Follower re-enters routing.** Its checkpoint must pass along with the circuit and lag policy. A successful check proves replay through that captured position. Use a primary read when the application must immediately observe its latest write.
5. **Writer fails.** Following a native election, new verified connections can use the successor. A transaction already using the failed connection has to finish or return an error on that connection. If the commit reply was lost, reconcile the operation on the verified writer using a durable application ID before issuing another write.

The result cache is bypassed with verified writer or recovery routing enabled. Allow for the underlying reads and the per-connection writer checks when sizing the deployment.

## Inspect the evidence

Hosted databases can use scheduled probes. For a standalone handle, run `ProbeReplicasAsync` periodically. This example samples once. The count returned by the probe measures responding probes; inspect the per-node proof for replay status.

```csharp
await db.ProbeReplicasAsync(ct);
foreach (var node in db.Replicas)
{
    var status = node.Recovery;
    Console.WriteLine($"{node.Name} lagMs={node.LagMs} checked={status?.CheckedAt:O} " +
        $"applied={status?.Applied} target={status?.Target?.Position} reason={status?.Reason}");
}
```

| Observation | What to check |
| --- | --- |
| No recovery sample yet | Check that recovery verification is enabled and probes run on this database handle |
| `awaiting_replay` | Follow the receiver and apply progress against the fixed target; check that the endpoint is a secondary of this writer |
| `writer_changed_or_unavailable` | Wait for native election to settle and verify the configured writer candidates and cluster identity |
| `source_history_missing` | The MySQL receiver reported purged required GTIDs. Rebuild the follower from a valid native clone or backup and let it pass the checkpoint gate again |
| Reachable server, failed strict writer open | Check actual session role, expected cluster ID, permissions and synchronous peer availability |
| Recently applied proof but reads still avoid the node | Inspect the sample age, circuit, lag threshold and the request's read preference |

When log history is gone, reprovision the affected member with the database manager's clone, base backup or AG seeding procedure. Keep recovery verification enabled while it rebuilds. The driver never copies arbitrary application rows to reconstruct a lost replication history.

## What the repository tests

The Docker fixtures exercise MySQL primary loss, native election, returning-member replay and clone recovery. PostgreSQL tests exercise a Patroni election, standby partition, reinitialization and quorum loss. SQL Server tests suspend AG data movement, write independently, resume redo and verify that the secondary becomes eligible only after catching up. The SQL Server fixture is a two-node read-scale AG. Automatic election and fencing with Pacemaker or WSFC still require deployment qualification.

For read preferences, sticky reads and circuit breaker behavior, see [replicas and resilience](replicas.md).

## API reference

[DataConnectionConfig](xref:CL.Data.Configuration.DataConnectionConfig) | [ReplicaRecoveryStatus](xref:CL.Data.Routing.ReplicaRecoveryStatus) | [NodeHealth](xref:CL.Data.Routing.NodeHealth)
