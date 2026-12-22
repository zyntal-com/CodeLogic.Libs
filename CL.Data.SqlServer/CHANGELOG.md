# Changelog

## 5.0 stored types locked

Column types and stored values are now a contract: see CodeLogic.Data.

### Fixed

- **Filters on a `datetime` column find their rows.** Declared with `[SqlServerColumn(Type = "datetime")]` or `NativeType`, a value read from it did not equal itself in a filter when its milliseconds ended in 3 or 7.
- **Bulk copy rounds times to the column's digits, like an insert.** With a `Precision` below 7, SqlBulkCopy cut them: 05:06:07.7 became `:07` in a bulk copy (and in `InsertManyAsync` above the bulk threshold) and `:08` in an insert. Rows stored before are not changed.
- **`data.value_out_of_range` instead of `data.provider_error`** for NaN and infinity.

## 5.0 new features: safer writes, signed cursors, backup integrity

- **A `Contains` list of more than 1,000 whole numbers, strings or GUIDs** is sent as one JSON parameter (`OPENJSON`), so the 2,100-parameter limit no longer applies to it. Needs compatibility level 130 or higher.
- **`[Index(Filter = ...)]`** creates a filtered index; `FullText = true` is `data.unsupported`.
- **Constraint errors name the constraint and table** (2627, 2601, 547, 515).
- **`data.pool_exhausted`** and **`DatabaseOptions.PasswordProvider`** are supported. Write tokens are `data.unsupported`.

## 5.0 integrity and correctness fixes

- **Schema sync no longer fails or drops things on indexes it cannot describe:** filtered indexes (other than CL.Data's own NULL filter), columnstore, XML and spatial indexes are ignored, and the index of a `UNIQUE` constraint is never dropped (error 3723 on every start).
- **Boolean expressions can be assigned and sorted on:** `Flag = !x.Flag`, `Flag = x.Age > 18`, `OrderBy(x => x.Name == null)`.
- **`data.value_out_of_range`** for errors 2628, 8152, 8115, 220, 232 and 242.
- **A CHECK constraint whose name contains "reference" is `data.constraint_violation`,** not a foreign-key violation.
- **Raw SQL batches without semicolons are writes** (`SELECT 1 EXEC p`), as are selects with `UPDLOCK`, `XLOCK` or `TABLOCKX` and `NEXT VALUE FOR`.
- **A deadlock ends the transaction:** later commands return `data.transaction_aborted`. Errors 258 and 10061 are transient.
- **`[ConcurrencyToken] byte[]` without `DataType.RowVersion`** is maintained by CL.Data.
- A captured value in a `GroupBy` key, `%` on `double`, self-referencing tables in restores and other fixes: see CodeLogic.Data.

## 5.0 audit round 6

- **Restoring a backup with NULL in a binary column works.** SQL Server refused it with error 257.
- **`uint`, `ushort`, `ulong` and `sbyte` values can be written,** also in bulk. SqlClient refuses these types. Columns keep their signed types, so `uint` values above 2,147,483,647 need `[Column(DataType = DataType.BigInt)]`. `sbyte` is stored in `tinyint`, which holds 0 to 255.
- **New required binary and JSON columns** get a valid value for existing rows.
- **Lock names longer than 255 characters** are shortened with a hash. SQL Server cut them off, so two long names could be the same lock.
- `DateTime` kinds, repeated keys in `UpsertManyAsync`, foreign-key cycles and other fixes: see CodeLogic.Data.

## 5.0 dependency updates (December 2026)

- **Security:** use Microsoft.Bcl.Cryptography 11.0.1. Microsoft.Data.SqlClient 8.0.0 brings in 10.0.15, which has a known high-severity vulnerability ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)).
- Upgrade System.Security.Cryptography.Pkcs from 11.0.0 to 11.0.1.

## 5.0 audit round 5

- **Entities can be saved to tables with triggers.** SQL Server refuses `OUTPUT` without `INTO` on such a table (error 334), so inserts with an identity and updates with a `rowversion` failed. The first refusal is remembered for the table, and the generated values are then read with a query after the statement, in the same round trip. Raw SQL gets `data.returning_refused`.
- **Decimal values in filters are not rounded to the column's scale.** `Where(p => p.Price > 10.005m)` on a `decimal(10,2)` compared with 10.01 (or 10.00), and a value too large for the column failed.
- **A cancelled command returns `data.cancelled`** instead of `data.provider_error`.
- A null `byte[]` is sent as `varbinary`.
- `SqlFn.Least` and `SqlFn.Greatest` grow linearly with the number of arguments; the SQL doubled with each one. NULL arguments are skipped, as on PostgreSQL.
- Logical backups read one snapshot when the database has `ALLOW_SNAPSHOT_ISOLATION ON`. Bulk inserts allocate 57% less. See CodeLogic.Data.

## 5.0 SQL Server identity and constraint restore

- Logical restores preserve identity seeds, increments and the next generated value, including after rows were deleted. UNIQUE constraints keep their original SQL Server NULL semantics.

## 5.0 backup and query fixes

- 64-bit row counts use `COUNT_BIG`. UTC time buckets round down for timestamps before 1970.

## 5.0 audit fixes

- Logical backup and restore reject filtered indexes whose predicate cannot be represented.

## 5.0 ORM and cluster recovery

- Added native writer authority and replica checkpoint probes for opt-in cluster routing.

## 5.0 correctness update

### Fixed

- **Bulk inserts fire INSERT triggers.** `InsertManyAsync` at or above `BulkThreshold` rows and `Bulk<T>().InsertAsync` use `SqlBulkCopy`, which skipped triggers; 4,999 rows fired them and 5,000 did not.
- **`string.Length` counts trailing spaces** (`"ab ".Length` is 3; `LEN` gave 2).
- **A JSON column can be dropped or changed by schema sync.** Its `ISJSON` check blocked `DROP COLUMN` and type or collation changes (error 5074); the check is dropped first and added again when the column is still JSON. Introspection reports the check, so a restored JSON column keeps it.
- **Unique indexes over nullable columns keep their NULL filter.** Introspection reads the filter, so a backup recreates it (two rows without a value failed the restore) and sync replaces a unique index that lacks it.
- Tables with a `rowversion` column can be restored.
- A replica with its own `connectionString` connects to that server, not to the primary (see CodeLogic.Data).
- The replica probe estimates the lag from the redo queue when `secondary_lag_seconds` is not reported on the secondary, and reports a replica with suspended data movement as broken.

### Changed

- Schema sync reports an unfiltered unique index over nullable model columns as drift (Safe) and replaces it (Additive). This can show up for indexes created by hand or by an earlier restore.
- A `UNIQUE` constraint over nullable columns is restored as a filtered unique index.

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
