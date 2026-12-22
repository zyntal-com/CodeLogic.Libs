# Changelog

## 5.0 stored types locked

Column types and stored values are now a contract: see CodeLogic.Data.

### Fixed

- **`data.value_out_of_range` instead of `data.provider_error`** for NaN.

## 5.0 new features: safer writes, signed cursors, backup integrity

- **A `Contains` list of more than 16,383 whole numbers or strings** is sent as one JSON parameter (`json_each`).
- **`[Index(Filter = ...)]`** creates a partial index; `FullText = true` is `data.unsupported`.
- **Constraint errors name the columns** (and the CHECK constraint).
- `DatabaseOptions.PasswordProvider` and write tokens are `data.unsupported`.

## 5.0 integrity and correctness fixes

- **A `ulong` above 9,223,372,036,854,775,807 is refused with `data.value_out_of_range`.** It was stored as a negative number and the row could not be read again.
- **`UpsertManyAsync` of more than about a thousand `[TenantKey]` rows** works ("expression tree is too large").
- **`%` on `decimal` and `double`** keeps the fraction.
- **Snapshots are created for their owner only** (0600).
- Other fixes (lost updates with `byte[]` tokens, `WhereNotIn`, wide integer arithmetic): see CodeLogic.Data.

## 5.0 audit round 6

- **`TimeSpan` columns sort and compare by duration.** They are stored as text, so `1.00:00:00` came before `12:00:00` in `OrderBy`, `<`, `>`, `MIN`, `MAX` and cursor paging. Stored values do not change. Queries use a collation that CL.Data registers on its connections; raw SQL can use it as `COLLATE cl_duration`.
- **New required date, time and duration columns can be read for existing rows.** They got an empty text, which failed with a `FormatException`. Columns already added this way need their empty values replaced once.
- **Schema sync can drop or rename a column that has a `COLLATE` clause.**
- Other fixes (concurrent start, batches, unsigned decrements): see CodeLogic.Data.

## 5.0 dependency updates (December 2026)

- Upgrade Microsoft.Data.Sqlite from 11.0.0 to 11.0.1.

## 5.0 audit round 5

- **Logical backups read one snapshot** in a deferred transaction, which does not take the writer lock.
- Other fixes (unit of work, deletes with a null concurrency token, seeds): see CodeLogic.Data.

## 5.0 SQLite seeding, foreign keys and JSON

- Concurrent seed runners recheck the version inside the write transaction. Logical restores preserve independent foreign keys on the same column. JSON containment compares typed fragments, including arrays and object subsets.

## 5.0 backup and query fixes

- Logical backup and restore reject indexes the manifest cannot preserve. UTC time buckets round down for timestamps before 1970.

## 5.0 audit fixes

- Database administration preserves same-named disk files when the configured database uses named memory storage.

## 5.0 follow-up fixes

### Fixed

- **A NOT NULL Guid column added by schema sync gives existing rows the empty Guid.** The implicit default was an empty text, which could not be read back as a Guid (`FormatException` on every row that existed before). Columns already added this way need their rows updated to a 16-byte value by hand.

## 5.0 correctness update

### Fixed

- **A captured decimal compares as a number.** Decimals were bound as text, which is larger than every number when compared with a computed value or an aggregate: `Where(p => p.Price * p.Stock > limit)` and `Having(g => g.Sum(...) > min)` never matched. A decimal is now bound as INTEGER or REAL when that keeps its value exactly; columns with an explicit native type keep the text binding.
- **`.Date` and `SqlFn.BucketUtc` compare with a bound date.** `Where(o => o.CreatedAt.Date == day)` never matched, because `date()` gives `2026-12-04` and the parameter is `2026-12-04 00:00:00`.
- Decimal division is fractional even when both stored values are whole numbers (SQLite stores 7.00 as the integer 7).
- **Restoring a parent table no longer deletes or nulls the rows that reference it** (see CodeLogic.Data).
- **A table rebuild keeps the `AUTOINCREMENT` high-water mark,** so the id of a deleted row is not handed out again. Backups record it too.
- **`readOnly` and `createFile` apply to a file named in the connection string.** `connectionString: "Data Source=app.db"` with `readOnly: true` opened read-write. `readOnly: true` always wins; otherwise a `Mode` written in the connection string wins; otherwise `createFile` decides.
- `journalMode: Truncate` and `Memory` are set on every connection (they do not outlive the connection that set them, so later pooled connections ran in the default mode).

- **Schema sync works again for an indexed column with `[SqliteColumn(Collation = ...)]`** (regression in 5.0.125). An index inherits its column's collation, and introspection took that for a hand-written collated index, hid it from the model and then refused to create it: every sync after the first returned `data.unsupported`. Only an index whose own definition contains `COLLATE` is treated as native now.

## 5.0 schema and diagnostics update

### Added

- `SqlFn.FullText.Match(column, terms)` works on FTS5 virtual tables (`MATCH`, terms bound as a parameter). Create the virtual table in a migration; schema sync does not manage virtual tables.

### Changed

- **Table rebuilds keep native schema objects.** CHECK constraints, generated columns, collation clauses, triggers and partial, expression and collated indexes are read from the live catalog and recreated when schema sync or a migration rebuilds a table; before, a rebuild dropped them. A rename or drop of a column they depend on returns `data.unsupported`: make that change in an explicit migration.
- **Breaking for direct DDL generator use:** `Ddl.Generate` and `SqliteDdlGenerator.Rebuild` need a `TableSchema` that came from introspection for changes that rebuild the table (alter or drop column, add or drop foreign key) and throw `SqlRenderException` otherwise. Schema sync and `IMigrationContext.ApplyAsync` read the table themselves.
- **Error details carry the SQLite error code instead of the driver message.** `includeSensitiveErrorDetails: true` on the connection adds the raw driver text.
- After an operation that may change session state (raw `PRAGMA`, several statements, `CREATE TEMP ...`, `WithConnectionAsync`), the pooled connections are retired, so temporary objects and attached databases do not reach the next user. Ordinary queries keep the pooled fast path.
- Unique indexes with covering columns keep their declared key (see CodeLogic.Data). Existing widened indexes are replaced at Additive or Full sync.

### Performance

- Reading a table's schema takes one catalog query less.

### Fixed

- An in-memory database given as `Data Source=:memory:` in the connection string stays alive between opens, also with pooling disabled.
- The journal mode is applied reliably, also when a pooled connection was initialized by another data source, and is not set on read-only connections.
- An invalid database path is a validation error instead of an exception; the parent directory is also created with default options.
- Introspection resolves a `REFERENCES table` without columns to the referenced primary key, finds tables case-insensitively and reads only the main database's catalog.

## 5.0 maintenance update

### Fixed

- Preserve columns, indexes and foreign keys that the schema sync plan leaves pending when an approved change rebuilds the table.

## 5.0 (2026-11-10)

### Added

- New package: the SQLite provider for CodeLogic.Data (CL.Data), built on Microsoft.Data.Sqlite. Part of the CL.Data
  database framework that replaces CL.SQLite in the CodeLogic 5 line. Targets .NET 11 and CodeLogic 5.
- File snapshots through VACUUM INTO.

### Changed

- `Microsoft.Data.Sqlite` 11.0.0 (the released version; the previews used RC3).

- **Connection pragmas once per pooled connection (behaviour change):** `foreign_keys`, `synchronous` and `busy_timeout` are applied when a pooled native connection is new, not on every open, which cost about 3 µs and 1 KB per command. A key lookup takes 10.4 µs and 2.5 KB instead of 14.4 µs and 3.9 KB (raw ADO.NET: 7.7 µs, 1.7 KB). A connection that may have changed them gets them again at its next open: after raw SQL that is not one plain query, DML or DDL statement (a `PRAGMA`, `ATTACH`, several statements), after `WithConnectionAsync`, after a schema sync and after an interrupted command. Two databases on one file keep their own settings. With `pooling: false` every open applies them. The `cl.data.session.resets` metric counts the marked connections.

### Fixed

- The schema introspector always reads the primary.

### Documentation

- The README says when the pragmas apply: busy timeout, foreign keys and synchronous mode once per pooled native connection (and again after anything that may have changed them), WAL once per database file.
