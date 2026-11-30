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

Npgsql 11 uses regular connection pooling. You can remove `postgreSql.multiplexing`, `Multiplexing` and `Write Coalescing Buffer Threshold Bytes` from existing configurations and connection strings. CL.Data accepts and ignores these legacy settings. [Npgsql 11 release notes](https://www.npgsql.org/doc/release-notes/11.0.html)
