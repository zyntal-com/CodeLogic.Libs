# Changelog

## 5.0 stored types locked

Column types and stored values are now a contract: see CodeLogic.Data.

### Fixed

- **Filters on a `float` column find their rows.** `x.Ratio == 0.1f` missed a stored 0.1, also in `Contains`.
- **Filters on a JSON column compare the document.** A JSON column was never equal to a text.
- **Bulk copy rounds a `decimal` to the column's scale, like an insert.** With `AllowLoadLocalInfile`, more digits failed the whole copy.
- **`data.value_out_of_range` instead of `data.provider_error`** for a `TimeSpan` beyond 838:59:59, and for NaN and infinity.
- A `char` that holds a space can be read.

## 5.0 upserts without gap locks

### Fixed

- **`InsertIgnoreAsync` and the upserts no longer deadlock on new keys.** They looked for the key first (`UPDATE`, `SELECT ... FOR UPDATE`), and InnoDB locks the gap a missing key would go into. Two transactions adding different keys to the same gap then deadlocked when they inserted, and under load all three attempts could lose (`data.deadlock`). Each row is now inserted first with a no-op `ON DUPLICATE KEY UPDATE`, which locks no gap; the row with the planned key is updated only when that insert wrote nothing. A collision on another unique index still fails with `data.duplicate_key`.
- **Kept as before:** an upsert into a table whose generated identity is narrower than 64 bits (`int`, `short`) still looks for the row first, because an attempted insert uses up an identity value also when it ends as a duplicate. Such upserts can still deadlock on new keys and run again. Use a `long` identity, or a key without a generated identity, where many new keys arrive at once.

### Behaviour changes

- With a `long` identity, an upsert or insert-ignore that finds its row skips one identity value, as `ON DUPLICATE KEY UPDATE` does.
- Insert and update triggers both run for a row that already exists (the update sets a column to itself).
- An upsert binds each row three times (was twice), so `UpsertManyAsync` puts fewer rows into one statement.

## 5.0 new features: safer writes, signed cursors, backup integrity

- **Restore loads into staging tables and swaps them in atomically** (`RENAME TABLE`): a restore that fails while loading leaves the live tables untouched.
- **`[Index(FullText = true)]`** creates a `FULLTEXT` index; `[Index(Filter = ...)]` is `data.unsupported` (MySQL has no partial indexes).
- **A `Contains` list of more than 32,767 whole numbers** is sent as one JSON parameter (`JSON_TABLE`).
- **Constraint errors name the constraint and columns** (1062, 1451, 1452, 3819, 1048, 1364).
- **`data.pool_exhausted`** when no pooled connection comes free.
- **Write tokens** (`GetWriteTokenAsync` / `ReadAfter`) use the GTID set; with GTID mode off they are `data.unsupported`.
- **`DatabaseOptions.PasswordProvider`** is supported.

## 5.0 integrity and correctness fixes

- **Schema sync no longer drops FULLTEXT, SPATIAL, prefix and expression indexes.** They are not part of the model, so sync at `Additive` or `Full` removed them as undeclared indexes.
- **`data.value_out_of_range`** for errors 1406, 1264, 1265 and 1690 (strict mode); MariaDB check constraints (4025) are `data.constraint_violation`; `max_execution_time` (3024, MariaDB 1969) is `data.timeout`; a read-only server (1836) is `data.unavailable`.
- **A deadlock ends the transaction:** later commands return `data.transaction_aborted` instead of failing on the rolled-back connection.
- **An empty user name or password field no longer erases the connection string's.**
- Self-referencing tables in restores, captured group keys and other fixes: see CodeLogic.Data.

## 5.0 audit round 6

- **A `byte` is stored as `TINYINT UNSIGNED`.** It was a signed `TINYINT`, so values above 127 failed. This also applies to enums based on `byte`. Existing columns show up as a difference: schema sync changes them at the Full level and reports them as pending below it. To do it yourself: `ALTER TABLE t MODIFY COLUMN c TINYINT UNSIGNED NOT NULL`.
- Foreign-key cycles between new tables, retyped required columns and other fixes: see CodeLogic.Data.

## 5.0 audit round 5

- **Schema sync keeps a column's default and comment when it changes the column.** `MODIFY COLUMN` restates the whole definition, so widening a column dropped a `DEFAULT` or `COMMENT` that only the database declares. A default is kept when it is still valid for the new type.
- **`[Column(Comment = ...)]` is written** when sync creates, adds or changes a column, and a restored backup has its column comments again. Comments alone are not compared, so existing columns are not altered for them.
- **ENUM and SET members keep their case and spaces.** `enum('Active','On Hold')` was created as `enum('active','onhold')`. Columns created this way show up as a difference, because their members differ.
- **`WithConnectionAsync` with `prepareStatements` takes 3.2 ms instead of 6.5 ms.** The connection pool is cleared afterwards only when the callback prepared a statement.
- A changed collation, consistent backups and other fixes: see CodeLogic.Data.

## 5.0 MySQL index and schema checks

- Logical backup and restore require ordinary B-tree indexes. Tables with FULLTEXT, SPATIAL or other unsupported index types require a native backup. Changes in numeric signedness require Full schema sync.

## 5.0 backup and query fixes

- Insert-ignore honors the selected conflict key and reports collisions on other unique indexes. Logical backup and restore reject functional indexes.
- First-use registration retains up to 1,024 formats per catalog. Additional formats still compile, and explicit scans remain available.

## 5.0 SQL templates

- Added opt-in startup discovery of `[CompileSQL]` constant strings and per-template `.Compile()` registration. Both reuse parameterized command text through the existing CL.Data execution pipeline.

## 5.0 audit fixes

- Logical backup and restore detect prefix indexes before replacing a table. Backups with unsupported defaults fail before export.

## 5.0 ORM and cluster recovery

- Added native writer authority and replica checkpoint probes for opt-in cluster routing.

## 5.0 follow-up fixes

### Fixed

- **`ON UPDATE CURRENT_TIMESTAMP` is kept.** Introspection reads it (`ColumnSchema.OnUpdateSql`), so a restored table has it again, and schema sync no longer removes it when it restates the column for another change (`MODIFY COLUMN`). Backups made before this do not contain it.

## 5.0 correctness update

### Fixed

- **Multi-row inserts write back the right identities when `auto_increment_increment` is above 1** (Galera, group replication multi-primary). `InsertManyAsync` of three rows that got 10, 13 and 16 gave the entities 10, 11 and 12. The session's step is read in the same round trip as the INSERT.
- **Integer division uses `DIV`.** `x.Stock / 2 == 3` was written with `/`, which is decimal division in MySQL (7 / 2 is 3.5), so the row was missed.
- **`SqlFn.BucketUtc` no longer depends on the session time zone** (`UNIX_TIMESTAMP` and `FROM_UNIXTIME` read the stored UTC value in the session's zone).
- `Math.Round` and `SqlFn.Round` of a `double` round the exact decimal value; MySQL rounds DOUBLE midpoints as the platform's C library does.
- **A table with string defaults can be backed up and restored.** MySQL reports `DEFAULT ''` as an empty value, which became `DEFAULT ,` in the restored `CREATE TABLE` (after the tables had been dropped); other string and date defaults were refused. Introspection now reports defaults as SQL (`ColumnSchema.DefaultSql` is `'a'`, not `a`). MariaDB already did.
- A replica with its own `connectionString` connects to that server, not to the primary (see CodeLogic.Data).
- MariaDB `/*M! ... */` executable comments count as "may change the session".

### Changed

- Restore parses every row before it drops anything and drops the backed-up tables in one atomic statement (see CodeLogic.Data).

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
