# CodeLogic.Data

Read the [CodeLogic Data guide](../docs/libs/data/index.md) or start with the [runnable SQLite order walkthrough](../docs/libs/data/order-walkthrough.md).


One database framework for MySQL, PostgreSQL, SQL Server and SQLite. It's the CodeLogic 5 replacement for CL.MySQL2,
CL.MSSQL, CL.PostgreSQL and CL.SQLite: one core package plus one small package per database, with the same API and the
same behaviour everywhere.

| Package | Database | Driver |
|---|---|---|
| `CodeLogic.Data` | core (no driver) | — |
| `CodeLogic.Data.MySql` | MySQL / MariaDB | MySqlConnector 3.0.0 |
| `CodeLogic.Data.PostgreSql` | PostgreSQL | Npgsql 11.0.0 |
| `CodeLogic.Data.SqlServer` | SQL Server / Azure SQL | Microsoft.Data.SqlClient 8.0.0 |
| `CodeLogic.Data.Sqlite` | SQLite | Microsoft.Data.Sqlite |

```bash
dotnet add package CodeLogic.Data.PostgreSql   # brings CodeLogic.Data
```

```csharp
await using var db = Database.Create("main", PostgreSqlDataProvider.Instance, new DataConnectionConfig
{
    Provider = "postgresql", Host = "localhost", Database = "app", Username = "app", Password = "secret",
}).ValueOrThrow();

await db.Schema.SyncAsync<Product>();
await db.Repository<Product>().InsertAsync(new Product { Sku = "A-1", Price = 9.95m });
var cheap = await db.Query<Product>().WithCache().Where(p => p.Price < 20m).OrderBy(p => p.Price).ToListAsync();
```

**Features:**
- **Queries:** typed LINQ (strictly translated, never evaluated on the client), projections, joins over 2–8 tables, grouping with HAVING, cursor paging in both directions (signed when `cursorSigningKey` is set) and streaming, and compiled queries. First-row queries respect `Take(0)`. Each compiled query keeps plans for up to 256 tenant, terminal, filter and routing combinations per root database.
- **Writes:** repositories with upserts, counters and changed-column updates; set-based updates and deletes (a write without a filter needs `AllRows()`); transactions, savepoints, row locks, advisory locks (not on SQLite) and batches; raw SQL with an explicit or conservatively detected intent (`SqlIntent`).
- **Repeated raw SQL:** `SqlTextTemplate` renders fixed parameter placeholders once and binds fresh values for each execution. The MySQL provider can discover and register these templates at startup. [MySQL templates](../docs/libs/data/providers.md#mysql-sql-templates)
- **Schema:** table sync with safe levels and drift detection, migrations, seeding, admin, backup and retention; backups carry file hashes and can be signed and encrypted; partial and full-text indexes. Use `tx.Db.Backup.BackupAsync(...)` to export the transaction's view.
- **Caching:** query and entity caching with related-table invalidation, separate cache entries for primary and replica reads, warm queries, cross-node invalidation, and per-entry and warm-set limits.
- **Replicas and resilience:** read replicas with lag probes, sticky reads and failover; retries with a time budget and per-node circuit breakers; read-your-writes tokens; rotating passwords.
- **Entity behaviour:** auditing, optimistic concurrency, multi-tenancy, global filters and interceptors.
- **Telemetry:** OpenTelemetry spans and metrics, slow-query plans and N+1 detection.
- **Bulk copy:** native on every provider.
- **Types:** the C# types you use every day and many more (`BigInteger`, `Uri`, `IPAddress`, lists, your own classes as JSON), stored the same way on every database. [Supported C# types](../docs/libs/data/data-types.md)
- **Mapping:** a source generator built with Roslyn 5.12 writes the mapping at build time and supports Native AOT. Custom types such as typed IDs and value objects use value converters. [Entities](../docs/libs/data/index.md#value-converters)

### Handling interrupted writes

Writes retry only connection opens, with one exception: an upsert or `InsertIgnoreAsync` chosen as a deadlock victim runs again. That is safe because an upsert is one statement or runs in a transaction of its own, so a victim has written nothing. On MySQL, upserts insert first, so concurrent new keys do not deadlock; only an upsert into a table with a generated `int` identity still can. Inside your own transaction the upsert returns `data.deadlock` and `InTransactionAsync` runs the block again. A transaction callback may run again after a deadlock or lock timeout, also one reported by the commit, and successful rollback. Use `maxAttempts: 1` for operations with external effects or implicit commits. On `data.rollback_failed`, roll back the entire transaction and discard its tracking scopes. On `data.commit_unconfirmed`, reconcile the operation ID on the primary before considering another write. Disposal cannot undo a durable commit.

Migration checksums cover version and description only. Keep released migrations immutable. A failed MySQL migration or restore can leave durable changes. Inspect the schema and history before resuming.

**Measured:** within a few percent of raw ADO.NET and Dapper. Against CL.MySQL2 4.9 it uses 20–42% less memory, and cached reads take microseconds.

**Documentation:** [docs/libs/data](../docs/libs/data/index.md).
- [Changelog](CHANGELOG.md)

Multi-row writes respect both the provider parameter limit and its maximum INSERT row count. Entities with only a generated identity can be inserted normally, including in batches. Bulk copy of such rows uses the regular INSERT fallback without reading identities back.

**Important:** Schema sync applies `[MySqlColumn(Charset/Collation)]` and `[SqlServerColumn(Sparse)]`. Changes to existing column storage require Full schema sync.

**Important:** Connection reset defaults to `WhenDirty` on MySQL and PostgreSQL; `Always` is available for stricter isolation. MySQL and SQLite unique covering indexes retain the declared unique key. Existing same-name index definitions require an Additive or Full sync to replace.

For trusted troubleshooting, set `IncludeSensitiveErrorDetails = true` (JSON `includeSensitiveErrorDetails`). The default preserves structured diagnostics without raw driver text; enabling it may expose confidential values in error details.

Command interceptors that enforce access policies run on every read. Result caching requires cache-compatible interceptors and no application middleware. To include SQL text in diagnostics, enable `IncludeSensitiveQueryDiagnostics` for the connection. Plan capture also requires `CaptureExplainOnSlowQuery` and runs at most once concurrently per node.

Soft deletes advance a numeric concurrency token. A stale copy of the row will receive a concurrency error on update. Joined hierarchy writes inside an existing transaction use a savepoint so a failed detail write also undoes the parent write.

## Graphs, tracking and design tools

Use `db.AsQueryable<T>()` for composable server queries and `ToDataListAsync()` to materialize a result. Use `db.CreateUnitOfWork()` when several related writes need one transaction. Explicit relationship mappings support batched collection, reference and many-to-many reads.

See the [query guide](../docs/libs/data/queries.md), [design-time commands](../docs/libs/data/design-tools.md) and [native cluster configuration](../docs/libs/data/replicas.md).

## Query result caching

Use `WithCache(new CachePolicy { HashAlgorithm = CacheHashAlgorithm.Sha256 })` to select the final
digest for one query. XXH128 is the default. XXH3-64 verifies matching keys against their encoded
bytes. SHA-256 retains its full digest. Experimental MeowHash128 uses the default seed of MeowHash
0.5/calico and requires x64 AES-NI and SSSE3. Check `CacheHashAlgorithms.IsSupported(algorithm)`
before selecting it. An unavailable algorithm returns `data.cache_hash_unsupported`.

For a frequently repeated compiled query, set `KeyStrategy = CacheKeyStrategy.CompiledArguments`
on its policy. Each eligible plan keeps a process-local identity. A hit combines that identity
with the evaluated scalar arguments and skips creating SQL parameter objects. Collection arguments
and policies with custom tags use the command key. The cache still observes transaction bypass,
write invalidation, read routing, expiry and the selected instance-sharing behavior.
