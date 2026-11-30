# CodeLogic.Data.SqlServer

The SQL Server and Azure SQL provider for [CodeLogic.Data](../CL.Data/README.md), built on Microsoft.Data.SqlClient 8.0.0.

```bash
dotnet add package CodeLogic.Data.SqlServer
```

- **With the CodeLogic runtime:** load `SqlServerDataLibrary` next to `DataLibrary`, and set `"provider": "sqlserver"` on a connection in `config.data.json`.
- **Without it:** pass `SqlServerDataProvider.Instance` to `Database.Create`.

SQL, integrated and Entra ID authentication; bulk copy uses `SqlBulkCopy`; JSON columns get an `ISJSON` check; replicas use `ApplicationIntent=ReadOnly` and report lag from `sys.dm_hadr_database_replica_states`; `sqlServer.multiSubnetFailover` and `sqlServer.failoverPartner` for failover (`failoverHosts` is rejected). Extras: `db.SqlServer.UpdateStatisticsAsync<T>()`.

Native bulk copy preserves explicit NULL values even when a target column has a default.

SqlClient 8 shares the connection timeout across pool acquisition and login. Applications relying on separate timeouts can restore that behavior with the `Switch.Microsoft.Data.SqlClient.UseOverallConnectTimeoutForPoolWait` AppContext switch set to `false` before using the driver. [SqlClient 8 release notes](https://github.com/dotnet/SqlClient/releases/tag/v8.0.0)

Documentation: [Providers](../docs/libs/data/providers.md).
