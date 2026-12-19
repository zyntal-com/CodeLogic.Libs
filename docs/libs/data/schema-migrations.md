# Schema & migrations

For worked examples, see [scaffolding and offline migrations](design-tools.md).


CL.Data keeps tables in line with entity classes (table sync), runs versioned migrations and seeds, and handles database
and table administration, backups and retention. All of it works on all four providers.

## Table sync

A change to the columns or order of a primary key appears as `PrimaryKeyDrift`. Apply an explicit migration before syncing other changes on that table. Schema sync also compares the target schema of each foreign key. A same-name foreign key replacement requires Additive sync or higher.

```csharp
var report = (await db.Schema.SyncAsync<Product>()).ValueOrThrow();
if (report.HasDrift) logger.Warning("Products table differs from its model");

await db.Schema.SyncAsync(maps);                                    // several entities at once
var plan = (await db.Schema.PlanAsync<Product>()).ValueOrThrow();   // what would change, without applying it
```

**How sync works:**
- **Comparison:** sync reads the live table (introspection), compares it with the model, and applies what the sync level allows. Everything else is reported as drift through `SchemaDriftDetectedEvent`.
- **Unchanged models:** a fingerprint (hash) of the normalized model is stored in `cl_data_schema`, so an unchanged model costs one lookup.
- **One node at a time:** sync takes an advisory lock, so only one node syncs a table at a time. SQLite has no advisory locks, so run sync from one process there.

**Sync levels** (`syncMode` sets one; `schemaSyncLevel` overrides it):

| `syncMode` | Level | Applies |
|---|---|---|
| `Developer` | `Full` | everything, including dropping columns and narrowing types |
| `Production` (default) | `Safe` | create tables, add columns, widen types, add indexes and foreign keys |
| (override) | `Additive` | `Safe`, plus dropping indexes and foreign keys that are no longer declared |
| `Migration` | `None` | nothing; only migrations change the schema |

Sync compares plain (B-tree) indexes over columns, unique or not. Partial and full-text indexes declared with `Filter`
or `FullText` are created once and then recognised by name (see [Partial and full-text indexes](#partial-and-full-text-indexes)).
Every other index (full-text, spatial, column-prefix, expression or partial indexes it did not create, GIN/GiST/BRIN/hash
and columnstore) is never changed or dropped, and `PlanAsync` lists it in `UnmanagedIndexes`; `UNIQUE`
constraints on PostgreSQL and SQL Server are matched against unique indexes of the model but never dropped either. A
plain index that is not declared **is** dropped from `Additive` upwards, so declare the indexes a DBA adds, or stay on
`Safe`.

**Renames:** `[Column(PreviousName = "old_name")]` renames a column instead of dropping and adding it.

**Provider details:**
- **SQLite** rebuilds a table for changes it can't `ALTER`, then checks foreign keys afterwards.
- **MySQL** applies `[MySqlTable]`/`[MySqlColumn]` engine, charset and collation. Column encoding changes on existing tables require Full sync. SQL Server applies explicit `[SqlServerColumn(Sparse = true/false)]` storage settings; existing changes likewise require Full sync.
- **Collations:** a declared `Collation` that differs from the database is a difference on MySQL and SQL Server (Full sync). PostgreSQL and SQLite don't report it, so there it applies only when a column is created.
- **MySQL column changes** keep a default or comment that only the database declares, when it is still valid for the new type. Declared column comments are written with the column but not compared.
- **SQL Server** adds `ISJSON` checks to JSON columns.

**Backup before altering:** set `backupDirectory`, and sync writes a backup of a table before a change that can lose data
(dropping or altering a column). If the backup fails, nothing is changed.

**NOT NULL on existing data:** making a column NOT NULL first replaces its NULLs with the column's default (or an
implicit one: `''`, `0`, the epoch), in the same plan. When the type changes too, the NULLs are replaced after it.

**Tables that reference each other** are created first; the foreign key that closes the cycle is added once both exist,
in the script as well.

**Scripts instead of live changes:** `db.Schema.ScriptAsync(maps, level)` plans the same changes without running
anything and returns them as a `SchemaScript` (`Statements`, `ToSql()`, pending items as comments). Generate a
migration from the models against a copy of production, review and commit it, run it at cut-over, and run the
production app with `syncMode: Migration`. After the migration the script is empty, so the same call works as a
drift check at startup.

```csharp
var maps = new[] { EntityAccessorRegistry.Get<Order>().ValueOrThrow().Map, /* ... */ };
var script = (await db.Schema.ScriptAsync(maps, SchemaSyncLevel.Full)).ValueOrThrow();
File.WriteAllText("01-schema.sql", script.ToSql());
```

### Partial and full-text indexes

```csharp
[Column(Size = 20), Index(Name = "ux_task_open", Unique = true, Filter = "\"State\" = 1")]
public string Code { get; set; } = "";

[Column(Size = 500), Index(Name = "ft_post_body", FullText = true)]
public string Body { get; set; } = "";
```

- `Filter` makes a partial index (`CREATE INDEX ... WHERE filter`) on PostgreSQL, SQL Server and SQLite; MySQL has
  none, so sync returns `data.unsupported` there. The text is SQL of your database and goes into the DDL as written:
  it is yours to write, never input.
- `FullText` creates a MySQL `FULLTEXT` index, which `SqlFn.FullText.Match` needs there. On the other databases
  full-text indexes take more than one statement to set up; create them with SQL (sync returns `data.unsupported`).
- Sync creates such an index once and then recognises it **by name**. To change its filter, rename it or drop the old
  one yourself.

`PlanAsync` lists in `UnmanagedIndexes` every index on the table that the model does not declare and sync cannot
describe (partial, expression, full-text, spatial, prefix, other access methods). Sync never changes or drops them.

## Migrations

```csharp
public sealed class AddSkuIndex() : Migration("2.1.0", 1, "Index products by SKU")
{
    public override bool CanRollback => true;

    public override async ValueTask<Result> UpAsync(IMigrationContext context, CancellationToken ct) =>
        (await context.ExecuteAsync($"CREATE INDEX ix_products_sku ON products (Sku)", ct)).ToResult();

    public override async ValueTask<Result> DownAsync(IMigrationContext context, CancellationToken ct) =>
        (await context.ExecuteAsync($"DROP INDEX ix_products_sku ON products", ct)).ToResult();
}

var runner = db.Migrations(MigrationRunner.FromAssembly(typeof(AddSkuIndex).Assembly));
var pending = (await runner.PendingAsync()).ValueOrThrow();
var applied = (await runner.MigrateAsync()).ValueOrThrow();          // in version order, under a lock
await runner.RollbackAsync(new MigrationVersion("2.0.0", 0));         // down to a version
```

**How migrations run:**
- **Versions:** an application version plus an order number.
- **Tracking:** applied migrations are recorded in `cl_data_migrations` with a checksum. `AppliedAsync()` reports migrations with a changed version-and-description checksum. Rollback requires every applied migration above the target to be registered and reversible before it changes the database.
- **The context:** `IMigrationContext` runs SQL, applies schema changes, reads live tables, and can sync an entity's table (`SyncTableAsync<T>()`).

Changing only a migration body, helper or SQL resource leaves its checksum unchanged. Ship a new version for corrections. SQLite rechecks each step after acquiring its writer lock. Run migrations in one direction at a time. On servers the advisory lock belongs to a separate connection. Stop competing runners and verify history if that connection is lost.

MySQL DDL may commit earlier writes even when a migration fails before recording history. Failed steps invalidate the cache, but schema changes can remain. Take a verified backup before destructive work. Inspect schema and history before resuming. After a restore is interrupted following a drop, keep clients offline until all tables and constraints are verified.

## Seeding

```csharp
var seeds = db.Seeds(
[
    DataSeed.Rows("countries", [new Country { Code = "DK", Name = "Denmark" }, new Country { Code = "SE", Name = "Sweden" }]),
    new DefaultAdminSeed(),            // a DataSeed subclass with custom logic
]);
var result = (await seeds.RunAsync()).ValueOrThrow();   // Applied / UpToDate
```

**How seeds run:**
- **Idempotent:** row seeds upsert, so a seed can run on every start.
- **Tracking:** seeds are recorded in `cl_data_seeds` by id and version. Bump the version to run a seed again.
- **Order:** seeds run by `Order`, then by id.
- **Errors:** a failed seed stops the run and returns the code of what went wrong (for example `data.duplicate_key`), with the seed's id in the message.

## Administration

```csharp
await db.Admin.EnsureDatabaseAsync();                   // or "createDatabaseIfMissing": true in config
var exists = await db.Admin.TableExistsAsync<Product>();
var tables = await db.Admin.ListTablesAsync();
await db.Admin.TruncateAsync<Product>();
await db.Admin.DropTableAsync<Product>();
var version = await db.Admin.ServerVersionAsync();      // "8.4.3", "18.0", "16.0.4135.4", "3.46.1"
```

## Backup and restore

```csharp
var manifest = (await db.Backup.BackupAsync("backups/2026-10-31")).ValueOrThrow();   // DDL plus data, all tables or a list
await db.Backup.RestoreAsync("backups/2026-10-31");
await db.Backup.SnapshotAsync("backups/app.db");                                     // SQLite: VACUUM INTO, a consistent file copy
```

**Integrity, signing and encryption.** The manifest records the SHA-256 of every rows file, and a restore compares
them before it changes anything, which catches a damaged or edited file. Two optional keys go further:

```csharp
var keys = new BackupOptions { SigningKey = signingKey, EncryptionKey = encryptionKey };   // 16+ bytes, exactly 32 bytes
await db.Backup.BackupAsync("backups/2026-10-31", keys);
await db.Backup.RestoreAsync("backups/2026-10-31", keys);
```

- `SigningKey` writes `manifest.sig` (HMAC-SHA256 of the manifest, which holds the file hashes). A restore given the
  key refuses a backup that is unsigned, signed with another key, or changed in any file. A restore without the key
  does not look at the signature.
- `EncryptionKey` encrypts the rows files with AES-256-GCM. The manifest stays readable: it holds table definitions,
  no rows. Keep the key somewhere other than the backup.

A restore checks `manifest.json` before it drops anything. Store types, collations, defaults and table options are written
into `CREATE TABLE`, so they must be plain values: a type name with an optional size and modifiers (`varchar(64)`,
`timestamp(3) with time zone`, `bigint unsigned`, `enum('a','b')`), a collation or option made of letters, digits and `_`, and
a default built only from literals, parentheses, casts and known functions (`CURRENT_TIMESTAMP`, `now()`, `newid()`,
`gen_random_uuid()`, ...). Every rows file must lie inside the backup directory. Anything else fails with `data.validation`.
PostgreSQL tablespace names are quoted identifiers and may contain spaces. Tables with user-defined types or computed defaults need a native dump instead. Restore only backups you trust: rows are
inserted as they are.

Logical backup and restore refuse tables with PostgreSQL row security, partial or expression indexes, MySQL prefix, functional or non-B-tree indexes, SQLite partial, expression, generated-column or non-binary collated indexes, and SQL Server index predicates outside the supported unique non-null filter. Use a native backup for these tables. Older manifests can omit such metadata. Restore checks live targets before replacement. Backup also validates column defaults and types before exporting rows, including backups made by schema sync.

PostgreSQL restores UNLOGGED tables, fillfactor and the original tablespace. Create that tablespace on the destination first. SQL Server restores the identity seed, increment and generator position recorded in new manifests, and recreates UNIQUE constraints with their NULL semantics. Decimal identities with precision above 18 require a native backup. SQLite retains distinct foreign keys that reference different parents through the same column.

A logical backup reads all its tables from one snapshot in a transaction of its own and does not block writers, so related
rows agree. **SQL Server** needs `ALTER DATABASE ... SET ALLOW_SNAPSHOT_ISOLATION ON` for that; without it, tables are read
one after the other. `tx.Db.Backup.BackupAsync(...)` uses your transaction instead, at its isolation level. SQLite also supports file snapshots. Restore adds foreign keys after every table is filled, so a table that references itself and tables that reference each other restore on every provider (SQLite checks integrity before the commit instead). Backup files are created for their owner only (mode 0600 in a 0700 directory on Unix); without an `EncryptionKey` they hold every row in plain text, so keep the directory private on Windows too. Restore checks that every rows file holds exactly the rows the
manifest lists, each with one value per column, so a file that was cut short is refused instead of restored with rows
missing. Rows files must be plain files directly in the backup directory, and each must list every column of its table.

The bookkeeping tables (`cl_data_migrations`, `cl_data_schema`, `cl_data_seeds`, `cl_data_cache_bus`) live in the
connection's default schema and are always addressed there. Migrations, schema sync and seeding hold an advisory lock on
one connection while they work on another on providers with advisory locks. A pooled connection needs `MaxPoolSize` of at least 2 there. On SQLite each seed runner checks the recorded version again after acquiring the write transaction, so concurrent runners apply a given version once.

The DDL and every rows file are checked before a table is dropped. On PostgreSQL, SQL Server and SQLite the whole restore is
one transaction, so a failure leaves the tables as they were. MySQL cannot roll DDL back, so there the tables are
created and filled under staging names (`cl_restore_N`) and swapped in with one atomic `RENAME TABLE`; a failure
before the swap leaves the live tables untouched. Start a restore outside a transaction. A table that tables outside the backup reference can be restored
on SQLite when every referencing row still finds its parent afterwards (otherwise `data.foreign_key_violation`, nothing
changed); the other databases refuse it, so back up the referencing tables with it. A backup holds columns, keys, indexes
and foreign keys: computed columns, CHECK constraints (other than a JSON column's) and triggers are not part of it.

## Retention

Rows of `[RetainDays(30)]` entities older than their retention are deleted in batches:

```csharp
var purged = (await db.Retention.PurgeAsync<AuditLog>()).ValueOrThrow();
var job = db.Retention.Schedule(scheduler, [map], TimeSpan.FromHours(1));   // on a DataScheduler
```

A purge that deletes rows publishes `RetentionPurgedEvent`.

For a `[TenantKey]` entity, a purge from a tenant view (`db.ForTenant(id).Retention`) deletes only that tenant's expired rows. Without a tenant, the purge is the system-wide job and applies the retention policy to every tenant's rows.

## Bookkeeping tables

| Table | Holds |
|---|---|
| `cl_data_schema` | model fingerprint per synced table |
| `cl_data_migrations` | applied migrations, with checksums |
| `cl_data_seeds` | applied seeds, with versions |
| `cl_data_cache_bus` | cross-node cache invalidations (only with the `Database` bus) |

**Important for SQLite:** automatic rebuilds preserve native CHECK clauses, generated columns, collations, triggers and advanced indexes from the live catalog. Native dependencies that cannot safely be rewritten require an explicit migration. Virtual FTS5 tables must also be created and managed through migrations. Use file snapshots for full native-object backup fidelity.

Explicit migration `ApplyAsync` reads live catalog metadata only for providers requiring it. SQLite rebuild DDL requires that metadata; `TableSchema` copies preserve it, portable serialization does not.

## Scaffolding and offline migrations

Install the version of `CodeLogic.Data.Tools` matching your 5.x packages with `dotnet tool install --global CodeLogic.Data.Tools --version <version>`. The tool uses the .NET 11 SDK and restores its matching design package from the configured NuGet sources.

```sh
dotnet cl-data scaffold postgresql CL_DATA_PG_CS public Catalog.cs
dotnet cl-data migrations baseline postgresql Models.dll initial.json
dotnet cl-data migrations script postgresql Models.dll initial.json
dotnet cl-data migrations add postgresql Models.dll initial.json 1.0.0/001 Migrations/First
```

Scaffold reads the connection string from the named environment variable. Use `-` for the default schema and `--force` to replace an existing source file. Review native column types, nullability, key order, indexes and relationships. Composite and cross-schema foreign keys use ordered table-level mappings. Unrepresentable store types produce an error naming the affected column.

Capture the baseline before editing the model. Rebuild the model assembly before running script or add. Optionally append fully qualified entity names to select the model. The commands use default provider naming and schema options. Pass `--model MyApp.DesignModel` instead of entity names to select an `IDataDesignModel` with a public parameterless constructor. Its `Capture` method can register fluent maps and call `DataModelSnapshot.Capture` with their runtime config and mappings. Add creates a new directory containing the migration class, `review.sql` and the next snapshot. Review drops and narrowing changes before registering the class with the existing migration runner. Table renames, ambiguous column renames and operations requiring live catalog information need an explicit migration.
