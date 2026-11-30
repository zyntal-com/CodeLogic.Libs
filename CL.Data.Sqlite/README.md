# CodeLogic.Data.Sqlite

The SQLite provider for [CodeLogic.Data](../CL.Data/README.md), built on Microsoft.Data.Sqlite.

```bash
dotnet add package CodeLogic.Data.Sqlite
```

- **With the CodeLogic runtime:** load `SqliteDataLibrary` next to `DataLibrary`, and set `"provider": "sqlite"` on a connection in `config.data.json`.
- **Without it:** pass `SqliteDataProvider.Instance` to `Database.Create`.

Busy timeout, foreign keys and the synchronous mode are set once on every pooled native connection (and again after anything that may have changed them, such as a raw `PRAGMA` or `WithConnectionAsync`), and WAL once per database file (see the `sqlite` options); schema changes SQLite cannot ALTER rebuild the table; bulk copy runs prepared inserts in one transaction; `db.Backup.SnapshotAsync` copies the file with `VACUUM INTO`. No replicas and no advisory locks (`AcquireLockAsync` returns `data.unsupported`; run schema sync and migrations from one process).

Documentation: [Providers](../docs/libs/data/providers.md).

Table rebuilds during schema sync apply the selected sync level and preserve schema changes listed as pending.
