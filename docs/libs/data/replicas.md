# Replicas & resilience

For worked examples, see [writer failover and replica recovery](cluster-recovery.md).


Every command passes through one pipeline:

```
interceptors → your middleware → routing (primary or replica) → resilience (retries, circuit breaker) → driver
```

Routing is added only when a connection has replicas. Telemetry wraps the whole pipeline when a listener is attached.

## Read replicas

```json
{
  "provider": "postgresql", "host": "pg-primary", "database": "app", "username": "app", "password": "secret",
  "replicas": [
    { "name": "r1", "host": "pg-replica-1", "weight": 3 },
    { "name": "r2", "host": "pg-replica-2" }
  ],
  "readPreference": "PreferReplica",
  "stickyAfterWriteMs": 2000,
  "maxReplicaLagMs": 5000,
  "replicaProbeIntervalSeconds": 10
}
```

A replica takes the primary's credentials and port unless it sets its own. When the primary is configured with a
`connectionString`, a replica that sets only a `host` starts from that connection string (database, credentials, TLS and
driver settings) with its own host, port and credentials on top. A replica with a `connectionString` of its own uses that
string and nothing of the primary's host, port or credentials. On SQL Server, replicas are reached with
`ApplicationIntent=ReadOnly`, typically through an availability group listener.

**Routing rules:**
- **Writes, transactions and locking reads** always run on the primary.
- **CL.Data's own bookkeeping** always reads the primary: schema sync state, migration and seed history, the database cache bus and schema introspection.
- **Raw SQL** follows its `SqlIntent` (see [Raw SQL](queries.md#raw-sql)): a statement that is not a plain read runs on the primary.
- **Reads follow a preference:** `Primary`, `PreferReplica` or `ReplicaOnly`. Set it per connection (`readPreference`), per view (`db.ReadFrom(ReadPreference.Primary)`) or per query (`.ReadFrom(...)`).
- **Reads-your-writes:** under `PreferReplica`, for `stickyAfterWriteMs` after a write through a database, its reads stay on the primary (`ReplicaOnly` ignores the window). The window starts when the write becomes visible: at the statement outside a transaction, at the commit inside one, after a bulk copy, and after `WithConnectionAsync` on the primary.
- **Choosing a replica:** a replica is picked at random by weight, among those whose circuit isn't open and whose last probed lag is within `maxReplicaLagMs`.
- **No usable replica:** `PreferReplica` reads from the primary, and `ReplicaOnly` fails with `data.no_healthy_node`.
- **Replica down mid-read:** a `PreferReplica` read whose replica turns out to be down (unreachable, or circuit open) runs again on the primary.

```csharp
var fresh = await db.Query<Order>().ReadFrom(ReadPreference.Primary).Where(o => o.Id == id).FirstOrDefaultAsync();
var reporting = db.ReadFrom(ReadPreference.ReplicaOnly);        // a cheap view sharing the pools
var stats = await reporting.Query<Order>().GroupBy(o => o.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
```

### Reading your own write from a replica

`stickyAfterWriteMs` keeps reads on the primary for a while after a write, on the instance that wrote. When the next
request may land on another instance, carry the position instead:

```csharp
await db.Repository<Order>().InsertAsync(order);
var token = (await db.GetWriteTokenAsync()).ValueOrThrow();   // token.Position: plain text, safe to send to the client

// later, anywhere:
var orders = await db.ReadAfter(token).Query<Order>().Where(o => o.CustomerId == id).ToListAsync();
```

A replica serves the read only once it has replayed up to the token; until then the read goes to the primary
(`PreferReplica`) or fails with `data.no_healthy_node` (`ReplicaOnly`). The token is a PostgreSQL WAL position or a
MySQL GTID set (GTID mode must be on); SQL Server and SQLite return `data.unsupported`. A token that was tampered with
is never reached, so it is treated as above. Reads of a `ReadAfter` view are never served from the result or entity cache.

## Lag probes

Each server provider measures lag on its replicas, and `DataLibrary` runs the probes every `replicaProbeIntervalSeconds`.
Without the runtime, call `db.StartReplicaProbes(scheduler)`, or call `db.ProbeReplicasAsync()` yourself.

**How lag is reported:**
- `DataNode.LagMs` is 0 when the replica is caught up, the lag otherwise, and `ReplicaProbe.Broken` when replication is stopped. Such a replica is always skipped, also with `maxReplicaLagMs: 0` (no lag limit).
- It's `null` when unknown: not a replica, or a missing probe privilege. An unknown lag counts as usable.
- A probe that can't reach its replica counts as a failure for the replica's circuit breaker. A successful probe closes the circuit again, so a recovered replica returns to rotation.

## Primary failover

Failover of the primary is left to the drivers, configured through CL.Data:

| Provider | Setting | Driver feature |
|---|---|---|
| MySQL | `failoverHosts: ["db1b", ...]` | MySqlConnector failover load balancing |
| PostgreSQL | `failoverHosts: ["pg2", ...]` | Npgsql multi-host, `TargetSessionAttributes=primary` |
| SQL Server | `sqlServer.multiSubnetFailover`, `sqlServer.failoverPartner` | availability group listeners, database mirroring |

## Retries

`retryCount` (default 3) and `retryBaseDelayMs` (default 50) control retries with exponential backoff and jitter.

**What is retried:**
- **Reads** retry every transient failure.
- **Writes** retry only connection opens, plus a deadlocked upsert that is safe to send again (one atomic statement or a single row). A deadlock or lock timeout in a later statement can leave earlier statements committed. Mark side-effecting functions with `SqlIntent.Write` or `SqlIntent.SideEffect`.
- **Never retried:** a transient failure after a write was sent, and a failed commit, because the outcome is unknown.
- Individual commands inside a transaction never retry. Only use whole-block retries for replayable work confined to the transaction. See [transaction recovery](learn-transactions.md).

After the last attempt you get the original error (`data.deadlock`, `data.unavailable`, ...), not a wrapper.

`retryBudgetMs` (default 0 = off) limits the time spent on attempts and waits: no further attempt starts once it is used up. An attempt that is already running is not cut short (that is what the command timeout is for). A full connection pool is
`data.pool_exhausted`: the wait for a free connection already took the whole connect timeout, so it is not retried, and
it does not count against the circuit breaker (the database may be fine). Raise `maxPoolSize` or look for work that
holds connections.

## Circuit breakers

Each node has its own breaker (`DataNode.Breaker`), configured by `circuitBreakerThreshold` (default 5) and `circuitBreakSeconds` (default 30).

**How it behaves:**
- **What counts:** only node failures, meaning the node is unreachable or the connection was lost. Deadlocks, slow queries and constraint errors never open a circuit.
- **While open:** commands to that node fail fast with `data.circuit_open`, and replicas are skipped.
- **Recovery:** after the break, one trial call (or a probe) closes the circuit again when it succeeds.
- **Events:** every transition publishes `CircuitStateChangedEvent`, and openings increment `cl.data.circuit.opened`.

## Health

```csharp
foreach (var node in await db.CheckHealthAsync())
    Console.WriteLine($"{node.Node}: reachable={node.Reachable} circuit={node.Circuit} lag={node.LagMs} ({node.Latency.TotalMilliseconds:F1} ms)");
```

**Library health:**
- `DataLibrary.HealthCheckAsync` is **Unhealthy** when a primary can't be reached.
- It's **Degraded** when a replica is down or lagging, or a connection failed to start.
- It publishes `NodeHealthChangedEvent` whenever a node's state changes.

## Testing against real replicas

`tests/replicas/docker-compose.yml` starts a MySQL 8.4 GTID pair and a PostgreSQL 18 streaming pair. The live suite runs with `CL_DATA_REPLICAS=1`.

## Catch-up after an outage

Set `VerifyReplicaRecovery = true` to gate replica reads on a native replication checkpoint. Run periodic probes through the host scheduler, or call `await db.ProbeReplicasAsync()` on a standalone database. Each replica must demonstrate replay of a fixed position from the current writer and history. The target stays fixed while that replica catches up. A failed check or an expired sample removes it from eligible reads. Inspect `DataNode.Recovery` for the target, last check, result and reason. Set `RequireKnownReplicaLag = true` when lag must also be measurable. A verified checkpoint represents a point in time. Use primary reads for read-after-write consistency.

Configure replication and retain enough native logs to cover expected outages, including writes from other applications. MySQL compares executed GTID sets, PostgreSQL compares WAL replay on the selected timeline and SQL Server compares AG redo against the captured commit LSN. A MySQL receiver reporting that its required GTIDs were purged exposes `source_history_missing` in the recovery reason. If required history is gone, reprovision the affected replica using the cluster manager's clone, base backup or AG seeding procedure. Keep its read gate enabled through recovery.

## Verified writer selection

Set `RequireSynchronousWriter = true`, `ExpectedClusterId` and `WriterConnectionStrings` alongside the primary connection string. `Database` must be set even when you use connection strings, and `WriterConnectionStrings` without `RequireSynchronousWriter` fails with `data.validation`. Every candidate must connect to the same database with permission to query replication status. Before handing out a connection CL.Data verifies the actual session's server role, cluster identity and synchronous durability settings. If no candidate qualifies, opening a writer fails. Transactions stay on their original connection. PostgreSQL verified sessions must allow server warnings. If PostgreSQL reports that a transaction committed locally while its synchronous replication wait was cancelled, CL.Data returns `data.commit_unconfirmed` (kind Conflict): the write may or may not survive a failover, so it is never retried. Use a durable application operation ID to reconcile an interrupted commit. When no candidate can be opened, the error is the driver's own (for example `data.access_denied`); when candidates connected but none qualified, `data.unavailable` lists each candidate's outcome in `Details`. The result cache is bypassed under verified writer or recovery routing.

| Provider | Required cluster configuration | ExpectedClusterId |
| --- | --- | --- |
| MySQL | Single-primary InnoDB Cluster, ONLINE quorum, BEFORE_AND_AFTER consistency and durable binlog/InnoDB commits | Group Replication group UUID |
| PostgreSQL | Externally fenced single writer, synchronous replication, fsync, synchronous commit and a synchronous standby | System identifier |
| SQL Server | Cluster-managed synchronous Availability Group with a required synchronized secondary and delayed durability disabled | AG group database ID |

The cluster manager owns election, fencing and member reinitialization. Test the fencing configuration under partition before deployment. The repository has three-member MySQL and Patroni failover fixtures. The two-node SQL Server fixture verifies native redo after suspension and rejection of a read-scale AG as a strict writer. Automatic SQL Server writer failover still needs deployment testing with a fenced cluster manager. See [Microsoft's read-scale and HA configuration guidance](https://learn.microsoft.com/en-us/sql/linux/business-continuity/availability-groups/configure-read-scale).
