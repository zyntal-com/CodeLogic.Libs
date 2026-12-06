# Features, databases and comparison

CL.Data is one data-access library for MySQL, PostgreSQL, SQL Server and SQLite. You write typed LINQ queries and
repository calls. CL.Data translates them to SQL for each database, binds every value as a parameter and returns a
`Result` instead of throwing. It sits between a micro-ORM such as Dapper and a full ORM such as EF Core. It runs about
as fast as hand-written ADO.NET, and it adds the parts an application otherwise builds itself: schema sync, migrations,
caching, read replicas, retries and telemetry.

```csharp
var cheap = await db.Query<Product>()
    .Where(p => p.Price < maxPrice && p.Status == ProductStatus.Active)   // translated to SQL; maxPrice is a parameter
    .OrderBy(p => p.Price)
    .Take(20)
    .WithCache(TimeSpan.FromMinutes(1))
    .ToListAsync();                                                         // Result<List<Product>>
```

New to CL.Data? Start with the [quick tour](index.md#quick-tour), then follow the [learning path](#learning-path).

## Supported databases

| Database | Package | Driver | Tested in CI | Notes |
|---|---|---|---|---|
| **MySQL** | `CodeLogic.Data.MySql` | MySqlConnector | MySQL 8.4 | MariaDB uses the same provider (MySqlConnector). CI does not test MariaDB. |
| **PostgreSQL** | `CodeLogic.Data.PostgreSql` | Npgsql | PostgreSQL 18 | Arrays, ranges, `COPY` bulk copy, auto-prepared statements |
| **SQL Server** | `CodeLogic.Data.SqlServer` | Microsoft.Data.SqlClient | SQL Server 2019 | Azure SQL uses the same provider; `SqlBulkCopy`, `rowversion` |
| **SQLite** | `CodeLogic.Data.Sqlite` | Microsoft.Data.Sqlite | always (no server) | Files and `:memory:`; good for tests, tools and local apps |

Every provider passes the same conformance suite (`tests/Data.Conformance`), so a query returns the same rows on each
database. The [Providers](providers.md) page lists what still differs: upsert strategy, bulk path, parameter limits and
provider options.

**Requirements:** .NET 11 and C# 15, CodeLogic 5. CL.Data works with or without the CodeLogic runtime
(`Database.Create(...)` needs no host). Native AOT and trimming work, because a source generator writes the mapping at build time.

## Features

| Area | What you get | Learn it |
|---|---|---|
| **Entities** | `[Table]`/`[Column]` attributes, composite keys, indexes, foreign keys, enums, nullable columns, value converters, provider-specific column hints; mapping generated at build time; build-time analyzers for mistakes | [Entities & tables](learn-entities.md) |
| **Queries** | Typed LINQ: `Where`, `OrderBy`, `Skip`/`Take`, `First`, `Any`, `Count`, `Sum`/`Min`/`Max`/`Average`, projections, `Distinct`, string and list filters, null semantics that follow SQL | [Simple queries](learn-queries.md) |
| **Writes** | Insert (generated keys filled in), multi-row inserts, update (all, listed or changed columns only), soft and hard delete, set-based `UPDATE`/`DELETE`, upserts, insert-ignore, atomic counters, job-queue claims with `SKIP LOCKED` | [Insert, update & delete](learn-writes.md) |
| **Transactions** | `InTransactionAsync` (retries the block on a deadlock), explicit transactions, savepoints, row locks (`ForUpdate`/`ForShare`, `NoWait`, `SkipLocked`), named advisory locks | [Transactions & errors](learn-transactions.md) |
| **Errors** | Every expected failure is a `Result` with a stable `data.*` code and an error kind (`ConflictError`, `TimeoutError`, ...); exceptions only for bugs | [Transactions & errors](learn-transactions.md#handle-errors) |
| **Joins & grouping** | Inner and left joins of up to five tables, `GroupBy` with `Having`, composite group keys, `IN`/`EXISTS` sub-queries, `CASE`, date, string, math, JSON and full-text functions | [Joins, grouping & functions](learn-joins.md) |
| **Large results** | Offset paging with optional totals, keyset (cursor) paging, streaming with `IAsyncEnumerable`, several queries in one round trip | [Paging, batches & compiled queries](learn-paging.md) |
| **Speed** | Plan cache, compiled queries, source-generated readers, multi-row batches, native bulk copy (`COPY`, `SqlBulkCopy`, `MySqlBulkCopy`) | [Performance](performance.md) |
| **Caching** | Result cache with TTL, sliding expiry, tags and background refresh; entity cache; dropped on write, with cross-node invalidation | [Caching](caching.md) |
| **Built-in behaviour** | Audit columns (`[CreatedAt]`, `[UpdatedBy]`, ...), optimistic concurrency, soft delete, multi-tenancy, global filters, interceptors | [Auditing, tenancy & filters](learn-behaviours.md) |
| **Raw SQL** | Interpolated SQL with automatic parameters, typed raw queries, intent-aware routing, the driver connection when you need it | [Raw SQL & bulk copy](learn-raw-sql.md) |
| **Schema** | Table sync from entities (`Developer`, `Production`, `Migration` modes), DDL scripts, versioned migrations, seeding, backup, retention | [Schema & migrations](schema-migrations.md) |
| **Design-time tools** | Scaffold entities from a database, generate migrations from model snapshots (`dotnet cl-data`) | [Design-time tools](design-tools.md) |
| **Object graphs (opt-in)** | Explicit `Include`/`ThenInclude`, many-to-many, units of work that save a graph in one transaction and propagate generated keys | [Related rows & graphs](graph-persistence.md) |
| **Mapping (opt-in)** | Fluent mappings, flattened value objects, discriminators, joined and concrete-table inheritance | [Mappings & inheritance](mapping-models.md) |
| **IQueryable (opt-in)** | `db.AsQueryable<T>()` for code that expects standard LINQ operators and set operations | [IQueryable / LINQ](standard-linq.md) |
| **Replicas & resilience** | Read routing (`Primary`, `PreferReplica`, `ReplicaOnly`), lag probes, reads-your-writes, retries, circuit breakers, failover hosts | [Replicas & resilience](replicas.md) |
| **High availability** | Verified synchronous writers and replica recovery gates for InnoDB Cluster, Patroni and Availability Groups | [Failover & replica recovery](cluster-recovery.md) |
| **Observability** | OpenTelemetry spans and metrics, slow-query plans, N+1 detection, events, health checks | [Telemetry](telemetry.md) |

## Comparison with other .NET data libraries

This is an overview of built-in features, not a ranking. All three libraries are good choices for different jobs.
"Add-on" means the feature needs a third-party package or your own code.

| | CL.Data | EF Core | Dapper |
|---|---|---|---|
| **Style** | Typed query builder and repositories, explicit graphs | Full ORM with a `DbContext` and change tracking | Extension methods over your SQL |
| **Query language** | LINQ lambdas translated to SQL; raw SQL | LINQ (`IQueryable`); raw SQL | SQL strings |
| **Parameters** | Always: captured values and interpolated raw SQL | LINQ values; `FromSql` interpolation | Anonymous objects |
| **Untranslatable expression** | `data.translation_failed`, never client-side | Throws (client evaluation only in the final projection) | n/a |
| **Expected failures** | `Result` / `Result<T>` with stable error codes | Exceptions | Driver exceptions |
| **Change tracking** | Explicit unit of work (opt-in) | Automatic | None |
| **Related data** | Explicit `Include` with relationship objects | Navigations, `Include`, lazy loading | Multi-mapping by hand |
| **Schema from code** | Sync (additive or full) and versioned migrations | Generated code-first migrations | Add-on |
| **Upsert / insert-ignore** | Built in, every provider | Add-on | Your SQL |
| **Set-based update/delete** | Built in | `ExecuteUpdate`/`ExecuteDelete` | Your SQL |
| **Bulk copy** | Built in, native path per provider | Add-on | Add-on |
| **Keyset (cursor) paging** | Built in | Add-on | Your SQL |
| **Result cache** | Built in, invalidated on write | Add-on | Add-on |
| **Read replicas** | Built in: routing, lag probes, reads-your-writes | Add-on (separate contexts) | Your code |
| **Retries / circuit breaker** | Built in | Execution strategies (retries) | Add-on |
| **Audit, soft delete, tenancy** | Attributes | Interceptors and global query filters | Your SQL |
| **Advisory locks** | Built in | Your SQL | Your SQL |
| **Telemetry** | OpenTelemetry spans and metrics, slow-query plans, N+1 detection | Logging, diagnostics, metrics | Add-on |
| **Native AOT** | Supported (source-generated mapping) | Partial (precompiled queries, experimental) | With Dapper.AOT |
| **Databases** | MySQL, PostgreSQL, SQL Server, SQLite | Many providers | Any ADO.NET provider |
| **Speed** | Close to raw ADO.NET ([numbers](performance.md#numbers)) | More overhead per call (tracking, materialization) | Close to raw ADO.NET |

**When to pick which:**
- **CL.Data:** you want typed queries on one or more of the four databases, near-ADO.NET speed and errors as values. It suits
  you best when you also need the operational parts (replicas, caching, retries, telemetry, schema sync).
- **EF Core:** you want a rich domain model with automatic change tracking, lazy loading, or a database provider CL.Data lacks.
- **Dapper:** you want to write all the SQL yourself, with the thinnest possible layer.

## Limitations

What CL.Data does not do, or does differently, so you can plan around it:

| Area | Limitation | What to do instead |
|---|---|---|
| **Databases** | Four providers: MySQL, PostgreSQL, SQL Server and SQLite (MariaDB and Azure SQL use the MySQL and SQL Server providers). | Implement `DataProvider` for another database, or use raw ADO.NET for it. |
| **Platform** | Needs .NET 11, C# 15 and CodeLogic 5. | Stay on the 4.x database libraries on .NET 10. |
| **Translation** | No client-side evaluation. A method CL.Data cannot translate fails with `data.translation_failed` (and a CLD101–CLD103 build warning). | Use `SqlFn`, compute the value before the query, or write raw SQL. |
| **Paging** | `Take`/`Skip` before `Join`, `GroupBy` or an aggregate returns `data.validation`. | Page the final query, or use a sub-query (`WhereIn`). |
| **Joins** | Up to five tables per query. A left-joined entity can't be compared with `null`. | Test its key instead: `(long?)o.Id == null`, or use `WhereNotExists`. |
| **Related data** | No lazy loading, and no automatic change tracking. Navigations are loaded with explicit relationships. | Use `Include` with relationship objects and a unit of work ([guide](graph-persistence.md)). |
| **IQueryable adapter** | `Join` must be the last operator; a navigation `Any` must be the whole `Where`; aggregate terminals are not supported. | Use `db.Query<T>()` for those shapes ([guide](standard-linq.md)). |
| **Bulk copy** | Doesn't read back generated keys or run entity save hooks. MySQL's native path needs `mySql.allowLoadLocalInfile` and the server's `local_infile`; otherwise CL.Data falls back to batched inserts. | Use `InsertManyAsync` when you need the keys. |
| **Generated migrations** | Table renames or drops, and changes to keys, identity, defaults, comments or collations, fail with `data.unsupported`. | Write those migrations by hand ([guide](design-tools.md)). |
| **Provider-only functions** | `SqlFn.Array` and `SqlFn.Range` are PostgreSQL only; full-text search needs the provider's full-text index. | Check [Providers](providers.md) before using them. |
| **SQLite** | No advisory locks (`data.unsupported`), replicas or high-availability modes; one writer at a time. | Run schema sync and migrations from one process. |
| **Raw SQL** | `INSERT ... RETURNING` doesn't exist on MySQL (SQL Server uses `OUTPUT`). Raw SQL is not portable by itself. | Prefer the query builder for SQL that must run on every database. |

## Learning path

Each page builds on the one before. Every example comes from `samples/Data.Tutorial`, which CI runs against SQLite, so
the code on these pages compiles and returns what the comments say.

1. **Getting started:** [Overview and quick tour](index.md), then [your first application](order-walkthrough.md).
2. **Basics:** [Entities & tables](learn-entities.md) → [Simple queries](learn-queries.md) →
   [Insert, update & delete](learn-writes.md) → [Transactions & errors](learn-transactions.md).
3. **Intermediate:** [Joins, grouping & functions](learn-joins.md) → [Paging, batches & compiled queries](learn-paging.md) →
   [Auditing, tenancy & filters](learn-behaviours.md) → [Raw SQL & bulk copy](learn-raw-sql.md).
4. **Advanced:** [Caching](caching.md), [Schema & migrations](schema-migrations.md), [Design-time tools](design-tools.md),
   [Related rows & graphs](graph-persistence.md), [Mappings & inheritance](mapping-models.md), [IQueryable / LINQ](standard-linq.md).
5. **Operations:** [Providers](providers.md), [Replicas & resilience](replicas.md),
   [Failover & replica recovery](cluster-recovery.md), [Telemetry](telemetry.md), [Performance](performance.md).
6. **Reference:** [Queries & writes](queries.md) lists every query and write API on one page.
