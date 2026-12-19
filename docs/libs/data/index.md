# CL.Data

> One database framework for MySQL, PostgreSQL, SQL Server and SQLite: typed LINQ queries, repositories, upserts, joins,
> grouping, paging, transactions, schema sync and migrations, unified caching, read replicas, resilience, OpenTelemetry
> and native bulk copy, with the same API and behaviour on every database.

| | |
|---|---|
| **Packages** | [`CodeLogic.Data`](https://www.nuget.org/packages/CodeLogic.Data) plus one provider: `CodeLogic.Data.MySql`, `CodeLogic.Data.PostgreSql`, `CodeLogic.Data.SqlServer`, `CodeLogic.Data.Sqlite` |
| **Library class** | `CL.Data.Hosting.DataLibrary`, plus each provider's library (`CL.Data.MySql.MySqlDataLibrary`, ...) |
| **Config files** | `config.data.json` (connections), `config.data.cache.json` (result cache) |
| **Target** | .NET 11 / CodeLogic 5, Native AOT compatible, with a Roslyn 5.12 source generator |
| **Result model** | `Result` and `Result<T>` for every expected failure (`data.*` error codes); exceptions only for bugs |

CL.Data replaces the 4.x libraries CL.MySQL2, CL.MSSQL, CL.PostgreSQL and CL.SQLite.

**What it can do, which databases it supports, how it compares with EF Core and Dapper, and its limitations:**
[Features & comparison](features.md).

## Learning path

Start with the quick tour below, then work through the pages in order. Every example on the learning pages comes from
`samples/Data.Tutorial`, which CI runs, so the code compiles and returns what the comments say.

| Level | Pages |
|---|---|
| **Getting started** | [Quick tour](#quick-tour) · [Your first application](order-walkthrough.md) · [Providers & configuration](providers.md) |
| **Basics** | [Entities & tables](learn-entities.md) · [Simple queries](learn-queries.md) · [Insert, update & delete](learn-writes.md) · [Transactions & errors](learn-transactions.md) |
| **Intermediate** | [Joins, grouping & functions](learn-joins.md) · [Paging, batches & compiled queries](learn-paging.md) · [Auditing, tenancy & filters](learn-behaviours.md) · [Raw SQL & bulk copy](learn-raw-sql.md) |
| **Advanced** | [Caching](caching.md) · [Schema & migrations](schema-migrations.md) · [Design-time tools](design-tools.md) · [Related rows & graphs](graph-persistence.md) · [Mappings & inheritance](mapping-models.md) · [IQueryable / LINQ](standard-linq.md) |
| **Operations** | [Replicas & resilience](replicas.md) · [Failover & replica recovery](cluster-recovery.md) · [Telemetry](telemetry.md) · [Performance](performance.md) |
| **Reference** | [Queries & writes](queries.md): every query and write API on one page · [Locked-in decisions & limitations](decisions-limitations.md) |

## Quick tour

A complete program: create a SQLite database, then insert, query, update and delete rows, run a transaction and some raw
SQL. The same code runs on MySQL, PostgreSQL and SQL Server; only the provider and the connection settings change. It is
the runnable sample `samples/Data.QuickTour` (`dotnet run -c Release --project samples/Data.QuickTour`).

```csharp
using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

[Table(Name = "quick_products")]
public sealed partial class Product
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    [Column(Size = 32, Unique = true)] public string Sku { get; set; } = "";
    [Column(Size = 100)] public string Name { get; set; } = "";
    [Column(Precision = 10, Scale = 2)] public decimal Price { get; set; }
    public int Stock { get; set; }
}
```

**1. Open a database and create the table.** `SyncAsync` creates the table, or adds what is missing, from the entity:

```csharp
await using var db = Database.Create("shop", SqliteDataProvider.Instance,
    new DataConnectionConfig { Provider = "sqlite", Database = "shop.db" }).ValueOrThrow();
(await db.Schema.SyncAsync<Product>()).ValueOrThrow();
```

**2. Insert rows.** The generated key is filled in on the entity:

```csharp
var products = db.Repository<Product>();
var pen = (await products.InsertAsync(new Product { Sku = "PEN", Name = "Pen", Price = 1.50m, Stock = 100 })).ValueOrThrow();
(await products.InsertManyAsync([
    new Product { Sku = "BOOK", Name = "Book", Price = 12.00m, Stock = 10 },
    new Product { Sku = "LAMP", Name = "Lamp", Price = 30.00m, Stock = 0 },
])).ValueOrThrow();
```

**3. Read and query.** Lambdas are translated to SQL, and captured values become parameters:

```csharp
var byId = (await products.GetByIdAsync(pen.Id)).ValueOrThrow();          // null when there is no such row

var maxPrice = 20m;
var cheap = (await db.Query<Product>()
    .Where(p => p.Price < maxPrice && p.Stock > 0)
    .OrderBy(p => p.Price)
    .ToListAsync()).ValueOrThrow();                                           // PEN, BOOK

var inStock = (await db.Query<Product>().Where(p => p.Stock > 0).CountAsync()).ValueOrThrow();       // 2
var names = (await db.Query<Product>().OrderBy(p => p.Name).Select(p => p.Name).ToListAsync()).ValueOrThrow();
var pens = (await products.FindAsync(p => p.Sku.StartsWith("PEN"))).ValueOrThrow();
```

**4. Update and delete**, one entity at a time or set-based:

```csharp
pen.Price = 1.75m;
(await products.UpdateAsync(pen)).ValueOrThrow();
var removed = (await db.Query<Product>().Where(p => p.Stock == 0).DeleteAsync()).ValueOrThrow();   // 1 row
(await products.DeleteAsync(pen)).ValueOrThrow();                           // a soft delete when the entity has [SoftDelete]
```

**5. A transaction.** Everything in the block commits together; a failure, or an exception, rolls it back. A deadlock
retries the whole block:

```csharp
(await db.InTransactionAsync(async (tx, ct) =>
{
    var repo = tx.Repository<Product>();
    var book = (await repo.FindAsync(p => p.Sku == "BOOK", ct)).ValueOrThrow().Single();
    book.Stock -= 1;
    if (await repo.UpdateAsync(book, ct) is Error e) return e;                // returning an error rolls back
    return await repo.InsertAsync(new Product { Sku = "MUG", Name = "Mug", Price = 8.00m, Stock = 5 }, ct) switch
    {
        Error error => error,
        _ => Result.Success(),
    };
})).ThrowIfFailure();
```

**6. Raw SQL** when you need it. Interpolated values are parameters here too:

```csharp
var minStock = 5;
var total = (await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM quick_products WHERE Stock >= {minStock}")).ValueOrThrow();
await db.ExecuteSqlAsync($"UPDATE quick_products SET Stock = 0 WHERE Sku = {"MUG"}");
```

`ValueOrThrow()` keeps the tour short. In application code, check the result instead (see [Everyday use](#everyday-use)
below). More query shapes (joins, grouping, paging, upserts, bulk copy) are in [Queries & writes](queries.md).

## Install and start

```bash
dotnet add package CodeLogic.Data.MySql      # brings CodeLogic.Data
```

**With the CodeLogic runtime:**

```csharp
using CL.Data.Hosting;
using CL.Data.MySql;

await Libraries.LoadAsync<DataLibrary>();
await Libraries.LoadAsync<MySqlDataLibrary>();   // registers the provider during Configure
await CodeLogic.CodeLogic.ConfigureAsync();
await CodeLogic.CodeLogic.StartAsync();

var data = Libraries.Get<DataLibrary>()!;
var db = data.Db().ValueOrThrow();               // the defaultConnection; data.Db("reports") for another
```

**Without the runtime** (tests, tools, other hosts):

```csharp
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.MySql;

await using var db = Database.Create("main", MySqlDataProvider.Instance, new DataConnectionConfig
{
    Provider = "mysql", Host = "localhost", Database = "app", Username = "app", Password = "secret",
}).ValueOrThrow();
```

## Configuration

`config.data.json` holds the connections. Every setting has a default; only the provider and the target are required.

```json
{
  "enabled": true,
  "defaultConnection": "Main",
  "connections": {
    "Main": {
      "provider": "mysql",
      "host": "db1", "database": "app", "username": "app", "password": "secret",
      "syncMode": "Production",
      "replicas": [ { "name": "r1", "host": "db2" } ],
      "readPreference": "PreferReplica",
      "slowQueryThresholdMs": 500
    },
    "Local": { "provider": "sqlite", "database": "data/local.db" }
  }
}
```

**Settings worth knowing:**

| Group | Settings |
|---|---|
| Target | `provider`, `connectionString` or `host`/`port`/`database`/`username`/`password`, `failoverHosts`, `sslMode` |
| Pool & timeouts | `minPoolSize` (opened at start), `maxPoolSize`, `connectTimeoutSeconds`, `commandTimeoutSeconds` |
| Schema | `syncMode` (`Developer`, `Production`, `Migration`), `schemaSyncLevel` override, `createDatabaseIfMissing`, `namingPolicy`, `backupDirectory` |
| Performance | `maxBatchSize`, `bulkThreshold`, `prepareStatements` (PostgreSQL auto-prepare; on MySQL only `Prepare()` in your own `WithConnectionAsync` code), `cacheEnabled` (per-connection cache override) |
| Diagnostics | `slowQueryThresholdMs`, `captureExplainOnSlowQuery` (with `includeSensitiveQueryDiagnostics`), `nPlusOneThreshold`, `cursorSigningKey`, `publishQueryEvents`, `includeSensitiveErrorDetails` (off by default; trusted diagnostics only) |
| Resilience | `retryCount`, `retryBaseDelayMs`, `retryBudgetMs`, `circuitBreakerThreshold`, `circuitBreakSeconds` |
| Replicas | `replicas[]`, `readPreference`, `stickyAfterWriteMs`, `maxReplicaLagMs`, `replicaProbeIntervalSeconds` |
| Provider options | `mySql`, `postgreSql`, `sqlServer`, `sqlite` (see [Providers](providers.md)) |

**Live changes:** changes made while running (admin UI, file watcher) apply without a restart. Only the connections that were added, changed or removed are touched, and the others keep their pools.

## Entities

Mark a class with `[Table]`. The source generator in `CodeLogic.Data` writes its mapping at build time, so no reflection is used.

```csharp
using CL.Data;

[Table(Name = "products")]
public sealed class Product
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    [Column(Size = 64, Unique = true)] public string Sku { get; set; } = "";
    [Column(Precision = 18, Scale = 2)] public decimal Price { get; set; }
    public ProductStatus Status { get; set; }
    [CreatedAt] public DateTimeOffset CreatedAt { get; set; }
    [UpdatedAt] public DateTimeOffset UpdatedAt { get; set; }
    [ConcurrencyToken] public int Version { get; set; }
    [SoftDelete] public DateTimeOffset? DeletedAt { get; set; }
}
```

**Attributes:**

| Purpose | Attributes |
|---|---|
| Tables and columns | `[Table]`, `[Column]` (`Primary`, `AutoIncrement`, `KeyOrder` for composite keys, `Size`, `Precision`/`Scale`, `DataType`, `Converter`, `PreviousName` for renames), `[Ignore]` |
| Indexes and keys | `[Index]`, `[CompositeIndex]`, `[ForeignKey]`, `[ForeignKey<TEntity>]` |
| Behaviour | `[SoftDelete]`, `[ConcurrencyToken]`, `[CreatedAt]`, `[UpdatedAt]`, `[CreatedBy]`, `[UpdatedBy]`, `[TenantKey]`, `[RetainDays]` |
| Provider hints | `[MySqlTable]`/`[MySqlColumn]`, `[PostgresTable]`/`[PostgresColumn]`, `[SqlServerTable]`/`[SqlServerColumn]`, `[SqliteTable]`/`[SqliteColumn]` |
| Read-only rows | `[DataRow]` (query results that are not tables) |

### Value converters

A custom type (a typed ID, a value object) is stored through a value converter. Use `[Column(Converter = typeof(...))]` on one column, or register it for every column of that type:

```csharp
using CL.Data.Mapping.Conversion;

public readonly record struct CustomerId(long Value);

sealed class CustomerIdConverter : ValueConverter<CustomerId, long>
{
    public override long ToStore(CustomerId value) => value.Value;
    public override CustomerId FromStore(long value) => new(value);
}

ValueConverters.Register(new CustomerIdConverter());     // at startup
```

**Registration rules:**
- `CustomerId` and `CustomerId?` share one registration, both for lookup and for `Unregister`.
- Register converters at startup. A converter changed later doesn't rebuild entity maps, schema plans or compiled queries that already exist.

**Analyzers:** CLD001 (the entity falls back to reflection) is a warning; the other mapping mistakes, CLD002–CLD011 (for example a nullable key column, a composite key without `KeyOrder`, or an index that names an unknown property), are build errors. Lambdas CL.Data can't translate are warnings CLD101–CLD103.

## Everyday use

```csharp
var products = db.Repository<Product>();
var message = await products.InsertAsync(new Product { Sku = "A-1", Price = 9.95m }) switch
{
    Product p       => $"created {p.Id}",
    ConflictError e => $"conflict: {e.Code}",      // data.duplicate_key, data.concurrency, data.deadlock, ...
    Error e         => e.Message,
    null            => "no result",
};

var cheap = await db.Query<Product>()
    .Where(p => p.Price < 20m && p.Status == ProductStatus.Active)
    .OrderBy(p => p.Price)
    .Take(50)
    .ToListAsync();                                  // Result<List<Product>>

if (cheap is Error error) logger.Warning(error.Message);
```

**Errors and values:**
- Every operation returns `Result` or `Result<T>` (C# 15 unions from `CodeLogic.Core.Results`). Switch over them, test `is Error e` or `IsFailure`, or call `ValueOrThrow()` / `ThrowIfFailure()` where a failure is a bug.
- Each code maps to an `Error` kind: conflicts (duplicate key, concurrency, deadlock) are `ConflictError`, timeouts `TimeoutError`, unreachable nodes and cancellation `UnavailableError`, translation and validation failures `ValidationError`.
- Error codes are stable (`data.duplicate_key`, `data.concurrency`, `data.not_found`, `data.timeout`, ...).
- Captured values always become parameters, never SQL text.
