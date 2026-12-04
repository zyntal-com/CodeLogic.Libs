# Changelog

## 5.0 schema and diagnostics update

### Added

- `[MySqlColumn(Charset = ...)]` creates the column with that `CHARACTER SET` and is compared with the database. Changing the character set of an existing column needs Full schema sync; check first that the stored values exist in the new character set. Other alterations of a text column keep its existing character set and collation.
- `db.MySql.CheckTableAsync<T>()` runs `CHECK TABLE` on the primary.
- Introspection reports a table's row format and each column's character set.
- Entities whose only column is a generated identity can be inserted (`INSERT INTO t () VALUES ()`).

### Changed

- **Error details carry the MySQL error number, SQLSTATE and driver error name instead of the server message**, which can contain row values. Client-side failures (no server error number) say so. `includeSensitiveErrorDetails: true` on the connection adds the raw driver text.
- Character set, collation, engine and row-format options must be plain names (ASCII letters, digits, underscores); anything else is a validation error.
- Unique indexes with covering columns keep their declared key (see CodeLogic.Data). Existing widened indexes are replaced at Additive or Full sync.

### Performance

- Reading a table's schema and listing tables take one catalog round trip less.

### Fixed

- A native bulk-copy chunk is rolled back to its savepoint when local-infile turns out to be disabled, before the batched fallback runs.
- New required `json` and `time` columns get a valid implicit default (`'{}'`, `'00:00:00'`).
- The replica probe understands MariaDB's status fields, counts a replica with stopped or connecting replication threads as broken, and uses the largest lag when several channels are reported.

## 5.0 dependency refresh

- Upgrade MySqlConnector from 2.6.2 to 3.0.0.
- Retire pooled sessions after a caller could prepare statements, or after a failed reset, so stale driver handles cannot reach the next caller.

## 5.0 maintenance update

### Fixed

- Match the selected key when updating during an upsert and report collisions on other unique keys. Explicit update targets must match a mapped primary key or unique index.
- Roll back native bulk-copy chunks when MySQL reports warnings, including within caller transactions. Nontransactional tables use batched inserts.

## 5.0 (2026-11-10)

### Breaking

- `MySqlOptions.ConnectionReset` is a `ConnectionResetMode` (was `MySqlConnectionReset`); configuration values are unchanged.

### Changed

- **No reset round trip on every open (behaviour change):** the pool runs with MySqlConnector's `ConnectionReset=false`, and CL.Data resets a connection (`COM_RESET_CONNECTION`, then `SET NAMES utf8mb4` and the database restored) before it returns to the pool only when it may carry session state. Generated queries and writes skip the reset, which halves point-lookup latency against a remote server (get by key against MySQL in Docker Desktop: 1,166 µs → 622 µs, and about 2 KB less allocated per call). Statements that user code prepared through `WithConnectionAsync` keep working: the driver then runs its full reset at the next open.

### Added

- `MySqlOptions.ConnectionReset` (`WhenDirty` default, `Always`, `Never`; overrides a `ConnectionReset` key in the connection string) and `MySqlOptions.ConnectionIdleTimeoutSeconds` (default 180).
- `MySqlDataProvider.MayChangeSession`: the raw-SQL rules (neutral: one `SELECT`/`WITH`/`VALUES`/`TABLE`/`SHOW`/`EXPLAIN`/`DESCRIBE`/`INSERT`/`REPLACE`/`UPDATE`/`DELETE` or DDL statement without user variables, `GET_LOCK`, `TEMPORARY`, `LAST_INSERT_ID`, `SQL_LOG_BIN` or executable comments).

- New package: the MySQL and MariaDB provider for CodeLogic.Data (CL.Data), built on MySqlConnector. Part of the CL.Data
  database framework that replaces CL.MySQL2 in the CodeLogic 5 line. Targets .NET 11 and CodeLogic 5.
- `MySqlDatabaseAdmin` (information_schema.SCHEMATA; CREATE DATABASE with the connection charset/collation); batched deletes with DELETE ... LIMIT.

### Fixed

- The package depends on CodeLogic `[5.0.35-preview, 6.0.0)`; the old `[5.0.0-preview, 6.0.0)` floor let NuGet pick the unsigned 5.0.28-preview (CS0012).
- `OptimizeTableAsync` and `AnalyzeTableAsync` run on the primary as a side effect (`SqlIntent.SideEffect`). Before, they went through the read path and could be sent to a replica or retried.
- The schema introspector always reads the primary.
