# CodeLogic.Data.PostgreSql

The PostgreSQL provider for [CodeLogic.Data](../CL.Data/README.md), built on Npgsql 11.0.0.

```bash
dotnet add package CodeLogic.Data.PostgreSql
```

- **With the CodeLogic runtime:** load `PostgreSqlDataLibrary` next to `DataLibrary`, and set `"provider": "postgresql"` on a connection in `config.data.json`.
- **Without it:** pass `PostgreSqlDataProvider.Instance` to `Database.Create`.

Bulk copy uses binary `COPY` with each column's real type; jsonb, uuid, timestamptz and bytea map natively; `postgreSql.defaultSchema` qualifies tables; replica lag comes from the replay LSN and timestamp; `failoverHosts` uses Npgsql multi-host. Extras: `db.Postgres.ListenAsync`, `NotifyAsync`, `VacuumAnalyzeAsync<T>()`.

Documentation: [Providers](../docs/libs/data/providers.md).

Bulk copy with `KeepIdentity` advances the owning identity sequence in the copy transaction when needed. The database role needs permission to alter that sequence.

`ListenAsync` holds a dedicated connection until disposed; repeated disposal is safe. Pass `onConnectionLost` to be told when the connection is lost, then listen again. If listener setup or cleanup fails, its connection pool is cleared rather than returning a potentially listening session to other callers.

Npgsql 11 uses regular connection pooling. You can remove `postgreSql.multiplexing`, `Multiplexing` and `Write Coalescing Buffer Threshold Bytes` from existing configurations and connection strings. CL.Data accepts and ignores these legacy settings. [Npgsql 11 release notes](https://www.npgsql.org/doc/release-notes/11.0.html)

PostgreSQL errors retain SQLSTATE, constraint names and CL.Data error codes without raw server messages that can contain application data.

Connection reset defaults to `WhenDirty`. Choose `Always` for stricter isolation.

### Native arrays and ranges

Map native column types with `[PostgresColumn(Type = "integer[]")]` on `int[]` and `[PostgresColumn(Type = "int4range")]` on `NpgsqlRange<int>` properties. Use `SqlFn.Array` and `SqlFn.Range` in SQL query expressions:

```csharp
var labels = new[] { 1, 3 };
var interval = new NpgsqlTypes.NpgsqlRange<int>(10, true, 20, false);
var results = await db.Query<Schedule>()
    .Where(s => SqlFn.Array.Overlaps(s.Labels, labels) && SqlFn.Range.Overlaps(s.Window, interval))
    .Select(s => new { s.Id, Count = SqlFn.Array.Length(s.Labels), Start = PostgresRange.Lower(s.Window) })
    .ToListAsync();
```

Array membership uses `array_position` (one-dimensional arrays, including null elements); set operations use `@>`, `<@`, and `&&`. Range functions use the native operators/functions, including adjacent and empty ranges. Bounds are nullable for empty or unbounded ranges; array length uses `cardinality` (zero for an empty array, null for a null array). Other predicates follow PostgreSQL SQL null semantics; use non-null operands for non-nullable boolean projections. These functions are PostgreSQL-only and cannot be evaluated on the client.

For trusted troubleshooting, set `includeSensitiveErrorDetails: true` on the connection. Raw driver messages may contain confidential data; it is disabled by default.

`PostgresRange.Lower` / `Upper` infer the bound type from `NpgsqlRange<T>` and return nullable values.

See [verified writer selection and replica catch-up](../docs/libs/data/replicas.md) for cluster prerequisites, configuration and recovery.

Logical backups preserve UNLOGGED tables, fillfactor and named tablespaces. The destination must have the named tablespace.

Logical backup and restore detect row security policies, partial indexes and expression indexes before replacing a table.
