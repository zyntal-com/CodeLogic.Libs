# CodeLogic.Data.MySql

The MySQL and MariaDB provider for [CodeLogic.Data](../CL.Data/README.md), built on MySqlConnector 3.0.0.

```bash
dotnet add package CodeLogic.Data.MySql
```

- **With the CodeLogic runtime:** load `MySqlDataLibrary` next to `DataLibrary`, and set `"provider": "mysql"` on a connection in `config.data.json`.
- **Without it:** pass `MySqlDataProvider.Instance` to `Database.Create`.

Bulk copy uses `MySqlBulkCopy` (set `mySql.allowLoadLocalInfile` and the server's `local_infile`); slow-query plans use `EXPLAIN FORMAT=TREE`; replica lag comes from `SHOW REPLICA STATUS`; `failoverHosts` enables driver failover. Extras: `db.MySql.OptimizeTableAsync<T>()`, `AnalyzeTableAsync<T>()`.

Native bulk copy uses transactional tables and rolls back the current chunk if MySQL reports a warning. Other tables use batched inserts. Upserts that update existing rows use the selected key. An explicit conflict target must match a mapped primary key or unique index and be present in the insert.

Pooled connections skip MySqlConnector's reset on every open (one round trip per command). CL.Data resets a connection
before it goes back to the pool only when it may carry session state: raw `SET`/`CALL`/transaction control/user
variables/locks/temporary tables, `WithConnectionAsync`, interrupted commands. `mySql.connectionReset` (`WhenDirty`,
`Always`, `Never`) chooses; keep `mySql.connectionIdleTimeoutSeconds` below any proxy's idle timeout.

With `WhenDirty` and `prepareStatements` enabled, handing a connection to caller code retires its data source's pooled sessions on return. MySqlConnector 3 emits the stable OpenTelemetry database conventions. [MySqlConnector release history](https://mysqlconnector.net/overview/version-history/)

Documentation: [Providers](../docs/libs/data/providers.md).
