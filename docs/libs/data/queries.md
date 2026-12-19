# Queries & writes

For worked examples, see [fluent mapping](mapping-models.md), [graph persistence](graph-persistence.md) and [standard LINQ](standard-linq.md).


Unless noted, every example runs unchanged on MySQL, PostgreSQL, SQL Server and SQLite. All calls are async, take a
`CancellationToken`, and return `Result`/`Result<T>`.

## Repositories

`db.Repository<T>()` handles key lookups and entity writes. Auditing, concurrency tokens, tenant stamping, soft delete
and cache invalidation are applied on every write path.

```csharp
var repo = db.Repository<Product>();

var p = (await repo.InsertAsync(new Product { Sku = "A-1", Price = 10m })).ValueOrThrow();   // Id filled in
await repo.InsertManyAsync(batch);                    // multi-row batches; bulk copy from BulkThreshold rows when nothing is read back
var one = (await repo.GetByIdAsync(p.Id)).ValueOrThrow();
var key = await repo.GetByKeyAsync(EntityKey.Of(orderId, lineNo));   // composite keys

p.Price = 12m;
await repo.UpdateAsync(p);                            // data.concurrency when someone else changed it ([ConcurrencyToken])
await repo.DeleteAsync(p);                            // soft delete when the entity has [SoftDelete]
await repo.HardDeleteAsync(p);

var page = (await repo.GetPagedAsync(page: 1, pageSize: 20)).ValueOrThrow();
var found = await repo.FindAsync(x => x.Sku.StartsWith("A-"));
```

**Upserts and counters:**

```csharp
await repo.UpsertAsync(product);                                  // insert or update by key (or UpsertOptions.ConflictProperties)
await repo.UpsertManyAsync(products);
await repo.UpsertWithIncrementsAsync(stat, [s => s.Hits]);        // insert, or add to the counters
var outcome = await repo.InsertIgnoreAsync(product);              // InsertOutcome.Inserted / Duplicate
await repo.IncrementAsync(p.Id, x => x.Stock, by: 5);             // atomic, no read
await repo.AdjustAsync(p.Id, x => x.Stock, -2);
```

**Changed-column updates:** only the columns that differ are written, and nothing is sent when nothing changed.

```csharp
var before = repo.Snapshot(p).ValueOrThrow();
p.Price = 15m;
await repo.UpdateAsync(p, before);                    // UPDATE ... SET Price = @p0 ... only
await repo.UpdateAsync(p, x => x.Stock = 0);          // change and save in one call
```

## Querying

```csharp
var q = db.Query<Product>()
    .Where(p => p.Price > min && skus.Contains(p.Sku))     // captured values become parameters
    .OrderBy(p => p.Status).ThenByDescending(p => p.Price)
    .Skip(20).Take(20);

var list = await q.ToListAsync();
var first = await q.FirstOrDefaultAsync();
var count = await q.CountAsync();
var any = await q.AnyAsync(p => p.Stock == 0);
var max = await db.Query<Product>().Where(p => p.Price > min).MaxAsync(p => p.Price);   // null over no rows; SumAsync returns 0
```

**Translation:**
- **Same results as .NET:** integer division discards the fraction and `x.Stock / 2.0` keeps it, `(int)x.Price` truncates, `Math.Round` rounds midpoints to even (`MidpointRounding.AwayFromZero` and `SqlFn.Round` use SQL `ROUND`), and date parts are UTC whatever the session time zone.
- **NULL follows SQL:** `x.A != x.B`, `!list.Contains(x.A)` and `WhereNotIn` skip rows where the column is NULL, and two NULL columns are not equal. Add `|| x.A == null` where you want those rows.
- **Paging belongs to the final query:** `Take`/`Skip` before `Join`, `GroupBy`, `SumAsync`, `MinAsync`, `MaxAsync` or `AverageAsync` return `data.validation` (they cannot limit rows before a join or aggregate). `CountAsync` ignores them.
- **Supported:** comparisons, arithmetic, `Contains` (strings and collections, including C# 14 span calls), `StartsWith`/`EndsWith`, the string and bitwise operations above, null checks, `Math`, CASE expressions and the `SqlFn` functions (JSON, full-text and more).
- **Unsupported calls fail:** anything else is a build warning (CLD101–CLD103) and returns `data.translation_failed`. CL.Data never evaluates part of a query on the client.

**Other filters:** `WhereIn`/`WhereNotIn` (sub-queries; for a list use `list.Contains(p.Column)`), `WhereExists`/`WhereNotExists`, `Exclude(p => p.Body)` (skip large columns), `IncludeDeleted()` and `IgnoreFilters()`.

`SingleAsync` expects exactly one row (`data.not_found` for none, `data.validation` for several); `SingleOrDefaultAsync`
allows none.

**Long lists.** `ids.Contains(x.Id)` sends one parameter per value. A list too long for that (more than 1,000 values
on SQL Server, 16,383 on SQLite, 32,767 on MySQL and PostgreSQL) travels as one parameter instead: an array on
PostgreSQL, a JSON document on the others. That covers whole numbers and strings (MySQL: whole numbers only) and, on
PostgreSQL and SQL Server, GUIDs. Lists of other types still fail with `data.parameter_limit` past the provider's limit.

**Bit masks and more string methods.** `(x.Flags & 4) != 0`, `x.Permissions.HasFlag(Permission.Write)`, `x.Bits | 1`,
`x.Name.TrimStart()`, `TrimEnd()` and `x.Name.IndexOf("-")` run in the database.

## Projections, joins, grouping

```csharp
var rows = await db.Query<Product>()
    .Select(p => new { p.Sku, Gross = p.Price * 1.25m })
    .ToListAsync();

var lines = await db.Query<Order>()
    .Join<Customer>((o, c) => o.CustomerId == c.Id)               // LeftJoin, and up to 5 tables
    .Select((o, c) => new { o.Id, c.Name, o.Total })
    .ToListAsync();

var byStatus = await db.Query<Product>()
    .GroupBy(p => p.Status)
    .Having(g => g.Count() > 10)
    .Select(g => new { g.Key, Count = g.Count(), Avg = g.Average(p => p.Price) })
    .ToListAsync();
```

## Paging and streaming

```csharp
var page = (await q.ToPagedListAsync(page: 2, pageSize: 50)).ValueOrThrow();        // no COUNT unless withTotal: true
var withTotal = await q.ToPagedListAsync(2, 50, withTotal: true);                     // TotalCount, TotalPages

var cursor = (await q.OrderBy(p => p.Id).ToCursorPageAsync(pageSize: 100)).ValueOrThrow();
var next = await q.OrderBy(p => p.Id).ToCursorPageAsync(100, after: cursor.NextCursor);   // keyset paging

await foreach (var p in db.Query<Product>().AsAsyncEnumerable()) { /* one row at a time, one connection */ }
```

Streams bypass the result cache but otherwise run like any read: interceptors, telemetry, read routing (`ReadFrom`, replicas) and retries of the open all apply. A failure while rows are being read throws `DataQueryException`.

## Set-based writes

```csharp
await db.Query<Product>().Where(p => p.Stock == 0).UpdateAsync(p => new Product { Status = ProductStatus.SoldOut });
await db.Query<Session>().Where(s => s.ExpiresAt < now).DeleteAsync();

// Claim work from a queue: SELECT ... FOR UPDATE SKIP LOCKED, then UPDATE, in one transaction (its own if none is active).
var job = await db.Query<Job>().Where(j => j.State == JobState.Pending).OrderBy(j => j.Id).Take(1)
    .ForUpdate(LockWait.SkipLocked)
    .UpdateAndGetAsync(j => new Job { State = JobState.Running });
```

Set-based updates refuse key and tenant columns (`data.validation`). A set-based write without a `Where` (or a `Take` on
`DeleteAsync` and `UpdateAndGetAsync`) is refused too; `.AllRows()` states that every row is meant.

## Transactions, locks, batches

```csharp
var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
await using (tx)
{
    await tx.Repository<Order>().InsertAsync(order);
    await tx.Query<Product>().Where(p => p.Id == id).ForUpdate().FirstOrDefaultAsync();
    (await tx.CommitAsync()).ThrowIfFailure();        // disposing without commit rolls back
}

// Retries the whole block on a deadlock or lock timeout, also when the commit reports it (maxAttempts).
await db.InTransactionAsync(async (tx, ct) => await Transfer(tx, from, to, amount, ct));

await using var lease = (await db.AcquireLockAsync("nightly-import", TimeSpan.FromSeconds(10))).ValueOrThrow();   // advisory lock

var batch = db.Batch();                                // several queries, one round trip
var products = batch.Add(db.Query<Product>().Take(10));
var orders = batch.Count(db.Query<Order>());
(await batch.ExecuteAsync()).ThrowIfFailure();
Console.WriteLine($"{products.Value.Count} products, {orders.Value} orders");
```

A batch sends every query over one connection in one round trip: build the queries from the same database (and transaction) as the batch, or `ExecuteAsync` returns `data.validation`. Results are readable only after the whole batch succeeded.

**Transaction rules:**
- **Inside a transaction:** reads skip the cache, nothing is retried, and everything runs on the primary.
- **Savepoints:** available on every provider.
- **Cache invalidations:** published on commit.

## Raw SQL

Interpolated values become parameters:

```csharp
var names = await db.SqlQueryAsync<string>($"SELECT Name FROM products WHERE Price > {min}");
var total = await db.SqlScalarAsync<decimal>($"SELECT SUM(Price) FROM products");
await db.ExecuteSqlAsync($"UPDATE products SET Stock = 0 WHERE Sku = {sku}");     // drops the connection's cached results
var rows = await db.SqlReadAsync($"SELECT Id, Name FROM products", r => (r.GetInt64(0), r.GetString(1)));
var ids = await db.SqlQueryAsync<long>($"INSERT INTO tags (Name) VALUES ({name}) RETURNING Id", SqlIntent.Write);   // RETURNING: PostgreSQL and SQLite (OUTPUT on SQL Server)

// Escape hatch: the raw driver connection (the transaction's, inside a transaction view).
var version = await db.WithConnectionAsync((connection, transaction, ct) => ValueTask.FromResult(connection.ServerVersion));
```

`SqlText.Raw(...)` is for trusted, pre-built text only.

Raw SQL and `WithConnectionAsync` may leave session state on a pooled connection (`SET`, user variables, temporary
tables, `GET_LOCK`, a raw `START TRANSACTION`). On MySQL and PostgreSQL, CL.Data resets such a connection before it
returns to the pool, so the next command never sees that state; plain statements skip the reset (see
[Providers](providers.md)). SQL Server resets every pooled connection itself, and SQLite applies its settings on every open.

**What a raw statement is** (`SqlIntent`) decides where `SqlQueryAsync`, `SqlReadAsync`, `SqlScalarAsync` and `DataBatch.Sql`
run it, whether it is retried and what happens to the cache:

| Intent | Runs on | Retried after a transient failure | Cache |
|---|---|---|---|
| `Auto` (default) | worked out from the text, see below | | |
| `Read` | replica or primary, by read preference | yes | kept |
| `ReadPrimary` | the primary | yes | kept |
| `Write` | the primary | only when it certainly did not run | the connection's results dropped |
| `SideEffect` | the primary | only when it certainly did not run | kept |

`Auto` is conservative: only a single plain `SELECT`, `WITH ... SELECT`, `VALUES` or `SHOW` is a read. `INSERT ... RETURNING`,
data-modifying CTEs, `SELECT ... INTO`, `FOR UPDATE`/`FOR SHARE`, `EXEC`/`CALL` and several statements in one text run as a
write. A `SELECT` that calls a function with side effects (`nextval`, `pg_notify`, `GET_LOCK`) cannot be recognized; mark it
`Write` or `SideEffect`. `ExecuteSqlAsync` always runs as a write.

## Compiled queries

Each compiled query reuses plans across views of the same root database. On a plan hit it binds the new arguments
and reuses the rendered SQL. It keeps up to 256 combinations of terminal operation, tenant, filters, read preference
and transaction state, with up to eight plan variants per combination. Adding a 257th combination evicts the oldest.
A later call for that combination builds a fresh plan using the caller's current view.

```csharp
static readonly CompiledQuery<Product, decimal> Above =
    CompiledQuery.For<Product, decimal>((q, min) => q.Where(p => p.Price > min).OrderBy(p => p.Id).Take(100));

var hits = await Above.ToListAsync(db, 25m);
```

`WithCache(...)` and `ReadFrom(...)` in the chain apply to every call, as on a regular query.
Cached compiled queries track related tables for write invalidation. Explicit primary reads have separate cache entries from replica reads.

Ordinary and compiled `FirstOrDefaultAsync` materialize one entity directly, without an intermediate result list.
They retain the normal command pipeline and cache behavior, including fresh objects when replaying cached rows.

**When to compile:** a LINQ query builds its expression tree on every call (the C# compiler does that for each lambda),
and CL.Data builds and renders its SQL. The plan cache only saves the translation. Compile the queries on hot paths: a
compiled count allocates about a third less than the same LINQ count (6.2 KB against 9.8 KB on MySQL). `GetByIdAsync` and `GetByKeyAsync` need no
compiling, since their SQL is built once per entity.

## Auditing, concurrency, tenancy, filters

- **Audit columns:** `[CreatedAt]`/`[UpdatedAt]` take UTC time from `DatabaseOptions.Time`. `[CreatedBy]`/`[UpdatedBy]` come from `DatabaseOptions.UserAccessor`. All four are stamped on inserts, updates, upserts, set-based updates and bulk copy.
- **Concurrency tokens:** a `[ConcurrencyToken]` integer is incremented on every update (SQL Server can use `rowversion`). A lost update returns `data.concurrency`.
- **Tenancy:** `[TenantKey]` entities are filtered and stamped automatically.
  - The tenant comes from `DatabaseOptions.TenantAccessor`, or from a view: `db.ForTenant(tenantId)`.
  - A missing tenant returns `data.tenant_missing`, for reads and for every write: insert, upsert, bulk copy, update, delete and counters. A tenant value set on the entity is not enough; write for a specific tenant through `db.ForTenant(id)`.
  - Keys are shared across tenants unless the tenant column is part of the primary key or unique index. Then a row of another tenant with the same key still makes `InsertIgnoreAsync` report `Duplicate`, a plain insert fail with `data.duplicate_key` and an upsert fail with `data.conflict`: callers can learn that a key is taken. Put the tenant column into the key or unique index when keys come from users.
- **Global filters:** `DatabaseOptions.Filters` holds standing conditions, for example `DataFilter.For<Product>(p => p.Active)`. Opt out per query with `IgnoreFilters()`. Soft delete is separate: include deleted rows with `IncludeDeleted()`. The tenant filter always applies.
- **Cached reads and policy checks:** Application middleware and command interceptors bypass result caching. An observation-only interceptor can opt into cache hits with `AllowsCachedReads` if it can safely be skipped.
- **Interceptors:** `IDataInterceptor` runs around every command (`OnExecutingAsync`, `OnExecutedAsync`) and around every entity save (`OnSavingAsync`, `OnSavedAsync`). With interceptors or middleware configured, a large `InsertManyAsync` stays batched through the pipeline instead of switching to the native bulk path; `db.Bulk<T>()` itself never runs the command hooks.

## Bulk copy

```csharp
var receipt = (await db.Bulk<Product>().InsertAsync(rows)).ValueOrThrow();             // IEnumerable or IAsyncEnumerable
Console.WriteLine($"{receipt.Rows} rows in {receipt.Duration} (native: {receipt.Native})");
await db.Bulk<Product>().InsertAsync(StreamRowsAsync(), new BulkOptions { ChunkSize = 5_000 });
```

**What bulk copy does:**
- Values are stamped and converted exactly as an insert does, and a copy joins a transaction view.
- It does not read back server-generated identities or run entity save hooks. Native bulk copy bypasses command interceptors; fallback INSERTs (including identity-only rows) run through the command pipeline. Ordinary repository inserts return their generated identities.
- See [Providers](providers.md) for each database's native path.

## Graph reads and writes

Define a relationship once. Supply the parent key, the mapped child foreign key and an assignment callback. Include applies the root filter and paging first, then reads each level in batches within the driver's parameter limit. The materialization keeps a shared instance for each mapped type and primary key across the graph. Use a transaction view at a suitable isolation level when the reads must share a database snapshot.

```csharp
var lines = new CollectionRelationship<Order, Line, long>(
    order => order.Id, line => line.OrderId,
    (order, rows) => order.Lines = rows.ToList());
var page = await db.Query<Order>().OrderBy(o => o.Id).Take(20)
    .Include(lines).ToListAsync();
```

Use `ThenInclude` to follow a path, `ReferenceRelationship` for a unique target and `ManyToManyRelationship` for a mapped link table. Register a collection with `NavigationMapping.HasMany` to translate its `Any` predicate.

A unit of work tracks rows explicitly. `LoadAsync` and `Attach` return the tracked instance for a key. `Add` schedules an insert and `Remove` schedules a delete. Use `AddGraph(root)` to insert an entirely new graph reachable through registered `HasMany` navigations. Declare other dependencies with `Relate` to propagate generated keys and order writes.

```csharp
var work = db.CreateUnitOfWork();
work.Add(order).ValueOrThrow();
work.Add(line).ValueOrThrow();
work.Relate(order, line, lines).ThrowIfFailure();
var changed = await work.SaveChangesAsync();
```

Use one unit of work per operation. A successful commit accepts snapshots. After a commit the database refused, the changes are still pending: correct the cause and save again. After an ambiguous commit (`data.commit_unconfirmed`), check the outcome using an application identifier before starting a fresh unit of work.

## Explicit mappings and LINQ

Register `EntityModelBuilder<T>` at startup before resolving the model. `Property` accepts a property expression, setter, column and roles. For a flattened value object, give each leaf a column name and a setter that reconstructs its value. `Discriminate` chooses a concrete factory from a mapped column. `EntityHierarchy<T>.Concrete` reads mapped concrete tables. `Joined` projects base and detail rows into a concrete result. Use the writable `Joined` overload to supply detached base/detail copies and the detail key setter. Hierarchy insert, update and delete dispatch by concrete type. Joined writes use a transaction and return the projected saved values, including generated keys.

```csharp
var result = await db.AsQueryable<Order>()
    .Where(o => o.Total > minimum).OrderBy(o => o.Id)
    .Take(20).Select(o => o.Id).ToDataListAsync();
```

The LINQ adapter supports entity filters, ordering, paging, terminal scalar and DTO projections, inner joins, correlated `Any`, and same-model `Union`, `Concat`, `Except` and `Intersect`. Translation depends on query shape and provider SQL support. Unsupported shapes return a translation error at async materialization. Use the existing query builder for aggregate terminals.
