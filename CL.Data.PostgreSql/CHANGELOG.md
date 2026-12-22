# Changelog

## 5.0 stored types locked

Column types and stored values are now a contract: see CodeLogic.Data.

### Fixed

- **Filters on fixed-length text (`char(n)`) find their rows** when the value ends in spaces, including a `char` that is a space.

## 5.0 new features: safer writes, signed cursors, backup integrity

- **`DataTransaction.StatementSavepoints`**: a failed statement no longer ends the transaction.
- **A `Contains` list of more than 32,767 whole numbers, strings or GUIDs** is sent as one array (`= ANY(@p)`).
- **`[Index(Filter = ...)]`** creates a partial index; `FullText = true` is `data.unsupported` (create a GIN index with SQL).
- **Constraint errors name the constraint, table and column** from the server's own error fields.
- **Write tokens** (`GetWriteTokenAsync` / `ReadAfter`) use the WAL position.
- **`data.pool_exhausted`** and **`DatabaseOptions.PasswordProvider`** are supported.

## 5.0 integrity and correctness fixes

- **A transaction is not reported as committed after one of its statements failed.** PostgreSQL answers `ROLLBACK` to that `COMMIT`; CL.Data returns `data.transaction_aborted` for the commit and for every command after the failure. Roll back to a savepoint to continue.
- **Schema sync no longer fails or drops things on indexes it cannot describe:** partial, expression, GIN/GiST/BRIN/hash and invalid indexes are ignored, and the index of a `UNIQUE` or exclusion constraint is never dropped (`DROP INDEX` failed with 2BP01 on every start).
- **`data.value_out_of_range`** for SQLSTATE 22001, 22003 and 22008. 23001 is `data.foreign_key_violation`; any other class 23 state is `data.constraint_violation`.
- **A captured value in a `GroupBy` key** and **`%` on `double`** work.
- **An empty user name or password field no longer erases the connection string's.**
- Self-referencing tables in restores and other fixes: see CodeLogic.Data.

## 5.0 audit round 6

- **Restoring a backup keeps `timestamp` values** when the session's time zone is not UTC. They were shifted by its offset. Existing backups hold the right values and restore correctly now.
- **Restoring a table whose identity values are all below 1 works.** Setting the sequence failed.
- **A `ListenAsync` handler may dispose its own listener.** It waited for itself forever.
- **`uint`, `ushort`, `ulong` and `sbyte` values can be written,** also in bulk. Npgsql refuses these types. Columns keep their signed types, so `uint` values above 2,147,483,647 need `[Column(DataType = DataType.BigInt)]`.
- **Collations such as `en_US.utf8` and `C` are quoted** when a column is created.
- **New required `interval`, `json` and range columns** get a valid value for existing rows.
- Serializable conflicts at commit, repeated keys in `UpsertManyAsync`, foreign-key cycles and other fixes: see CodeLogic.Data.

## 5.0 audit round 5

- **Values of `timestamp` columns do not depend on the session's time zone.** For a column declared as `timestamp` (without time zone) through `NativeType` or `[PostgresColumn(Type = ...)]`, the value was sent as `timestamptz` and shifted by the server when the session is not in UTC; bulk copy failed. The UTC clock time is now stored and compared. **Rows written earlier from a session in another time zone hold shifted values and need a manual correction.**
- **XML columns can be written,** also when declared through `[PostgresColumn(Type = "xml")]`.
- Enums in interpolated SQL, `ForUpdate()` with aggregates or `Distinct`, `Skip().Select().Distinct()` and an explicit `[UpdatedBy]` no longer fail: see CodeLogic.Data.
- `"pg_temp"` with quotes and `$_$` tags are recognised when CL.Data decides whether raw SQL may leave session state behind.

## 5.0 PostgreSQL backup and restore

- Logical backup and restore preserve UNLOGGED tables, fillfactor and named tablespaces.

## 5.0 backup and query fixes

- Logical backup and restore reject expression indexes before export or replacement.

## 5.0 audit fixes

- Logical backup and restore detect row security policies and partial indexes before replacing a table.

## 5.0 ORM and cluster recovery

- A verified writer now reports `data.commit_unconfirmed` if PostgreSQL cancels the synchronous commit wait after committing locally. The report is cleared once returned, so later commands on the same session run normally, and a wrapped connection no longer throws `InvalidCastException`.
- Added native writer authority and replica checkpoint probes for opt-in cluster routing.

## 5.0 restore, transaction and paging fixes

### Fixed

- **Dropping a database clears only the pools connected to that database on that server.** The lookup matched the database name alone, so a database of the same name on another host lost its idle connections too, and `NpgsqlConnection.ClearAllPools()` cleared every other Npgsql pool in the process.
- A native bulk copy (`COPY`) on a transaction that was already committed or rolled back is refused instead of running outside it (see CodeLogic.Data).

## 5.0 correctness update

### Fixed

- **A discarded session really leaves the pool.** `NpgsqlConnection.ClearPool` does nothing for connections of an `NpgsqlDataSource`, so after a failed session reset the connection went back to the pool with its role, `search_path`, temporary tables, advisory locks or `LISTEN` registrations. The provider now clears the pool of the data source the connection came from; the listener and `DROP DATABASE` paths do the same.
- **Date parts (`.Year`, `.Month`, `.Day`, `.Hour`, `.Minute`, `.Second`, `.DayOfWeek`) are UTC,** whatever the session's `TimeZone`. `.Date` is midnight UTC as a `timestamptz`, so it compares correctly with a bound date in any session time zone.
- `Math.Round` works on `double precision` columns and rounds midpoints to even, as in .NET (see CodeLogic.Data).
- **Tables with `jsonb`, `json`, `xml`, array, range, `inet`, `interval` or enum columns can be backed up and restored.** These values are written in PostgreSQL's text form and cast back to the column's type; before, `jsonb` failed with SQLSTATE 42804 and arrays were written as `System.Int32[]`.
- **The replica probe reports a standby that lost its primary as broken.** A standby whose WAL receiver is down has replayed everything it received and showed a lag of 0. A standby that has replayed nothing since it started reports an unknown lag instead of 0.
- A replica with its own `connectionString` connects to that server, not to the primary (see CodeLogic.Data).
- Nested block comments are lexed as PostgreSQL does, so a statement hidden behind `/* /* */ ' */` no longer counts as session-neutral.

### Added

- `db.Postgres.ListenAsync(channel, handler, ct, onConnectionLost)`: the callback runs once when the listener's connection is lost (failover, restart, terminated backend), so the application can listen again. Before, the listener ended silently.

## 5.0 schema and diagnostics update

### Added

- **Native arrays and ranges in LINQ:** `SqlFn.Array.Contains`, `ContainsAll`, `ContainedBy`, `Overlaps`, `Length` and `SqlFn.Range.Contains`, `ContainsRange`, `ContainedBy`, `Overlaps`, `Adjacent`, `IsEmpty`, plus the typed `PostgresRange.Lower` / `PostgresRange.Upper` for `NpgsqlRange<T>`, translate to PostgreSQL's array and range functions and operators. Captured arrays and ranges are bound parameters and work in compiled queries.

### Changed

- **Error details carry the SQLSTATE and the constraint name instead of the server message**, which can contain row values. `includeSensitiveErrorDetails: true` on the connection adds the raw driver text and turns on Npgsql's `Include Error Detail`.

### Performance

- Reading a table's schema takes one catalog round trip less.

### Fixed

- A translated `.Second` truncates fractional seconds instead of rounding them (59.7 seconds was 60).
- Introspection recognizes tables without columns and no longer counts `INCLUDE` columns as part of the primary key.
- Disposing a notification listener more than once, also concurrently, is safe. When `LISTEN` or `UNLISTEN` fails, the pool is cleared so that no other caller gets a session that still listens.

## 5.0 dependency refresh

- Upgrade Npgsql from 10.0.3 to 11.0.0. Npgsql 11 removes multiplexing. Legacy `postgreSql.multiplexing` and connection-string multiplexing settings are accepted for configuration compatibility and are ignored. Existing connections use regular pooling.

## 5.0 maintenance update

### Fixed

- Advance identity sequences transactionally after bulk copy with `KeepIdentity`. The database role needs permission to alter a sequence when it must advance.
- Follow PostgreSQL's NULL ordering when seeking a cursor page.

## 5.0 (2026-11-10)

### Changed

- **No reset on every close (behaviour change):** the pool runs with Npgsql's `No Reset On Close`, and CL.Data resets a connection before it returns to the pool only when it may carry session state: a `ROLLBACK`, then the statements Npgsql uses when it has prepared statements (`CLOSE ALL`, `SET SESSION AUTHORIZATION DEFAULT`, `RESET ALL`, `UNLISTEN *`, `pg_advisory_unlock_all()`, `DISCARD SEQUENCES`, `DISCARD TEMP`), so auto-prepared statements stay valid. A CL.Data lookup by key against PostgreSQL 18 in Docker Desktop: 639 µs → 550 µs (8.3 KB → 4.8 KB with the lean execution changes).
- `ListenAsync`'s listener runs `UNLISTEN *` before its connection goes back to the pool.

### Added

- `PostgreSqlOptions.ConnectionReset` (`WhenDirty` default, `Always`, `Never`; overrides `No Reset On Close` in the connection string; ignored with multiplexing) and `PostgreSqlDataProvider.MayChangeSession` (PostgreSQL lexing; `@` is an operator, not a variable).

- New package: the PostgreSQL provider for CodeLogic.Data (CL.Data), built on Npgsql. Part of the CL.Data database
  framework that replaces CL.PostgreSQL in the CodeLogic 5 line. Targets .NET 11 and CodeLogic 5.
- Restores move identity sequences past the restored values (setval).

### Fixed

- **Objects in `pg_temp` count as session state:** `CREATE TABLE pg_temp.x (...)` creates a temporary table without the `TEMP` keyword; with `connectionReset: "WhenDirty"` its connection went back to the pool without a reset.

- `NotifyAsync` (`pg_notify`) and `VacuumAnalyzeAsync` run on the primary as a side effect (`SqlIntent.SideEffect`). Before, they went through the read path: a notification could be sent on a replica (where it fails) or sent twice after a transient error.
- The schema introspector always reads the primary.
- `[PostgresTable]` hints are applied when a table is created: `Unlogged` gives `CREATE UNLOGGED TABLE`, `FillFactor` gives `WITH (fillfactor = n)`, `Tablespace` gives `TABLESPACE`. Before, they were ignored.
