# Changelog

## 5.0 schema and diagnostics update

### Added

- `[SqlServerColumn(Sparse = true)]` creates a sparse nullable column; an explicit `Sparse = false` removes it. Changing an existing column needs Full schema sync and may rewrite the table. Introspection reports sparse columns and column collations.
- Entities whose only column is an identity can be inserted (`INSERT ... DEFAULT VALUES`), with the generated identity read back.

### Changed

- **Error details carry the error number, class and state instead of the server message**, which can contain row values or login details. `includeSensitiveErrorDetails: true` on the connection adds the raw driver text.
- `SslMode` `Require`, `VerifyCA` and `VerifyFull` enforce encryption even when the connection string says `Encrypt=False`; the verify modes also refuse untrusted certificates. `Encrypt=Strict` is kept.
- An invalid `[SqlServerTable(DataCompression = ...)]` value is a validation error; before, it was ignored. Valid values: `NONE`, `ROW`, `PAGE`.

### Fixed

- Batched `INSERT ... VALUES` statements stay within the server's 1,000-row limit.
- Ordered, limited deletes on tables with a composite key work (an updatable CTE instead of the tuple `IN` SQL Server does not have).
- `ALTER COLUMN` keeps the column's collation when the type or nullability changes, and a collation-only change generates a statement.
- The replica probe counts reverting and initializing replicas as broken and reports an unknown lag as unknown instead of zero.

## 5.0 dependency refresh

- Upgrade Microsoft.Data.SqlClient and Microsoft.Data.SqlClient.Extensions.Azure from 7.1.1 to 8.0.0. Pool acquisition and login now share the connection timeout by default.

## 5.0 maintenance update

### Fixed

- Preserve explicit NULL values in native bulk copy when target columns have defaults.

## 5.0 (2026-11-10)

### Added

- New package: the SQL Server and Azure SQL provider for CodeLogic.Data (CL.Data), built on Microsoft.Data.SqlClient. Part
  of the CL.Data database framework that replaces CL.MSSQL in the CodeLogic 5 line. Targets .NET 11 and CodeLogic 5.

### Changed

- `System.Security.Cryptography.Pkcs` 11.0.0 (the released version; the previews used RC3).

- `Encrypt` and `TrustServerCertificate` written in a connection string are no longer overridden by the `SqlServer` option defaults. An explicit `sslMode` still applies.

### Fixed

- `SqlFn.BucketUtc` works for dates after January 2038. Before, SQL Server failed with an arithmetic overflow (error 8115), because `DATEADD` takes an `int` number of seconds.
- `UpdateStatisticsAsync` runs on the primary as a side effect (`SqlIntent.SideEffect`). Before, it went through the read path and could be sent to a replica.
- The schema introspector always reads the primary.
- `[SqlServerTable]` hints are applied when a table is created: `FileGroup` gives `ON [filegroup]`, `DataCompression` (`NONE`, `ROW`, `PAGE`) gives `WITH (DATA_COMPRESSION = ...)`. Before, they were ignored.
- `sslCaCertificatePath` is rejected by connection validation instead of being ignored: SqlClient only trusts the machine's certificate store. Install the CA there, or pin the server certificate with `Server Certificate=<path>` in the connection string.
- Dropping a column with a default constraint quotes the catalog's constraint name with `QUOTENAME`, and both that statement and column renames (`sp_rename`) address the table with quoted names. Before, a constraint or table name holding `]` or `.` broke out of the generated SQL or resolved to another object.

### Documentation

- The README names the failover settings with their `sqlServer.` prefix and notes that `failoverHosts` is rejected.
