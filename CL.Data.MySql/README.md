# CodeLogic.Data.MySql

The MySQL and MariaDB provider for [CodeLogic.Data](../CL.Data/README.md), built on MySqlConnector 3.0.0.

```bash
dotnet add package CodeLogic.Data.MySql
```

- **With the CodeLogic runtime:** load `MySqlDataLibrary` next to `DataLibrary`, and set `"provider": "mysql"` on a connection in `config.data.json`.
- **Without it:** pass `MySqlDataProvider.Instance` to `Database.Create`.

For frequently reused raw SQL, call `"SELECT Name FROM products WHERE Id = {0}".Compile().Bind(id)` and pass the result to `db.SqlQueryAsync<string>(...)`. To precompile a set at startup, mark the constant fields with `[CompileSQL]` and enable `scanOnStartup` in the provider's `data.mysql.templates` config section. The catalog retains up to 1,024 first-use formats alongside explicitly scanned declarations. [MySQL SQL templates](../docs/libs/data/providers.md#mysql-sql-templates)

**Important:** `[MySqlColumn(Charset = "ascii", Collation = "ascii_bin")]` creates the requested column character set and collation. Existing encoding changes are pending drift until Full schema sync is enabled; verify existing data is representable in the new character set.

Table metadata includes the actual row format, and table discovery uses the current database unless explicitly specified. Character set, collation, engine and row-format options are names (ASCII letters, digits and underscores).

Bulk copy uses `MySqlBulkCopy` (set `mySql.allowLoadLocalInfile` and the server's `local_infile`); slow-query plans use `EXPLAIN FORMAT=TREE`; replica lag comes from `SHOW REPLICA STATUS` (including MariaDB status-field names; stopped channels are not eligible for replica reads and the slowest channel determines lag); `failoverHosts` enables driver failover. Extras: `db.MySql.OptimizeTableAsync<T>()`, `AnalyzeTableAsync<T>()`, `CheckTableAsync<T>()` (reports integrity-check messages).

Native bulk copy uses transactional tables and rolls back the current chunk if MySQL reports a warning. Other tables use batched inserts. Upserts and insert-ignore use the selected conflict key. A collision on another unique index fails the insert. Each row is inserted first (a no-op `ON DUPLICATE KEY UPDATE`) and updated only when that insert wrote nothing, so concurrent new keys do not lock each other's gap and do not deadlock. A row that already exists then skips one value of a `long` identity. With a generated identity narrower than 64 bits the row is looked for first instead, to keep its values: those upserts can deadlock on new keys and run again. An explicit conflict target must match a mapped primary key or unique index and be present in the insert.

Pooled connections default to `WhenDirty`, skipping MySqlConnector's reset on every open (one round trip per command). CL.Data resets a connection
before it goes back to the pool only when it may carry session state: raw `SET`/`CALL`/transaction control/user
variables/locks/temporary tables, `WithConnectionAsync`, interrupted commands. `mySql.connectionReset` (`WhenDirty`,
`Always`, `Never`) chooses; keep `mySql.connectionIdleTimeoutSeconds` below any proxy's idle timeout.

With `WhenDirty` and `prepareStatements` enabled, handing a connection to caller code retires its data source's pooled sessions on return. MySqlConnector 3 emits the stable OpenTelemetry database conventions. [MySqlConnector release history](https://mysqlconnector.net/overview/version-history/)

Documentation: [Providers](../docs/libs/data/providers.md).

For trusted troubleshooting, set `includeSensitiveErrorDetails: true` on the connection. Raw driver messages may contain confidential data; it is disabled by default.

See [verified writer selection and replica catch-up](../docs/libs/data/replicas.md) for cluster prerequisites, configuration and recovery.

Logical backup and restore require ordinary B-tree indexes and check for prefix, functional, FULLTEXT and SPATIAL indexes before replacing a table. Backups with unsupported defaults fail before export.
