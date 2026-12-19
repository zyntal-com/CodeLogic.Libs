# CL.Data audit, round 7

Scope: `CL.Data`, the four providers, the generator, design and tools packages. Date: December 2026.

## How it was done

- Six independent code reviews (query translation, writes and tenancy, transactions and resilience, schema and backup,
  caching and replicas, providers and error mapping).
- A scenario harness run against real servers: MySQL 8.4, PostgreSQL 18, SQL Server 2019 and SQLite. It covers hostile
  strings and identifiers, `LIKE` escaping, every mapped type at its limits, reserved words, tenant isolation, forged
  cursors, concurrent upserts and deadlocks, failed statements inside transactions, schema sync against hand-made
  indexes, backup and restore.
- Every reviewer claim was reproduced before it was fixed; claims that did not reproduce were dropped (for example
  "SQL Server cannot bind `char`").
- Each fix has a regression test that runs on all four databases (`AuditRound7Conformance`) or a unit test.

Test results after the changes: Data.Tests 458, Data.Generator.Tests 14, SQLite 395, MySQL 409, PostgreSQL 345,
SQL Server 318, all passing, 0 warnings, in generated-mapping and forced-reflection mode. (In forced-reflection mode
`MappingTests.Reflection_can_be_switched_off` fails by construction: it turns reflection off while the mode forces it
on. It touches no code changed here.)

## Security verdict

Parameterisation holds. No SQL injection was found by review or by probing:

- Hostile strings (quotes, backslashes, NUL, comment markers, Unicode) round-trip and filter correctly on all four.
- `LIKE` wildcards in values (`% _ [ \ ' ^ -`) are escaped correctly everywhere.
- Hostile identifiers through `Sql.Identifier` are quoted; mapped names with quotes or line breaks are refused.
- Connection strings are built with the drivers' builders; DDL tokens (engine, charset, collation) are validated.
- Tenant isolation held for get-by-id, filters, updates, upserts, deletes, joins, left joins, `WhereExists`, `WhereIn`,
  grouping, cursors, batches, bulk copy and the cache. A forged cursor never crosses a tenant.
- The backup manifest validator could not be bypassed (path traversal, DDL in type names, option values).

What was wrong was not injection but **integrity and isolation at the edges**, all fixed:

| Severity | Finding | Status |
|---|---|---|
| High | PostgreSQL: `COMMIT` after an ignored statement error reported success while the server rolled everything back (silent data loss) | Fixed: `data.transaction_aborted` |
| High | `byte[]` `[ConcurrencyToken]` never changed: lost updates on MySQL, PostgreSQL, SQLite | Fixed |
| High | `IncrementAsync` on a `[TenantKey]` column moved a row into another tenant | Fixed: refused |
| High | A cached plan could be reused for a query with a different number of values | Fixed |
| High | Schema sync at `Additive`/`Full` dropped full-text, prefix and partial indexes; failed forever on unmodelled `UNIQUE` constraints (PostgreSQL, SQL Server) | Fixed |
| Medium | Backup files world-readable | Fixed: 0600 / 0700 |
| Medium | Raw SQL: T-SQL batches without semicolons, locking hints and `NEXT VALUE FOR` classified as reads (replica, retry, cache) | Fixed |
| Medium | `WhereNotIn` returned nothing when the subquery had a NULL | Fixed |
| Medium | `(long)int * int` and `Sum((long)int)` overflowed; `%` on fractions wrong; `int / 7.0` lost precision | Fixed |
| Medium | Captured values in `GroupBy` keys and `Distinct` projections failed on PostgreSQL and SQL Server | Fixed |
| Medium | Deadlock inside a transaction became `data.rollback_failed` on MySQL and SQL Server | Fixed |
| Medium | Self-referencing tables and cycles could not be restored on the server databases | Fixed |
| Low | Boolean expressions as values on SQL Server; 1500-row tenant upsert on SQLite; forged cursor type; column-name collision; empty credential fields; null manifest fields; `ulong` on SQLite; error codes for too-long / out-of-range values | Fixed |

## Found, not fixed in this round

Reproduced:

- `SumAsync(x => x.IntColumn)` that overflows 32 bits returns `data.value_out_of_range` on SQL Server and PostgreSQL
  (cast to `long`). Kept: matching C#'s silent wrap would be worse.
- An abandoned streaming read drains the rest of the result when disposed (8-180 ms for 60,000 rows). Should cancel
  the command instead.
- Pool sizes and timeouts in a connection string are overridden by the configuration fields. Documented as a decision
  (the library uses the same numbers for its own limits) rather than changed.
- SQLite stores `decimal` as REAL; a 28-digit value does not come back exactly. Limitation of the engine.
- `TimeSpan` range on SQL Server (`time`: 0-24 h) and MySQL (±838 h); NaN/Infinity refused on three databases with
  provider-specific messages.

Reported by review, not yet reproduced (candidates for round 8):

- Cache: key falls back to `ToString()` for unknown parameter types (possible collisions, should fail closed);
  unseeded 128-bit hash; warm entries unbounded; size accounting of buffered results; a connection leak in `WarmAsync`.
- Replicas: a failed lag probe erases the known lag; read timeouts retried up to four times; a dead replica costs the
  whole retry budget; transactions bypass the circuit breaker.
- MySQL: `FailoverHosts` entries with `host:port`; restore batches by parameter count only (`max_allowed_packet`);
  restoring an `AUTO_INCREMENT` value of 0; `DELETE ... LIMIT` without `ORDER BY` in retention.
- SQL Server: the schema script reuses `@df`/`@ck` variables within one batch.
- Schema: `IsWidening` for fixed-width types; scaffolder aborts on unsupported types; migration version ordering quirks.
- Queries: offset paging without a unique tiebreaker; `ToCursorPageAsync` ignores an earlier `Take`/`Skip`; set-based
  updates can assign `[CreatedAt]`/`[SoftDelete]`; SQLite `Least`/`Greatest` with one argument; a value converter
  applied to an arithmetic operand.
- PostgreSQL `ListenAsync` has no keepalive; a rejected commit still accepts commands.

## Proposed features

Ordered by value for effort.

1. **Safety switch for set-based writes**: `Query<T>().UpdateAsync/DeleteAsync` without `Where` requires `.AllRows()`.
2. **Signed cursors and backward paging**: HMAC the cursor with a configured key; add `before`.
3. **Large `Contains` lists** without the parameter limit: arrays on PostgreSQL, table-valued parameters or
   `OPENJSON` on SQL Server, `json_each` on SQLite, `JSON_TABLE` on MySQL.
4. **Structured constraint errors**: constraint and column name on `data.duplicate_key`, `data.foreign_key_violation`,
   `data.value_out_of_range`, so applications can map them to form fields.
5. **Backup integrity**: SHA-256 per rows file in the manifest, optional HMAC and encryption, MySQL restore into
   staging tables with an atomic rename.
6. **Index attributes for what sync now ignores**: full-text, partial (`Where = "..."` per provider) and included
   columns, plus a report of unmanaged indexes in `PlanAsync`.
7. **Per-statement savepoints as an option** (`TransactionOptions.StatementSavepoints`) for PostgreSQL code that wants
   MySQL-like "the statement failed, carry on" semantics.
8. **A total deadline / retry budget** per operation, and `data.pool_exhausted` as its own code.
9. **Read-your-writes on replicas** (a token carrying the primary's position after a write).
10. **Rotating credentials** (a password callback; IAM / Entra tokens) without restarting.
11. **`SingleAsync`**, filtered and ordered includes, more string/date/bitwise translations, `Sql.In(list)` and nested
    `SqlText` fragments.
12. **A `TimeSpan`-as-ticks converter** shipped in the box; cache limits, metrics and a seeded hash.

Locked-in decisions and limitations are documented in `docs/libs/data/decisions-limitations.md`.
