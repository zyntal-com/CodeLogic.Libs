# CodeLogic.Data.Sqlite

The SQLite provider for [CodeLogic.Data](../CL.Data/README.md), built on Microsoft.Data.Sqlite.

```bash
dotnet add package CodeLogic.Data.Sqlite
```

- **With the CodeLogic runtime:** load `SqliteDataLibrary` next to `DataLibrary`, and set `"provider": "sqlite"` on a connection in `config.data.json`.
- **Without it:** pass `SqliteDataProvider.Instance` to `Database.Create`.

Busy timeout, foreign keys and synchronous mode are set once per pooled native connection. Potentially session-changing operations (such as raw `PRAGMA` or `WithConnectionAsync`) retire the pooled connections; ordinary queries keep the fast path. Journal mode is set once per database file (see the `sqlite` options); schema changes SQLite cannot ALTER rebuild the table; bulk copy runs prepared inserts in one transaction; `db.Backup.SnapshotAsync` copies the file with `VACUUM INTO`. No replicas and no advisory locks (`AcquireLockAsync` returns `data.unsupported`; run schema sync and migrations from one process).

Concurrent seed runners apply each seed version once. Logical backups keep separate foreign keys that share a column. Queries using `SqlFn.Json.Contains` compare a JSON fragment by type, including array membership and partial objects.

Documentation: [Providers](../docs/libs/data/providers.md).

Table rebuilds during schema sync apply the selected sync level and preserve schema changes listed as pending. Native CHECK constraints (inline and table-level), generated columns and their indexes/UNIQUE constraints, collations, triggers and partial/expression/collated indexes are preserved from the live catalog. These objects are not portable schema declarations and full sync does not automatically remove them. For renames or drops tied to native definitions, use an explicit SQLite migration; an unsupported rebuild returns `data.unsupported` rather than silently discarding them. Logical backups still use the portable schema model, so use SQLite snapshots for full native-schema fidelity.

For full-text search, create an FTS5 virtual table in an explicit migration and map its searchable columns to an entity. Do not schema-sync that virtual table. Queries can use `.Where(x => SqlFn.FullText.Match(x.Body, terms))`; SQLite receives the FTS5 `MATCH` operation and the terms separately as a bound parameter. FTS5 query syntax is passed through to SQLite.

Schema introspection uses the main database catalog, accepts table names case-insensitively, and resolves implicit `REFERENCES table` targets to the referenced primary-key columns in key order.

In-memory databases configured as `database: ":memory:"` or `ConnectionString = "Data Source=:memory:"` use a named shared cache and remain available between connection opens, including with pooling disabled. SQLite error details retain the numeric error code without raw driver messages.

For trusted troubleshooting, set `includeSensitiveErrorDetails: true` on the connection. Raw driver messages may contain confidential data; it is disabled by default.

Rebuild DDL requires live catalog metadata; use an introspected `TableSchema` (including copies made with `with`) or a migration/schema sync. Ordinary columns named `temp` or `temporary` do not retire pools; actual temporary-object creation and other state-changing operations do. The driver provides pool-wide clearing, not individual native-session eviction.

Database administration preserves same-named disk files when the configured database uses named memory storage.

Use a file snapshot for tables with partial, expression, generated-column or non-binary collated indexes. Logical backup and restore reject these indexes during preflight. UTC buckets include timestamps before the Unix epoch.
