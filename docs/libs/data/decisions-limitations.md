# Locked-in decisions & limitations

CL.Data gives MySQL, PostgreSQL, SQL Server and SQLite one API. Where the four databases really differ, a library has
three choices: make them behave the same (at some cost), refuse the operation, or let the difference through and
document it. This page records the decisions that are locked in, and the limitations that follow from them, so nobody
has to rediscover them. Everything not listed here is covered by the conformance suite, which runs the same tests
against all four databases.

## Security: decisions and what stays with you

| Topic | What CL.Data does | What stays with you |
|---|---|---|
| SQL injection | Every captured value in LINQ and every `{value}` in a `SqlText` interpolated string is a parameter. Identifiers are quoted by the dialect; names that contain a quote, NUL or line break are refused at mapping time. | `SqlText.Raw(...)` and `Sql.Identifier(...)` are the two doors for text: never pass user input to the first, and treat the second as a name, not a fragment. |
| Raw SQL and tenants | Raw SQL is **not** tenant-filtered, soft-delete-filtered or audited. | Write the tenant predicate yourself, or stay on the query API. |
| Raw SQL classification | With `SqlIntent.Auto` the text is classified by its words, conservatively: anything that is not one plain `SELECT`/`WITH`/`VALUES`/`SHOW` is treated as a write (primary, no retry, cache dropped). A function with side effects inside a `SELECT` cannot be seen. A string literal that contains a backslash makes the statement a write, because servers disagree on whether it escapes. | Pass `SqlIntent.Write` or `SideEffect` for selects that change something. |
| Cursors | A paging cursor holds the sort values of the last row plus a fingerprint of the ordering, as base64. Unsigned by default: a client can edit one, which only moves the position inside the query the server runs anyway; tenant and soft-delete filters still apply, and a cursor of the wrong shape or type is `data.invalid_cursor`. With `CursorSigningKey` set, cursors are signed (HMAC-SHA256, bound to the tenant) and anything else is refused. | Set a signing key if clients must not be able to construct positions. Do not put secrets in sort columns: the values are readable either way. |
| MySQL parameters | With `PrepareStatements` on (the default) values are bound on the server. With it off, MySqlConnector escapes them into the text on the client, correctly for the connection's character set. | Leave `PrepareStatements` on if you require server-side binding. |
| Tenancy | `[TenantKey]` is enforced on reads, updates, deletes, upserts, joins, subqueries, cursors, batches, bulk copy and the cache. An upsert that meets another tenant's row fails with `data.conflict`, which tells the caller the key exists. | Use keys that are not guessable if existence is sensitive. |
| Whole-entity updates | `UpdateAsync(entity)` writes every mapped column (mass assignment). | Bind DTOs, not entities, in web endpoints, or use `UpdateChangedAsync` / set-based updates. |
| Set-based writes | `Query<T>().UpdateAsync/DeleteAsync` without a filter is refused (`data.validation`) unless `.AllRows()` says every row is meant. | A filter that happens to match every row is still yours to review. |
| Transport | TLS defaults follow the drivers: opportunistic on MySQL and PostgreSQL unless `SslMode` says otherwise. | Set `SslMode` to `Require` or `VerifyFull` in production. |
| Backups | Logical backups are JSON lines written for the owner only (0600). The manifest is validated and every rows file is compared with its recorded SHA-256 before anything is dropped. Signing (`SigningKey`) and encryption (`EncryptionKey`) are optional and off by default; the manifest (table definitions, no rows) is never encrypted. | Use both keys for backups that leave the machine, keep the keys elsewhere, and restore with the signing key so an unsigned backup is refused. |
| Error text | Driver messages can contain row values; they are left out of `Error.Details` unless `IncludeSensitiveErrorDetails` is set. | Keep that switch off in production. |

## Limitations: behaviour that differs by database

| Topic | Difference |
|---|---|
| A failed statement in a transaction | PostgreSQL discards the transaction; the others undo the statement (see [Transactions](learn-transactions.md)). CL.Data reports `data.transaction_aborted`. `tx.StatementSavepoints = true` wraps every statement in a savepoint instead, at two extra round trips per statement. |
| Text comparison | `==`, `Contains`, `StartsWith`, `OrderBy` follow the column's collation: case-sensitive on PostgreSQL and (for `==`) SQLite, usually case-insensitive on MySQL and SQL Server. SQLite's `LIKE` ignores case for ASCII only. `LIKE` wildcards in your value are always escaped. |
| NULL | Comparing with a null value (a literal, or a captured variable that is null) becomes `IS [NOT] NULL`, and `WhereNotIn` ignores NULL keys. Comparing two columns, or a column with a non-null value, follows SQL: `x.Score != 5` does not return rows whose score is NULL. Whether NULLs sort first or last follows the database unless you sort on `x == null` first. A boolean expression used as a value on SQL Server turns NULL into false. |
| Integer arithmetic | `int + int` overflows in the database (`data.value_out_of_range`) where C# would wrap. Cast to `long` to widen: `(long)x.Qty * x.Cents`, `Sum(x => (long)x.Qty)`. |
| Stored types | Locked: see [Stored types](stored-types.md). |
| Unsigned integers | Stored in signed columns of the same width. `uint` above 2,147,483,647 needs `[Column(DataType = DataType.BigInt)]`; `ulong` above 9,223,372,036,854,775,807 is refused with `data.value_out_of_range`. |
| `decimal` | Exact on MySQL, PostgreSQL and SQL Server within the column's precision. SQLite has no decimal type: values are stored as REAL or INTEGER and lose digits beyond about 15. |
| `float`, `double` | NaN is stored only by PostgreSQL, the infinities by PostgreSQL and SQLite; elsewhere they are refused (`data.value_out_of_range`). |
| Dates and times | `DateTime` and `DateTimeOffset` are stored and returned as UTC; the original offset is not kept. MySQL and PostgreSQL keep microseconds, SQL Server and SQLite 100 ns. |
| `TimeSpan` | SQL Server `time` holds 0 to 24 hours, MySQL `TIME` about ±838 hours. Store ticks in a `long` (a converter) for longer durations. |
| Text | PostgreSQL refuses U+0000 in text. SQLite does not enforce `[Column(Size = ...)]`. Unpaired surrogates are replaced by the drivers. |
| `Guid` ordering | Each database sorts GUIDs its own way; do not page on a random GUID expecting .NET order. |
| Parameters per statement | 2,098 on SQL Server (its 2,100 less two that CL.Data keeps in reserve), 32,766 on SQLite, 65,535 on MySQL and PostgreSQL. Long `Contains` lists of whole numbers, strings and GUIDs travel as one parameter instead (see [Queries](queries.md)); other lists past the limit return `data.parameter_limit`. Batch writes are split automatically. |
| Upserts | One atomic statement on PostgreSQL and SQLite (`ON CONFLICT`); an update followed by a conditional insert inside a transaction on MySQL and SQL Server (no `MERGE`). An upsert writes a soft-deleted row again. |
| DDL in transactions | MySQL commits around every DDL statement, so a failed sync or migration is not rolled back there. A restore is staged under other table names and swapped in with one `RENAME TABLE`, so a failure before the swap changes nothing. |
| Advisory locks | SQLite has none (one writer at a time is its lock). |
| Schema sync | Compares plain indexes; creates declared partial and full-text indexes once and then matches them by name; leaves every other index alone (see [Schema & migrations](schema-migrations.md)); renames are never guessed. |
| Connection strings | Pool sizes, lifetimes and timeouts always come from the configuration fields, not from a connection string, because the library uses the same numbers for its own limits. |
| Result cache | Invalidated by table name when CL.Data writes; raw writes drop everything for the connection; writes made by other programs are only seen when the entry expires. |
