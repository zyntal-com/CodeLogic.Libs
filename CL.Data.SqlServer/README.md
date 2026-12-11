# CodeLogic.Data.SqlServer

The SQL Server and Azure SQL provider for [CodeLogic.Data](../CL.Data/README.md), built on Microsoft.Data.SqlClient 8.0.0.

```bash
dotnet add package CodeLogic.Data.SqlServer
```

- **With the CodeLogic runtime:** load `SqlServerDataLibrary` next to `DataLibrary`, and set `"provider": "sqlserver"` on a connection in `config.data.json`.
- **Without it:** pass `SqlServerDataProvider.Instance` to `Database.Create`.

SQL, integrated and Entra ID authentication; bulk copy uses `SqlBulkCopy` (constraints checked, INSERT triggers fired, like ordinary inserts); JSON columns get an `ISJSON` check; replicas use `ApplicationIntent=ReadOnly` and report lag from `sys.dm_hadr_database_replica_states`; `sqlServer.multiSubnetFailover` and `sqlServer.failoverPartner` for failover (`failoverHosts` is rejected). Extras: `db.SqlServer.UpdateStatisticsAsync<T>()`.

**Important:** `[SqlServerColumn(Sparse = true)]` now creates sparse nullable columns. Existing columns change storage only at Full schema sync; use explicit `Sparse = false` to remove sparse storage. Omitting `Sparse` leaves existing sparse storage unmanaged. Identity and default constraints are not compatible with sparse columns.

Native bulk copy preserves explicit NULL values even when a target column has a default.

Batched inserts respect SQL Server's 1000-row limit and identity-only entities use `DEFAULT VALUES`.
Ordered limited deletes support composite primary keys through an updatable CTE. Schema inspection includes column collations.

`Require`, `VerifyCA` and `VerifyFull` SSL modes require encryption even if the connection string specifies `Encrypt=False`;
verification modes additionally set `TrustServerCertificate=False`. SQL Server has no CA-only mode, so `VerifyCA` also validates the host.
An explicitly stronger `Encrypt=Strict` setting is preserved, and `Require` does not override existing certificate-trust policy.
Driver error details report SQL Server's error number, class and state without including raw server messages.

SqlClient 8 shares the connection timeout across pool acquisition and login. Applications relying on separate timeouts can restore that behavior with the `Switch.Microsoft.Data.SqlClient.UseOverallConnectTimeoutForPoolWait` AppContext switch set to `false` before using the driver. [SqlClient 8 release notes](https://github.com/dotnet/SqlClient/releases/tag/v8.0.0)

Documentation: [Providers](../docs/libs/data/providers.md).

For trusted troubleshooting, set `includeSensitiveErrorDetails: true` on the connection. Raw driver messages may contain confidential data; it is disabled by default.

Invalid explicit `DataCompression` values fail validation; supported names are `NONE`, `ROW` and `PAGE` (case-insensitive). Collation-only ALTER COLUMN migrations are supported.

See [verified writer selection and replica catch-up](../docs/libs/data/replicas.md) for cluster prerequisites, configuration and recovery.

CL.Data renders 64-bit counts with `COUNT_BIG`. UTC time buckets use floor division on both sides of the Unix epoch.

Logical backups preserve identity seeds, increments, generator position and UNIQUE constraints on nullable columns. Decimal identities with precision above 18 require a native backup.

Logical backup and restore reject filtered indexes whose predicate cannot be represented.
