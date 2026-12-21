# Providers

Every provider implements the same API and passes the same conformance suite. This page covers what still differs:
connection settings, provider options, storage choices and the few provider-only operations.

| | MySQL / MariaDB | PostgreSQL | SQL Server / Azure SQL | SQLite |
|---|---|---|---|---|
| Package | `CodeLogic.Data.MySql` | `CodeLogic.Data.PostgreSql` | `CodeLogic.Data.SqlServer` | `CodeLogic.Data.Sqlite` |
| Library | `MySqlDataLibrary` | `PostgreSqlDataLibrary` | `SqlServerDataLibrary` | `SqliteDataLibrary` |
| `"provider"` | `mysql` | `postgresql` | `sqlserver` | `sqlite` |
| Driver | MySqlConnector 3.0.0 | Npgsql 11.0.0 | Microsoft.Data.SqlClient 8.0.0 | Microsoft.Data.Sqlite 11.0.1 |
| Upsert | transactional UPDATE + conditional INSERT | `ON CONFLICT` | serializable UPDATE + INSERT | `ON CONFLICT` |
| Generated values | last insert id | `RETURNING` | `OUTPUT INSERTED` | `RETURNING` |
| Native bulk copy | `MySqlBulkCopy` (needs local infile) | `COPY ... (FORMAT BINARY)` | `SqlBulkCopy` | prepared inserts in one transaction |
| Slow-query plan | `EXPLAIN FORMAT=TREE` | `EXPLAIN` | `SET SHOWPLAN_TEXT` | `EXPLAIN QUERY PLAN` |
| Replica lag probe | `SHOW REPLICA STATUS` | replay LSN / timestamp | `sys.dm_hadr_database_replica_states` | none (no replicas) |
| Schema lock | `GET_LOCK` | `pg_try_advisory_lock` | `sp_getapplock` | none (run sync and migrations from one process) |
| Parameter limit | 65,535 | 65,535 | 2,098 | 32,766 |

A statement over its provider's parameter limit fails with `data.parameter_limit` before anything is sent. Batched inserts
size themselves to stay under the limit and any provider-specific row limit (SQL Server: 1,000 rows).

## Error diagnostics

By default, application-facing errors retain stable CL.Data error codes and structured driver details (numeric codes, SQLSTATE, and PostgreSQL constraint names). Invalid connection strings identify recognized option names with invalid values, or explain syntax/unsupported-option problems, without echoing values. For trusted troubleshooting, configure `"includeSensitiveErrorDetails": true` on the connection (C#: `IncludeSensitiveErrorDetails = true`). Raw driver exception messages and their causes are then appended to `Error.Details`; PostgreSQL also enables Npgsql's detailed error reporting. Treat those details as confidential and do not expose them to clients or untrusted logs. Restart/recreate the connection after changing the option.

## MySQL

Pooled connection reset defaults to `WhenDirty` for performance. Choose `Always` for stricter session isolation. For providers without native INCLUDE (MySQL and SQLite), covering columns are omitted from unique indexes rather than weakening the uniqueness constraint; existing same-name definitions require an Additive or Full sync and must have unique key values.

```json
{ "provider": "mysql", "host": "db1", "database": "app", "username": "app", "password": "secret",
  "failoverHosts": ["db1b"],
  "mySql": { "allowLoadLocalInfile": true, "characterSet": "utf8mb4", "collation": "utf8mb4_0900_ai_ci", "defaultEngine": "InnoDB",
             "connectionReset": "WhenDirty", "connectionIdleTimeoutSeconds": 180 } }
```

- **Failover:** `failoverHosts` turns on MySqlConnector's failover load balancing for the primary.
- **Connection reset:** MySqlConnector normally resets every pooled connection when it is opened, which costs one full
  round trip on every command (it roughly doubles the latency of a lookup by key). With `connectionReset: "WhenDirty"`
  (the default), the pool skips that reset and CL.Data resets a connection itself, before it returns to the pool, only
  when the connection may carry session state:
  - raw SQL (`SqlQueryAsync`, `ExecuteSqlAsync`, `DataBatch.Sql`, migrations) that is not one plain `SELECT`, `WITH`,
    `SHOW`, `INSERT`, `REPLACE`, `UPDATE`, `DELETE` or DDL statement: `SET`, `CALL`, `DO`, `START TRANSACTION`, `LOCK TABLES`,
    `USE`, `PREPARE`, user variables (`@v`), `GET_LOCK`, temporary tables, executable comments (`/*! */`) or several
    statements;
  - every connection handed to `WithConnectionAsync`;
  - an advisory lock that was not released cleanly, and SQL changed by an interceptor (checked by the same rules);
  - a command, stream, bulk copy or commit interrupted by anything but a plain statement error (a duplicate key or
    constraint violation does not count).

  The reset (`COM_RESET_CONNECTION`) drops user variables, session settings, temporary tables, locks, prepared statements
  and open transactions at once, so nothing lingers while the connection idles. CL.Data then sends `SET NAMES utf8mb4`
  (whatever `mySql.characterSet` says) and restores the database. When `prepareStatements` is enabled and your `WithConnectionAsync` code prepared a statement, CL.Data clears the owning
  pool on return to retire sessions with cached prepared handles. `connectionReset: "Always"` keeps the driver's reset on every open, and
  `"Never"` turns resets off completely; only use it when nothing ever changes session state. The option overrides a
  `ConnectionReset` key in `connectionString`. The `cl.data.session.resets` metric counts CL.Data's resets.
  - **Limit:** a stored function that changes session state from inside a plain `SELECT` can't be seen. Use `Always` if
    you have such functions.
  - **Dead connections:** without the reset on open, nothing checks a pooled connection before it is reused. A connection
    that a proxy, load balancer or server dropped while idle fails on its first command. Reads are retried
    (`retryCount`); a write reports `data.unavailable`. Keep `connectionIdleTimeoutSeconds` (default 180) below the idle
    timeout of anything between the application and the server, or use `Always` behind a proxy that kills idle
    connections early.
- **Storage:** GUIDs are stored as `BINARY(16)`, a `byte` as `TINYINT UNSIGNED`, and dates are UTC. `[MySqlTable]` sets the engine, charset, collation and row format per table; introspection reports the actual row format. Engine, charset, collation and row-format option names use ASCII letters, digits and underscores; `[MySqlColumn(Charset = "ascii", Collation = "ascii_bin")]` creates the requested per-column encoding and collation. Explicit encoding changes to existing columns require Full schema sync; verify existing data is representable in the new encoding.
- **Bulk copy** needs a transactional table, `allowLoadLocalInfile`, and the server's `local_infile`. Otherwise CL.Data batches multi-row inserts. Warnings from native bulk copy fail and roll back the current chunk.
- **Upserts** match the selected conflict key for updates and insert-ignore. A collision on another unique key fails the insert. Explicit conflict targets must match a mapped primary key or unique index and be present in the insert.
- **Lag probe:** it needs the `REPLICATION CLIENT` privilege. Without it, the lag is unknown and the replica counts as usable. Returned replication channels use the largest reported lag, with MySQL and MariaDB status names supported.
- **MySQL-only operations:**

```csharp
using CL.Data.MySql;
var messages = (await db.MySql.OptimizeTableAsync<Product>()).ValueOrThrow();   // OPTIMIZE TABLE, per-table messages
await db.MySql.AnalyzeTableAsync<Product>();
var check = (await db.MySql.CheckTableAsync<Product>()).ValueOrThrow();
```

### MySQL SQL templates

Use a constant SQL format when a command has fixed text and its scalar arguments change. Put numbered holes such as `{0}` where a parameter belongs, without SQL quotes. Pass each value to `Bind`. Double literal braces as `{{` and `}}`.

```csharp
using CL.Data.MySql;

internal static class TicketSql
{
    [CompileSQL]
    internal const string Title = "SELECT title FROM tickets WHERE tenant_id = {0} AND id = {1}";
}

// Inside a request handler
var plan = TicketSql.Title.Compile();
var rows = await db.SqlQueryAsync<string>(plan.Bind(tenantId, ticketId), ct);
```

In `Libraries/CL.Data.MySql/config.data.mysql.templates.json`, set `"scanOnStartup": true` to compile all marked constant fields in the entry assembly during CodeLogic initialization. The default is `false`. For declarations in class libraries or a host with a different entry assembly, call `MySqlSqlCatalog.Shared.Scan(typeof(TicketSql).Assembly, typeof(OtherQueries).Assembly)` during application initialization. Each scan publishes one frozen snapshot. Reflection discovery in a trimmed application requires preserving the marked fields.

An unmarked constant also supports `.Compile()`. The first call registers its template. Later calls reuse it, and retaining the returned plan skips the catalog lookup. Newly registered templates are immediately readable. The catalog merges them into a new frozen dictionary once the pending set reaches 32 entries or the current frozen size, whichever is larger. Each catalog retains up to 1,024 first-use formats. After that, new formats compile on demand and callers can retain the returned template. Explicit startup registrations remain available independently of this limit. Use `.Compile(catalog)` with an application-owned `MySqlSqlCatalog` for a shorter lifetime.

Supply trusted, fixed SQL at compilation and pass all request values to `Bind`. The catalog holds parameterized command text. Each execution reads current data through the usual raw-SQL routing, transaction and invalidation paths. Server-side preparation follows the connection's existing `prepareStatements` setting.

## PostgreSQL

Pooled connections default to `WhenDirty`; choose `Always` for stricter session isolation.

```json
{ "provider": "postgresql", "host": "pg1", "database": "app", "username": "app", "password": "secret",
  "failoverHosts": ["pg2"],
  "postgreSql": { "defaultSchema": "public", "maxAutoPrepare": 50, "connectionReset": "WhenDirty" } }
```

- **Connection reset:** Npgsql normally resets a pooled connection on every close (`DISCARD ALL` or its equivalent, sent
  with the next command), which is extra server work on every command. With `connectionReset: "WhenDirty"` (the default)
  that reset is skipped and CL.Data resets a connection only when it may carry session state: raw SQL that is not one plain
  query, DML or DDL statement (`SET`, `RESET`, `BEGIN`, `LOCK`, `LISTEN`, `PREPARE`, `DO`, `CALL`, `set_config`, advisory
  locks, temporary tables and anything in `pg_temp`, several statements), connections handed to `WithConnectionAsync`,
  locks not released cleanly and interrupted commands. The reset rolls back an open transaction and runs the statements Npgsql uses when it has
  prepared statements, so auto-prepared statements stay valid. `"Always"` keeps Npgsql's reset; `"Never"` turns resets off.
  The option overrides `No Reset On Close` in `connectionString`. A lookup by key took
  594 µs with the reset and 543 µs without it, against PostgreSQL 18 in Docker Desktop.
  - **Limits:** a function that changes session state from inside a plain `SELECT` (it calls `set_config` or takes a
    session advisory lock itself) can't be seen, and a statement prepared by name with raw `PREPARE` stays prepared on its
    connection (the reset keeps prepared statements; `DEALLOCATE` it yourself). Use `Always` if you rely on either.

- **Pooling:** Npgsql 11 uses regular connection pooling. Remove `postgreSql.multiplexing`, `Multiplexing` and `Write Coalescing Buffer Threshold Bytes` from existing configurations and connection strings. CL.Data accepts and ignores these legacy settings. [Npgsql 11 release notes](https://www.npgsql.org/doc/release-notes/11.0.html)
- **Failover:** `failoverHosts` maps to Npgsql multi-host with `TargetSessionAttributes=primary`.
- **Tables** are qualified with `defaultSchema` unless `[Table(Schema = ...)]` says otherwise.
- **Bulk copy with `KeepIdentity`** advances the owning sequence in the copy transaction when needed. The database role needs permission to alter that sequence.
- **Table hints:** `[PostgresTable(Unlogged = true, FillFactor = 70, Tablespace = "fast")]` shape `CREATE TABLE` (`UNLOGGED`, `WITH (fillfactor = 70)`, `TABLESPACE`). They apply when sync creates the table; existing tables are not altered.
- **Timestamps:** a `DateTime` is stored as `timestamptz`. To use a `timestamp` column (without time zone), declare it: `[PostgresColumn(Type = "timestamp")]` or `[Column(NativeType = "timestamp")]`. CL.Data then stores and compares the UTC clock time. Without the declaration the server converts the value with the session's time zone.
- **Types:** jsonb, uuid, timestamptz and bytea map natively. Unsigned integers use the signed type of their size; give a `uint` that can exceed 2,147,483,647 `[Column(DataType = DataType.BigInt)]`. Other types (inet, interval, arrays, ranges) work through `[PostgresColumn(Type = ...)]`, with values bound as-is. LINQ supports native arrays through `SqlFn.Array.Contains/ContainsAll/ContainedBy/Overlaps/Length` and native ranges through `SqlFn.Range.Contains/ContainsRange/ContainedBy/Overlaps/Adjacent/IsEmpty` and typed PostgreSQL range bounds via `PostgresRange.Lower/Upper`. Map matching CLR arrays and NpgsqlRange values to explicit PostgreSQL types (e.g. `integer[]`, `int4range`); captured arrays/ranges are bound as parameters. Bounds are nullable for empty and unbounded ranges. Other providers reject these SQL functions at translation time.
- **PostgreSQL-only operations:**

```csharp
using CL.Data.PostgreSql;
await using var listener = (await db.Postgres.ListenAsync("orders", n => HandleAsync(n.Payload))).ValueOrThrow();
await db.Postgres.NotifyAsync("orders", "42");
await db.Postgres.VacuumAnalyzeAsync<Product>();   // outside transactions only
```

`ListenAsync` holds a dedicated connection until you dispose the listener; repeated disposal is safe, and the handler may dispose it too. A lost connection (failover, restart) ends the listener: pass `onConnectionLost` to be told, then dispose it and listen again. Failed listener setup or cleanup clears the affected connection pool so another caller cannot receive its notifications. `NotifyAsync` and `VacuumAnalyzeAsync` always run on
the primary and are never retried once sent (as are the MySQL and SQL Server maintenance operations).

## SQL Server

Native bulk copy preserves explicit NULL values in columns with defaults.

SqlClient 8 shares the connection timeout across pool acquisition and login. To restore separate timeouts, set the `Switch.Microsoft.Data.SqlClient.UseOverallConnectTimeoutForPoolWait` AppContext switch to `false` before using the driver. [SqlClient 8 release notes](https://github.com/dotnet/SqlClient/releases/tag/v8.0.0)

```json
{ "provider": "sqlserver", "host": "sql1", "database": "app", "username": "app", "password": "secret",
  "sqlServer": { "authentication": "SqlPassword", "encrypt": true, "trustServerCertificate": false,
                 "multiSubnetFailover": true, "failoverPartner": null, "applicationName": "my-app" } }
```

- **Authentication:** `SqlPassword`, `Integrated`, `EntraDefault`, `EntraManagedIdentity` or `EntraServicePrincipal`.
- **TLS:** `Encrypt` and `TrustServerCertificate` written in a connection string win over the option defaults (encrypted by default). `Require`, `VerifyCA` and `VerifyFull` enforce encryption; verification modes also turn off trusting unvalidated certificates (both validate the host, since SqlClient has no separate CA-only mode). `Require` preserves any configured certificate validation, and these modes preserve `Encrypt=Strict`. `sslCaCertificatePath` is rejected: SqlClient trusts the machine's certificate store only, so install the CA there, or pin the server certificate with `Server Certificate=<path>` in the connection string.
- **Replicas** are reached with `ApplicationIntent=ReadOnly` (an availability group listener). The lag probe needs `VIEW SERVER STATE`.
- **Storage:** JSON columns are `nvarchar(max)` with `CHECK (ISJSON(col) = 1)`. `rowversion` concurrency tokens are native. Explicit identity values are inserted with `IDENTITY_INSERT`. `[SqlServerTable(FileGroup = "FG1", DataCompression = "PAGE")]` adds `ON [FG1] WITH (DATA_COMPRESSION = PAGE)` when sync creates the table. `[SqlServerColumn(Sparse = true)]` creates sparse nullable columns; explicit `Sparse = false` removes sparse storage. Existing storage changes require Full schema sync; omitting the hint leaves it unmanaged. Sparse columns cannot have identity or default constraints.
- **Tables with triggers:** SQL Server refuses `OUTPUT` on them, so CL.Data reads generated values (identity, `rowversion`) with a query after the statement, in the same round trip. It learns this from the first refused statement per table and `Database`; that statement did not run. A trigger that replaces the insert (`INSTEAD OF INSERT`) hides the new identity from CL.Data. In raw SQL use `OUTPUT ... INTO`; plain `OUTPUT` returns `data.returning_refused`.
- **SQL Server-only operations:**

```csharp
using CL.Data.SqlServer;
await db.SqlServer.UpdateStatisticsAsync<Product>(fullScan: true);
```

## SQLite

Schema sync rebuilds the table from its introspected definition and approved changes, preserving native CHECK constraints, generated columns, collations, triggers and partial/expression/collated indexes. Unsupported rename/drop operations affecting native dependencies return `data.unsupported`; use explicit SQLite migrations for those changes. Rebuild DDL requires live catalog metadata, which survives `TableSchema` record copies but is never serialized. For complete native-schema backups use `db.Backup.SnapshotAsync` rather than the portable logical backup format.

```json
{ "provider": "sqlite", "database": "data/app.db",
  "sqlite": { "journalMode": "Wal", "synchronous": "Normal", "busyTimeoutMs": 5000, "foreignKeys": true, "createFile": true } }
```

`readOnly` and `createFile` also apply when the file is named in `connectionString`: `readOnly: true` always opens read-only, otherwise a `Mode` written in the connection string wins, otherwise `createFile` decides.

- **Connections:** the PRAGMAs (`foreign_keys`, `synchronous`, `busy_timeout`) are applied once to every pooled native connection, not on every open, which saves about 3 µs and 1 KB per command. Actual temporary object creation and other potentially session-changing operations retire the pooled connections (ordinary `temp` column names do not) so new connections receive the configured pragmas: after a raw `PRAGMA` (or any raw SQL that is not one plain query, DML or DDL statement), after `WithConnectionAsync`, after a schema sync and after an interrupted command. Read a pragma with `SELECT * FROM pragma_foreign_keys`. With `pooling: false` every open applies them. `:memory:` databases (including `Data Source=:memory:` in a connection string) use a shared cache and stay alive between opens, even with pooling disabled. Journal mode is initialized independently of cached session pragmas.
- **Storage:** decimals have NUMERIC affinity, dates are UTC ISO-8601 text, and GUIDs are 16-byte BLOBs. A `TimeSpan` is text, which does not sort by length: CL.Data's queries order and compare it with a collation it registers on its connections. Use `COLLATE cl_duration` in raw SQL, and don't put it in a table or index, which other programs could then not use.
- **Emulated behaviour:**
  - Row locks are emulated with `BEGIN IMMEDIATE`.
  - Schema changes SQLite can't `ALTER` rebuild the table, with foreign keys checked afterwards.
  - `db.Backup` can make a consistent copy with `VACUUM INTO`.
- **Full-text search:** create an FTS5 virtual table via an explicit migration and map its searchable columns. Use `SqlFn.FullText.Match(x.Body, terms)` with bound terms. Do not schema-sync the virtual table.
- **No replicas:** a configuration with replicas is rejected.
- **No advisory locks:** `AcquireLockAsync` returns `data.unsupported`, and schema sync, migrations and seeds run without a lock. Run them from one process at a time.

## Writing a provider

A provider derives from `CL.Data.Providers.DataProvider` and supplies:
- **Required:** a dialect (`SqlDialect`), a type mapper, an error classifier, a connection-string builder and a data source.
- **Optional:** schema introspection, DDL generation, advisory locks, bulk copy (`BulkCopier`), explain (`QueryExplainer`), a replica probe (`ReplicaProbe`) and database admin.

To make it available, register it with `DataProviderRegistry.Register(...)`, or ship a small `ILibrary` that registers it during Configure and declares `Dependencies = [LibraryDependency.Required("CL.Data")]`. Then run the conformance suites (`tests/Data.Conformance`) against it.

## Rotating credentials

```csharp
var options = new DatabaseOptions
{
    PasswordProvider = ct => vault.GetSecretAsync("db-password", ct),
    PasswordRefreshInterval = TimeSpan.FromMinutes(5),
};
```

The password comes from the callback instead of the configuration: a vault, a rotated secret, or a cloud access token
used as the password (Amazon RDS IAM, Azure Database for PostgreSQL and MySQL). It is asked for before the first
connection, again once it is older than the refresh interval, and at once when a new connection is refused. A changed
password gets a fresh pool; sessions that are open keep running. MySQL, PostgreSQL and SQL Server; SQLite returns
`data.unsupported`. SQL Server signs in with Entra through its own `authentication` setting.

## Constraint details

```csharp
if (result.Error is { Code: DataErrors.DuplicateKeyCode } error && DataErrors.ConstraintOf(error) is { } constraint)
    Console.WriteLine($"{constraint.Name} on {constraint.Table} ({string.Join(", ", constraint.Columns)})");
```

`data.duplicate_key`, `data.foreign_key_violation` and `data.constraint_violation` carry what the database says about
the constraint, so `Name`, `Table` and `Columns` can each be empty:

| Database | Reported |
|---|---|
| PostgreSQL | name and table; a column when the server sends one |
| MySQL | duplicate key: name and table; foreign key: name and column; `CHECK`: name; `NOT NULL`: column |
| SQL Server | duplicate key: name and table; foreign key and `CHECK`: name; `NOT NULL`: table and column |
| SQLite | unique and `NOT NULL`: table and columns; `CHECK`: name; foreign key: nothing |
