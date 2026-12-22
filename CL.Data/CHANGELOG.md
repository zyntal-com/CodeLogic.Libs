# Changelog

## 5.0 stored types locked

**How CL.Data stores types is now a contract** ([Stored types](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/data/stored-types.md)): default column types, stored values and conversions no longer change. Tests pin the exact values on every database. No default column type changes in this version.

### Breaking

- **A property whose type CL.Data cannot store is refused** (`data.validation`) when its table is first used, for example `object`, a stream, or a class of your own. It used to get a 255-character text column that no value could be written to, or none read from. This also finds navigation properties that were mapped by mistake: mark them `[Ignore]`. A property of a type that is supported now (see below) gets its real column type; schema sync reports the difference for an existing table.
- **A `Guid` property with a text `DataType` is refused** (`data.validation`). Each database treated it differently: MySQL refused an insert but stored a bulk copy, PostgreSQL stored it but could not filter on it, SQLite stored bytes. Leave the data type out, or use the new `GuidToStringConverter`. PostgreSQL and SQL Server tables that hold such text can be read with that converter.

### Added

- **Many more C# types can be stored without a converter**, the same way on every database: `Int128`, `UInt128`, `BigInteger`, `Half`, `nint`, `Complex`, `Rune`, `char[]`, `StringBuilder`, `Uri`, `Version`, `CultureInfo`, `TimeZoneInfo`, `Encoding`, `MailAddress`, `IPAddress` and its relatives, `Memory<T>`, `BitArray`, `Index`, `Range`, points, sizes, vectors, XML and JSON documents, and arrays, lists, sets, dictionaries and tuples of simple values (JSON). Wide numbers and versions filter and sort as in C#. The full list is on the Stored types page.
- **`[Column(DataType = DataType.Json)]` stores a class of your own as JSON.**
- **`GuidToStringConverter`** stores a Guid as lower-case text with hyphens, the same on every database.
- Provider extension points: `SqlDialect.RenderComparedParameter`, `SqlParameterValue.Column`, `BulkCopyRequest.CreateReader(adjust)`.

### Fixed

- **An update or delete could change another row** in a table whose columns are all numbers. Generated mapping read an `int` or `long` key as a `float` or `double` when every other column was one, and those cannot hold every whole number: with a `float` column, updating row 16,777,217 changed row 16,777,216. Affected are `int` and `long` keys above 16,777,216 next to only `float` columns, and `long` keys above 9,007,199,254,740,992 next to only `double` columns. All earlier 5.0 versions have this; reflection mapping does not.
- **A `byte[]` of exactly 16 bytes in a fixed-length column can be read from MySQL.** The driver returns it as a Guid.
- **A `char` that holds a space can be read from MySQL.** The row failed with `data.provider_error`.
- An invalid mapping of a generated entity is returned as `data.validation`, like one mapped by reflection, instead of thrown.
- Bulk copies, filters and error codes: see the provider packages.

## 5.0 keys in tables of numbers

### Fixed

- **An update or delete could change another row** in a table whose columns are all numbers. Generated mapping read an `int` or `long` key as a `float` or `double` when every other column was one, and those cannot hold every whole number: with a `float` column, updating row 16,777,217 changed row 16,777,216. Affected are `int` and `long` keys above 16,777,216 next to only `float` columns, and `long` keys above 9,007,199,254,740,992 next to only `double` columns. All earlier 5.0 versions have this; reflection mapping does not.

## 5.0 audit round 8: honest commits, inheritance keys, unit of work

### Fixed

- **PostgreSQL: a commit no longer reports success after a failed stream, bulk copy or `WithConnectionAsync` call in the transaction.** The server had already discarded the transaction and answered the `COMMIT` with a rollback, so every write in it was lost without an error. These paths now mark the transaction like any failed statement: later statements and the commit return `data.transaction_aborted`. On MySQL and SQL Server the same applies after a deadlock there, where later statements ran outside the transaction. `InTransactionAsync` also runs the unit again when a bulk copy was the deadlock victim.
- **Inheritance (`[Discriminator]`): work by key stays inside the repository's type.** `Repository<Dog>().DeleteByIdAsync(id)`, `DeleteAsync`, `UpdateAsync` and the counters changed or deleted a cat with that key, `GetByIdAsync` failed instead of returning null, and `Retention.PurgeAsync<Dog>()` purged every type's rows. The base type's repository still covers every row.
- **An upsert through a derived type no longer overwrites a row of another type** with the same key; it returns `data.conflict`.
- **A tenant upsert whose conflict key has a null part is no longer refused** because another tenant has a row without that value.
- **Unit of work, tracked collections:**
  - Children moved to another parent are no longer deleted when their old parent is removed in the same save, and are updated before it goes.
  - A child whose foreign key was pointed at another parent before it was taken out of the list is moved, not deleted.
  - A move taken back after a failed save is no longer saved, and a foreign key set after a saved move or `Relate` is no longer put back.
  - Including a collection again keeps its unsaved changes; it used to replace them. An unchanged collection is refreshed as before.
  - Removing a parent also deletes the children taken out of its list before (they were left behind, or blocked the delete).
- **`DataBatch.Add` with a query of a unit of work returns tracked entities** (edits to them were not saved), and a query with a `ReadAfter` token of its own makes the batch read the primary.
- **`ReadAfter` views no longer read from the result or entity cache**, which could return a result from before the write.
- **`PasswordProvider`: every caller refused during a rotation goes on with the new password.** Only the first one did; the others failed with `data.access_denied`, or because the pool they were opening from had been closed.
- **A restore compares each rows file with its recorded SHA-256 while it inserts the rows**, not only before: a file replaced in between passed a signed restore.

### Performance

- **`SaveChangesAsync` inserts new rows of one type together** instead of one statement each: 3,000 new children take about 60 ms instead of 2,300 ms on PostgreSQL and MySQL (local containers). A save interceptor may now see several entities in one `EntitySaveContext`.
- **Planning a save no longer grows with the square of its rows**: deleting a parent with 3,000 children takes about 35 ms instead of 3 s on SQLite, and half as long on the server databases.

## 5.0 MySQL upserts without gap locks

### Fixed

- **`InsertIgnoreAsync`, `UpsertAsync`, `UpsertManyAsync` and `UpsertWithIncrementsAsync` no longer deadlock on new keys on MySQL.** The statements looked for the key before inserting, which locks the gap a missing key falls into; concurrent calls with different new keys then deadlocked, and under load every retry could lose. MySQL upserts now insert first. See CodeLogic.Data.MySql for what stays as before (identities narrower than 64 bits).

### Added

- **`UpsertStatement.CheckBeforeInsert`** (for dialect authors): set by the planner when a duplicate would use up a value of a generated identity narrower than 64 bits.

## 5.0 modelling: joins, tracking, lazy loading, inheritance

### Added

- **Automatic change tracking in a unit of work**: `work.Query<T>()` returns a query whose entities the scope tracks (lists, first/single rows, pages, streams, includes and joined entities), resolving each key to one instance; `SaveChangesAsync` writes the changed columns without `Attach`. `QueryBuilder.AsNoTracking()` and `IsTracking`, `DataUnitOfWork.HasChanges`.
- **Tracked collections**: a collection loaded through a `HasMany` relationship by a tracked include is compared with the loaded children at save: new children are inserted and linked, moved ones relinked, removed ones deleted (or kept with `CollectionRelationship.OnOrphan(OrphanAction.Keep)`), and a removed parent takes its loaded children along.
- **Lazy loading**: `LazyList<T>` and `LazyRef<T>` navigations declared with `NavigationMapping.HasMany(nav, parentKey, foreignKey)` / `HasOne(nav, foreignKey, targetKey)`. In a unit of work they load on `LoadAsync()` (or on first read with `DataUnitOfWork.LazyLoading = LazyLoadMode.Blocking`), for every tracked entity of the type at once. Both mappers skip such properties. No proxies or runtime code generation, so it works with trimming and Native AOT.
- **Table-per-hierarchy inheritance from attributes**: `[Discriminator(nameof(Kind))]` and `[DerivedType<T>(value)]` on a `[Table]` base class. `Query<Base>()` returns each row as its listed type, `Query<Derived>()` reads that type and its listed subtypes (filtered on the discriminator everywhere a soft-delete filter applies), repositories of any type in the hierarchy write instances of the types they return and set the discriminator, and schema sync builds one table with every type's columns. The generator maps the listed types without a `[Table]` of their own; CLD001 is no longer reported for an abstract `[Discriminator]` base.
- **Joins of up to eight tables** (was five): `JoinedQuery<T1, …, T8>` with the same `Join`, `LeftJoin`, `Where`, ordering, paging, `Select`, `ToListAsync` and `CountAsync`. The wrappers are written by `CL.Data/tools/New-JoinedQuery.ps1`.

## 5.0 new features: safer writes, signed cursors, backup integrity

Each tested on MySQL, PostgreSQL, SQL Server and SQLite.

### Behaviour changes

- **`Query<T>().UpdateAsync`, `UpdateAndGetAsync` and `DeleteAsync` without a filter need `.AllRows()`.** Without it they return `data.validation` instead of changing every row. A `Where`, or a `Take` on a delete, counts as a filter. Add `.AllRows()` where every row is meant.
- **A `Contains` list too long for separate parameters is sent as one parameter**: an array on PostgreSQL (`= ANY(@p)`), a JSON document read back with `OPENJSON` (SQL Server), `json_each` (SQLite) or `JSON_TABLE` (MySQL, whole numbers only). It applies to lists of whole numbers, strings and (PostgreSQL, SQL Server) GUIDs longer than 1,000 values on SQL Server, 16,383 on SQLite and 32,767 on MySQL and PostgreSQL. Such a query used to fail with `data.parameter_limit`; lists of other types still do.
- **Constraint errors carry the constraint.** `Details` of `data.duplicate_key`, `data.foreign_key_violation` and `data.constraint_violation` end with `[constraint: name; table: t; columns: a,b]` where the database reports them; read it with `DataErrors.ConstraintOf(error)`.
- **The query analyzer no longer warns (CLD101) about `TrimStart()`, `TrimEnd()`, `IndexOf(string)` and `Enum.HasFlag`**, which now translate.
- **Backups record a SHA-256 for every rows file** and a restore compares it before it changes anything. Older backups (no hash) restore as before.
- **A MySQL restore loads into staging tables and swaps them in with one `RENAME TABLE`.** A restore that fails while loading rows used to leave the tables dropped or half filled; now they stay as they were. Staging tables are named `cl_restore_N` / `cl_retired_N`.
- **Result-cache keys are seeded per process** (xxHash): a key cannot be predicted or made to collide from outside. A parameter of a type that cannot describe itself (it inherits `ToString`) is never served from the cache instead of sharing one entry with every other value of its type.
- **A full connection pool is `data.pool_exhausted`** (kind Unavailable), not `data.unavailable`. It is not retried and does not count against the circuit breaker.

### Added

- **`QueryBuilder.AllRows()`**, **`SingleAsync` / `SingleOrDefaultAsync`** (none: `data.not_found`; several: `data.validation`).
- **Signed cursors**: `DatabaseOptions.CursorSigningKey` / `DataConnectionConfig.CursorSigningKey`. With a key, an unsigned, changed or other tenant's cursor is `data.invalid_cursor`.
- **Backward paging**: `ToCursorPageBeforeAsync`, `CursorPage.PreviousCursor` and `HasPrevious`.
- **`Sql.In(list)`** in raw SQL (one parameter per value; an empty list matches nothing) and **`SqlText` fragments inside `SqlText`** (parameters are renumbered).
- **`DataErrors.ConstraintOf(error)`** returns a `ConstraintInfo(Name, Table, Columns)`.
- **Backup keys**: `BackupAsync(directory, new BackupOptions { SigningKey, EncryptionKey })` signs the manifest (HMAC-SHA256, `manifest.sig`) and encrypts the rows files (AES-256-GCM in chunks). `RestoreAsync(directory, options)` refuses an unsigned or changed backup when given the signing key.
- **Partial and full-text indexes in the model**: `[Index(Filter = "...")]` (PostgreSQL, SQL Server, SQLite) and `[Index(FullText = true)]` (MySQL), also on `[CompositeIndex]`. They are created once and then recognised by name. **`SchemaPlan.UnmanagedIndexes`** lists the indexes on a table that sync leaves alone.
- **`DataTransaction.StatementSavepoints`**: on PostgreSQL each statement runs in a savepoint, so one failed statement does not end the transaction. No effect elsewhere.
- **`RetryBudgetMs`**: the most time a command or an `InTransactionAsync` unit spends on attempts and waits before retrying stops.
- **Read-your-writes across instances**: `db.GetWriteTokenAsync()` after a write, `db.ReadAfter(token)` for the reads. A replica serves the read only once it has replayed up to the token (PostgreSQL WAL position, MySQL GTID set).
- **Rotating credentials**: `DatabaseOptions.PasswordProvider` and `PasswordRefreshInterval`. The password is asked for again when it is due and at once when a new connection is refused; a changed password gets a fresh pool.
- **Includes can filter and sort**: `relationship.Where(...)`, `.OrderBy(...)`, `.OrderByDescending(...)`.
- **Translations**: `&` and `|` on whole numbers, `Enum.HasFlag`, `string.TrimStart()`, `TrimEnd()` and `IndexOf(string)`.
- **`TimeSpanTicksConverter`** for durations beyond a day or below a microsecond.
- **Cache**: `DataCacheConfig.MaxEntryKb` and `MaxWarmQueries`; instruments `cl.data.cache.evictions`, `cl.data.cache.refreshes`, `cl.data.cache.entries` and `cl.data.cache.size`.
- **Provider SPI**: `SqlDialect.PackedListThreshold` / `PackedList` / `PackList`, `DdlGenerator.RenameTablesSql` / `ReferencingTablesSql`, `DataProvider.WithPassword`, `IReplicaPositionProbe`, `TableSchema.UnmanagedIndexes`.

## 5.0 integrity and correctness fixes

Found by running real scenarios against MySQL 8.4, PostgreSQL 18, SQL Server 2019 and SQLite. No SQL injection, tenant
leak or cursor bypass was found; the locked-in design decisions and known limitations of a unified data library are now a documentation page
(`docs/libs/data/decisions-limitations.md`).

### Behaviour changes

- **A PostgreSQL transaction whose statement failed can no longer be "committed".** PostgreSQL discards the transaction after any error and answers `ROLLBACK` to the `COMMIT`, which was reported as success: the writes before the error were silently lost. Later commands and the commit now return the new `data.transaction_aborted` (kind Conflict, `InnerError` is the first failure) and `tx.IsAborted` is true. Rolling back to a savepoint taken before the failure makes the transaction usable again. New `Capabilities.ErrorAbortsTransaction`.
- **After a deadlock on MySQL and SQL Server the transaction is known to be gone** (`Capabilities.DeadlockEndsTransaction`): it reports `data.transaction_aborted` instead of sending more commands on a connection the server has already rolled back, and savepoint recovery no longer turns the deadlock into `data.rollback_failed`. `InTransactionAsync` still runs the block again, now with a randomised delay between attempts.
- **A `byte[]` `[ConcurrencyToken]` works on every database.** It was compared but never changed, so two stale updates both succeeded (a lost update). CL.Data now writes eight random bytes on insert and on every update. `DataType.RowVersion` (server-maintained) is SQL Server only and returns `data.unsupported` elsewhere.
- **`IncrementAsync` / `DecrementAsync` refuse key, identity, `[TenantKey]` and `[ConcurrencyToken]` columns** with `data.validation`. Incrementing the tenant column moved the row to another tenant.
- **New error `data.value_out_of_range`** (kind Validation) for text or binary data longer than its column and numbers or dates outside its range. These were `data.provider_error` (kind Internal).
- **Schema sync leaves indexes it cannot describe alone.** At `Additive` and `Full` it dropped full-text, prefix, partial, expression and non-B-tree indexes because they looked like undeclared plain indexes, and on PostgreSQL and SQL Server every sync failed once a table had a `UNIQUE` constraint the model did not declare (`DROP INDEX` is refused for it).
- **Restore adds foreign keys after the rows.** A table that references itself, and tables that reference each other, could not be restored on MySQL, PostgreSQL and SQL Server (`data.unsupported`, or a foreign-key failure depending on row order).
- **Backup files are created for their owner only** (0600, directory 0700 on Unix), including SQLite snapshots. They were world-readable.
- **`x.Count / 7.0` divides as doubles.** With an integer column the database divided as decimals with four (MySQL) or six (SQL Server) digits.
- **Raw SQL classified as a write in more cases:** Transact-SQL batches without semicolons (`SELECT 1 EXEC p`, `SELECT 1 DROP TABLE t`), locking table hints (`WITH (UPDLOCK)`), `NEXT VALUE FOR`, and `SELECT 1.INTO t`. They were treated as reads: possibly sent to a replica, retried and cached.

### Fixed

- **A captured value in a `GroupBy` key, or in a `Select(...).Distinct()` with paging,** failed on PostgreSQL and SQL Server ("must appear in the GROUP BY clause"): the value was sent as two parameters. One value is one parameter now.
- **`WhereNotIn` returned no rows when the subquery produced a NULL.** NULL keys are ignored, as `!list.Contains(x)` does.
- **A cached query plan could be reused for a different query** when one expression node captured a value that was used twice (expressions combined at run time): the second query then sent one value where it needed two.
- **`(long)x.Quantity * x.Cents` and `Sum(x => (long)x.Quantity)` no longer overflow.** The cast was dropped, so the database multiplied or summed 32-bit integers.
- **`%` on `decimal` and `double`** works on PostgreSQL, SQL Server and SQLite (it failed or truncated to integers).
- **Boolean expressions as values on SQL Server:** `UpdateAsync(x => new T { Flag = !x.Flag })`, `Flag = x.Age > 18` and `OrderBy(x => x.Name == null)` failed with a syntax error.
- **`UpsertManyAsync` of more than about a thousand `[TenantKey]` rows failed on SQLite** ("expression tree is too large").
- **A forged cursor with a value of another type** returns `data.invalid_cursor` instead of a provider error.
- **Two properties mapped to one column** (`UserId` and `[Column(Name = "UserId")]`) are a mapping error; they threw `ArgumentException` on first use.
- **An empty `Username` or `Password` field no longer erases the credentials of the connection string.**
- **A restore from a manifest with `null` where a value is required** returns `data.validation` instead of throwing.
- Default values of `ushort` and `sbyte` keys are recognised as "not set".

### Tests

- New conformance suite `AuditRound7Conformance` (run by all four provider test projects) and `AuditRound7Tests`.
## 5.0 upsert deadlocks, part 2

### Fixed

- **Every upsert runs again after a deadlock on MySQL,** also `UpsertWithIncrementsAsync`, rows with a concurrency token
  and `UpsertManyAsync`. They were left out because a replay could count twice, but a MySQL upsert already runs in a
  transaction of its own, so a deadlock victim has written nothing.
- **A deadlocked upsert inside a transaction returns `data.deadlock`** on MySQL and SQL Server, so `InTransactionAsync`
  runs the block again. It returned `data.rollback_failed`, because the database had already rolled back the savepoint
  the upsert ran under.

## 5.0 upsert deadlocks

### Fixed

- **`InsertIgnoreAsync` and `UpsertAsync` no longer fail with `data.deadlock` under concurrency on MySQL.** Since audit
  round 5 writes are not repeated, and MySQL locks the gap a new key falls into, so concurrent new rows (even with
  different keys) could deadlock. An upsert runs again after a deadlock when that cannot apply anything twice: it is
  atomic, or it writes one row and only sets values. Increments, concurrency tokens and multi-row batches that are not
  atomic still return `data.deadlock`.

## 5.0 audit round 6

### Behaviour changes

- **`InTransactionAsync` also runs the block again when the commit is refused** with a deadlock, serialization failure or lock timeout (PostgreSQL reports serializable conflicts there). An unconfirmed commit is never retried. `RollbackAsync` after a refused commit succeeds instead of reporting an error.
- **A replica whose replication has stopped is never used,** also with `maxReplicaLagMs: 0`, which turned that check off along with the lag limit.
- **Schema sync on a database server needs `MaxPoolSize` 2 or more and says so.** With a pool of one it waited for its own connection until the timeout.
- **A cancelled bulk insert returns `data.cancelled`** instead of `data.bulk_failed`.

### Fixed

- **`DecrementAsync` works on unsigned columns.** It added the negated value, which wraps for `uint` and the like.
- **`DateTime` values are always UTC when read.** Drivers that return no kind (SQL Server) gave `Unspecified` for a plain `DateTime` property or projection, but `Utc` for `DateTime?`.
- **Tables that reference each other can be created.** Schema sync and the schema script create the tables first and add the foreign key that closes the cycle afterwards.
- **A nullable number can become a required text.** The replacement for NULL was written before the column had its new type. New required JSON columns get `{}` for existing rows.
- **Several processes can start on an empty database at once.** The loser of the race to create a system table reported an error.
- **`UpsertManyAsync` accepts the same key more than once** on PostgreSQL and SQL Server: the later row wins, as on the other databases. Upserts also work in a table named `excluded`.
- **`ForUpdate()` with a join and `CountAsync`** works on PostgreSQL.
- **A batch statement may end in a line comment.** It hid the separator and the next statement with it.
- **`double.PositiveInfinity` and `NaN` in a filter** are sent as parameters instead of as a word in the SQL.
- **Database cache bus:** a damaged row no longer blocks every later invalidation, and an invalidation with more tags than fit in a row reaches every connection and keeps the application's own tags. It kept only the first tag's connection.
- **A lock timeout of `TimeSpan.MaxValue` waits** instead of giving up at once.
- **A migration that throws an `OperationCanceledException` of its own** (an HTTP timeout) returns `data.migration_failed` instead of throwing.
- **Missing configuration values are reported by validation** (`provider`, `defaultConnection`, a replica or connection that is null, a negative `connectionLifetimeSeconds`) instead of failing with an exception.
- **A converted type passed as `object` to interpolated SQL** uses its converter.

### Performance

- The N+1 detector no longer takes every lock of its dictionary for each command.

## 5.0 audit round 5

### Behaviour changes

- **Deleting a row whose nullable concurrency token is null checks the token.** `DeleteAsync` left it out of the `WHERE`, so it deleted any version. It now requires the stored token to be NULL as well, like an update does, and returns `data.concurrency` otherwise. To delete without a check use `DeleteByIdAsync`.
- **Raw SQL containing an executable comment (`/*! ... */`) is not treated as a plain read.** It runs as a write on the primary and is not cached or retried; `SqlIntent.Read` still overrides this.
- **Cached result readers throw `InvalidCastException` for NULL** in `GetInt32`, `GetString`, `GetFieldValue<int>` and the other typed getters, as a driver's reader does. They returned 0, false or an empty text.
- **A failed seed keeps the error code of what went wrong** (`data.duplicate_key`, `data.commit_unconfirmed`, ...) instead of always `data.validation`. A seed that throws is still `data.validation`.

### Fixed

- **`Contains` on something that is not a collection is refused** with `data.translation_failed`. A `range.Contains(x.Value)` of a type of your own was translated as an empty list, so `Where` matched nothing and `!Contains` in a delete matched every row.
- **A unit of work links an existing child to a new parent** whose key the database generates. The link was dropped without an error and the child kept its old foreign key. The key of an added entity can also be changed until it is saved.
- **A unit of work can save again after a commit the database refused** (a deferred constraint) or that was cancelled before it was sent. Only `data.commit_unconfirmed` still needs a new scope.
- **`[DataRow]` structs with settable properties are filled.** The reflection path set the values on a copy, so every row came back as `default`.
- **Partial updates and upserts with `UpdateProperties` keep `[UpdatedBy]` when there is no current user.** They overwrote it with the value of the entity passed in, often null. Setting `[UpdatedBy]` in `UpdateAsync(x => new T { ... })` no longer writes the column twice, which PostgreSQL and SQL Server refuse.
- **Bulk inserts report `data.commit_unconfirmed`** instead of hiding it in a `data.bulk_failed`, so a caller does not insert the rows twice.
- **Session state changes hidden from the raw SQL check are found:** after a line comment ended by a bare carriage return, in PostgreSQL tags such as `$_$`, in `"pg_temp"` with quotes, and in assignments to `@p0`.
- **`ForUpdate()` with `CountAsync`, an aggregate or `Distinct`** works on PostgreSQL, and `Skip(...).Select(...).Distinct()` without an order works on PostgreSQL and SQL Server.
- **Enums in interpolated SQL** are sent as their number. PostgreSQL refused them.
- **An exception during the trial call of a half-open circuit breaker** no longer leaves the breaker rejecting every later command. A stream that fails while opening always returns its connection.
- **Logical backups read all tables from one snapshot,** so rows committed while the backup runs cannot be in one table and missing in another. Writers are not blocked. SQL Server needs `ALLOW_SNAPSHOT_ISOLATION ON` for this; without it tables are read one after the other, as before.
- **A seed that throws `OperationCanceledException`** returns an error instead of throwing: `data.cancelled` when the caller cancelled.
- **A changed `Collation` without a character set is a schema difference** (Full level) where the catalog's collation is read: MySQL and SQL Server. The schema fingerprint of tables that declare one changes, so they are compared once more at the next sync.
- **Column defaults in a backup manifest are checked more strictly.** Calls of bracketed names (`[dbo].[f]()`), qualified names and a comma outside parentheses are refused.
- **Source generator:** properties and parameters named with a keyword (`@class`) compile, and types whose generated file names were the same (`A.K_B` and the nested `A.K.B`, or names that differ only by case) no longer stop the generator.

### Performance

- Bulk inserts allocate 57% less on SQL Server (3,000 to 1,280 bytes per row of 10 columns) and 74% less on PostgreSQL (2,740 to 710). The time is unchanged.
- One statement plan serves every tenant, unless a registered filter applies to the entity. With more than 8 active tenants no plan was reused; a query now allocates 4.5 KB instead of 6.2 KB there.
- Replicas are probed at the same time, so one that does not answer does not delay the others.
- The source generator does not write its files again after an edit that changes no entity.

### Added

- For provider authors: `DataProvider.BeginSnapshotAsync`, `ITypeMapper.GetStoreValue`, `IErrorClassifier.IsCancellation`, `SqlDialect.LocksComputedRows` and `SqlDialect.CanReadBack`, all with defaults. `data.returning_refused` is the error for raw SQL that uses `OUTPUT` on a SQL Server table with triggers.

## 5.0 result caching and data integrity

- Writes retry only connection opens. Transaction callbacks retry contention failures only after successful rollback. Commit attempts are never replayed. An uncertain commit returns `data.commit_unconfirmed` with the underlying error when available.
- Failed savepoint recovery blocks further work and commit. Tracked saves report `data.rollback_failed` with both causes. Joined tracking scopes reject use after the transaction ends.
- SQLite rechecks migration history under the writer lock. Cancelled migration delegates return `data.cancelled`. Failed nontransactional migrations invalidate potentially stale cached results.
- Cache delivery and cleanup failures have a diagnostic counter. The database cache bus retries failed deliveries on the next poll.

- Compiled queries can opt into scalar argument keys to defer SQL parameter binding until a miss.
- Query cache policies can select XXH128, verified XXH3-64, SHA-256 or experimental MeowHash128.
- Soft deletes advance numeric concurrency tokens. Set-based setters apply the target column converter to captured and literal values. Joined hierarchy writes roll back both rows on failure inside a caller-owned transaction.
- Repository paging validates the maximum page size. Grouped and joined queries reject negative offsets and limits.
- Schema sync reports ordered primary-key changes as pending and compares the target schema of each foreign key. Type widening requires compatible modifiers.
- Database cache invalidations preserve multiline tags.

## 5.0 backup and query fixes

- Logical backups read through the caller's transaction. Server providers reject cyclic foreign-key graphs before logical export or target replacement.
- First-row terminals respect `Take(0)`, including compiled and projected queries. `UpdateAndGetAsync` batches locked keys within driver limits and rolls back a failed batch sequence.
- Each compiled query retains up to 256 combinations of terminal, tenant, filters, read preference and transaction state per root database. Evicted combinations are planned again on demand.
- Added `SqlTextTemplate` for repeated raw commands with fresh scalar parameters, including batch parameter renumbering.

## 5.0 cache and read-path performance

### Changed

- **Cache hits take no lock and scale across threads.** The result cache runs on CL.Common's new cache engine: a hit no longer takes the cache's lock or updates shared counters. Compiled-query hits on 16 threads: 16 million per second (4 million before). No public API changed. What can be noticed:
  - **A write only keeps out the results it affects.** A result that was being read while a write committed is not stored, so it can never be served after that write. This used to apply to every result being read at that moment, whatever its tables; now only to results that read a table (or carry a tag) the write touched. Under steady writes to other tables, results are cached at the first read instead of after several.
  - **Warm and shielded results are served like ordinary ones** once they are tracked (`Refresh`, `InvalidateOnWrite = false`): a hit builds no loader. The time of the last use that `IdleRefreshes` counts from is kept in steps of 1/16 of the refresh period.
  - **`cl.data.cache.hits` and `cl.data.cache.misses` are observable counters** (same names, units and meaning). They are read from the caches when a listener collects, instead of being incremented on every hit.
  - Eviction order, sliding expiration steps and the clock follow CL.Common's cache (see its changelog): a full cache drops results that were not read recently, not exactly the least recently used one.
  - `DataCache.Statistics` counts cache lookups only; the refresh loop's own look at an entry is no longer counted as a hit there.
- **An entity-cache hit no longer builds the row's tag.** `GetByIdAsync`/`GetByKeyAsync` return a cached row before the `entity:{table}:{key}` tag string is made (only a read from the database needs it): 320 B per hit, 448 B before.
- **New, opt-in: `CachePolicy.ShareInstances` and `DataCacheConfig.EntityCacheShareInstances`.** Hits return the same entity instances to every caller instead of fresh copies: about 0.2 µs and 280 B for a compiled query by key (0.5 µs and 408 B with fresh copies). Off by default, and for read-only data only: a shared entity that one caller changes is changed for all. A list result is a new list with shared elements. Shared and fresh results are separate cache entries.
- **Rows are read with fewer calls into the driver and without boxing.** Text and byte columns take one driver call per value (three before: null check, type check, read); on SQLite each of those is a call into the native library, and a 100-row entity list went from 109 µs to 91 µs (Dapper: 81 µs). Integer columns read into a smaller integer or a boolean (every `int`, `short`, `byte` and `bool` property on SQLite) and nullable properties (`int?`, `decimal?`, `Guid?`, ...) are no longer boxed: a 100-row list of an entity with two `int` properties allocates 18.3 KB (27.9 KB before; Dapper 21.1 KB). A column's registered converter is looked up once per registration change, not once per value.
- **Projections build rows with compiled code.** `Select(x => new Dto { ... })`, constructors, records and anonymous types read each value with its own type and call the constructor and setters directly, compiled once per result shape. Before, every row went through an argument array, boxed values and reflection. A 100-row projection: 19.0 KB and 74 µs (26.0 KB and 89 µs before; Dapper 17.1 KB and 61-67 µs). Under Native AOT, where code cannot be generated at run time, rows are built by reflection as before.
- **Ordinary queries reuse their SQL (statement plans).** `db.Query<T>()...ToListAsync()` and `FirstOrDefaultAsync()` keep the SQL they rendered, per database and query shape; the next query of the same shape only reads its captured values and binds them, as a compiled query does. Before, only the translation of each lambda was reused and the statement was assembled and rendered on every call. A cached hit of `Query().Where(...).WithCache().FirstOrDefaultAsync()`: 1.6 KB and about 1.3 µs (2.9 KB and 2.4 µs before); an uncached lookup by key allocates 1 KB less. The SQL and parameters sent are the same as before (checked by a conformance suite on every provider). Queries with subqueries, locking reads and shapes that depend on their values in ways a plan cannot describe are built as before, and `QueryPlanCache.Enabled = false` turns statement plans off too.
- **A cache hit returns before a command is built.** First-row, list and scalar reads look in the cache with the key alone; a hit no longer creates the command context, goes through the asynchronous read path or allocates a reader. Column positions of a cached result are matched by name once per result instead of on every hit. A compiled-query hit: 432 B and about 0.5 µs (680 B and 0.8 µs before).
- **Cache keys are built without text.** The key of a cached read was a string of the SQL and every parameter, built and hashed on each call. It is now written as bytes on the stack, and compiled queries and key lookups carry the hash of their SQL. Keys tell apart everything they did before (value types, array elements, policies, databases).

### Fixed

- **`DataCacheConfig.MaxEntries = 0` and `MaxMemoryMb = 0` mean "no limit", as documented.** Creating a `DataCache` with either set to 0 threw `ArgumentOutOfRangeException`.
- **`IgnoreFilters` also skips translating the ignored filters.** A query translated every standing filter before dropping the ignored ones, so a filter that cannot be translated for an entity failed queries that had excluded it. Queries without `IgnoreFilters` no longer translate their filters twice.

## 5.0 audit fixes

- Cached reads honor command policies. Slow-query diagnostics hide SQL and plans by default and limit background captures to one per node. Logical backups validate definitions before export. Quoted case-sensitive column names and unsigned enum cursor keys round-trip.

## 5.0 cache key and cursor fixes

### Fixed

- **Queries that differ only in cache policy no longer share a cached result.** The key covered the SQL and parameters but not the policy, so a result stored by a dashboard with `InvalidateOnWrite = false` (or a refresh period, a longer TTL or other tags) could be served to a default-policy caller after a write that should have dropped it. The policy's freshness settings are now part of the key; the default policy adds nothing, so its lookups cost the same.
- **Cursor paging works on `byte[]` and `char` sort keys.** A binary key (for example a `rowversion`) was written into the cursor as the text `System.Byte[]`, so the next page compared the column with that string. Binary keys now travel as base64. A cursor produced by an earlier version for such a key returns `data.invalid_cursor` instead of being used as a string.

## 5.0 ORM and cluster recovery

- Added a dedicated CodeLogic Data documentation section with a runnable SQLite order example, ORM and migration guides, and a native cluster recovery walkthrough.
- Added opt-in fluent mappings, hierarchy reads, batched graph loading, unit-of-work saves and LINQ queries.
- Added table-level mappings for ordered composite and cross-schema foreign keys.
- Added provider-specific model snapshots for offline migration scripts.
- Added opt-in native writer verification and checkpoint-gated replica routing.
- Rewrote the CL.Data docs as a learning path (basics to operations) with runnable samples, and added a features page with an EF Core / Dapper comparison and limitations.

### Fixed

- **A commit the server could not confirm has its own code, `data.commit_unconfirmed` (kind Conflict).** It was `data.unavailable`, the code for "server down, nothing ran", so a caller retrying unavailable errors could apply the write twice, and the failure counted toward the primary's circuit breaker. It is neither retried nor counted now. Reconcile the outcome before retrying.
- **A unit of work created on a transaction view can save.** `SaveChangesAsync` always began its own transaction, which failed inside an existing one. It now joins the caller's transaction under a savepoint: a failed save rolls back to the savepoint only, and the caller still commits.
- **A LINQ `Join` keeps the order of its sources.** `AsQueryable` dropped the left side's `OrderBy` when joining. Rows now come in the outer sequence's order, then the inner one's, as in LINQ to Objects.
- **A left-joined row can be compared with `null`.** `Where((c, o) => o == null)` failed with `data.translation_failed`; it now tests the joined table's first key column, so `o == null` keeps the rows without a match and `o != null` those with one.
- A captured `Func` used as a navigation `Any` predicate returns `data.translation_failed` instead of throwing `InvalidCastException`.
- **A verified writer that cannot be opened reports why.** Every candidate's failure was discarded behind a generic "could not establish writer authority". When no candidate connected, the driver's own error is returned now (for example `data.access_denied`), otherwise `data.unavailable` lists each candidate's outcome in `Details`.
- An open that fails with `data.access_denied` is no longer retried and no longer counts toward the circuit breaker.

## 5.0 restore, transaction and paging fixes

### Fixed

- **`DataCache.RefreshAsync` no longer hides a write that finishes while it reloads.** It read the warm results first and stored them afterwards, so a write that committed in between was followed by the rows from before it, and a result with `InvalidateOnWrite = false` lost its "reload at the next tick" mark as well. A result whose tables were written during the reload is now left dropped (the next read loads it), or, with `InvalidateOnWrite = false`, kept due for the next refresh tick. `RefreshAsync` counts only the results it stored as fresh. Writes to other tables do not affect the refresh.
- **Restore refuses an incomplete backup.** A rows file that ended early restored "successfully" with rows missing, a short row was filled with NULLs and a long one was cut. Every row must now have exactly one value per column and every file exactly the number of rows the manifest lists; otherwise the restore returns `data.validation` and the tables stay as they were (on MySQL this is checked before anything is dropped).
- A `manifest.json` that is not valid JSON (cut short, edited by hand) returns `data.validation` instead of throwing.
- **A completed transaction no longer hands out its connection.** After `CommitAsync` or `RollbackAsync`, a native bulk copy, `WithConnectionAsync` or a streamed query on the transaction's database view ran on the connection outside any transaction. They now return `data.validation` (a stream throws `DataQueryException`), as other commands already did.
- **Cursor paging returns `data.validation` when a sort column is excluded** with `Exclude(...)`. The next cursor was built from the property's default value, so pages repeated or skipped rows.
- Cursor paging works when a text sort value contains the U+001F control character (the next cursor was rejected as invalid). Cursors issued before stay valid.
- **A failed `DataBatch` shows no results.** Results became readable one by one while the batch was read, so after a late failure, or a failed rerun of a batch that had succeeded, `BatchResult.Value` returned a partial or old result instead of throwing.
- A query built with `ReadFrom(ReadPreference.Primary)` keeps its batch on the primary.
- **Restore refuses a rows file whose header does not list every column of the table.** A header with no columns restored "successfully" with zero rows, and one that left a column out lost that column's values. A column listed twice is refused too.
- **Migration history, schema-sync state, seed history and the cache bus table are read and written in the schema they are created in.** They were created in the configured default schema but used by unqualified name, so with a schema outside the session's search path (PostgreSQL) or a login with another default schema (SQL Server) the table was not found, or a table of the same name in another schema was used instead.
- A backup with two tables whose names differ only by case (PostgreSQL `"Users"` and `users`) threw `ArgumentException`.
- A restore refuses an integer outside its column type's range (`data.validation`) instead of wrapping it into another number.
- A manifest whose entry names another table than its definition, lists a table twice, or gives two tables the same rows file is refused before anything is dropped.
- `ToPagedListAsync` returns `data.validation` for a page that cannot be skipped to (the offset overflowed and a wrong page was read) and for `pageSize` of `int.MaxValue` (it threw).
- **String concatenation in a query treats NULL as an empty string, as .NET does**: `x.Description + "x" == "x"` now matches rows where the description is NULL (`COALESCE(…, '')` around each operand).
- `string.IsNullOrWhiteSpace` in a query also counts tabs, line feeds, carriage returns, vertical tabs and form feeds as blank (spaces only before). Other Unicode white space still counts as text.
- A typed batch item built with `ReadFrom(ReadPreference.ReplicaOnly)` keeps that requirement; together with a primary-only item the batch returns `data.validation`.
- Migrations, schema sync and seeding return `data.validation` at once on a pooled connection with `MaxPoolSize` 1 where the provider has advisory locks (they waited for a second connection until the pool timed out). They need at least 2.

- **A cached row hands out its own copy of a `byte[]` (or other array) value.** Every cached read returned the same array, so changing the bytes of one returned entity changed what the next cached read returned.
- **Cached queries with `TimeOnly` parameters that differ in seconds or fractions no longer share a cache entry** (the key held hours and minutes only), and neither do entity-cache keys of a `TimeOnly` key column.

### Added

- `Sql.Table(name, schema)` for a schema-qualified table name in interpolated SQL.

### Changed

- **`DataBatch.Add` and `Count` refuse a query of another database or another transaction** (`data.validation` from `ExecuteAsync`). The batch runs every query on its own connection, so such a query silently ran against the wrong database, or outside the transaction it was built in. Views of the same database (`ForTenant`, `ReadFrom`) are accepted.
- Rows files of a backup must be plain files directly in the backup directory: a manifest entry with a directory in its name, or a rows file that is a link, is refused.
- `ServerDatabaseAdmin.DropAsync` calls the new `ReleasePools(serverConnectionString, database)` hook before dropping.

## 5.0 follow-up fixes

### Fixed

- **`AnyAsync` counts the rows left after `Skip`,** as in .NET: `Skip(5).AnyAsync()` asks whether there is a sixth row (in the query's order, or key order). It ignored `Skip` and answered for the whole query. `Take(0).AnyAsync()` is false without a query.
- The mapping analyzer checks a `[CompositeIndex]` inherited from a base class (unknown property names were only found at run time).
- MySQL `ON UPDATE CURRENT_TIMESTAMP` and the SQLite default of an added Guid column: see CodeLogic.Data.MySql and CodeLogic.Data.Sqlite.

### Added

- `ColumnSchema.OnUpdateSql` (MySQL, read from the catalog, optional in backup manifests) and `ColumnSchema.IsGuid` (model schemas). Neither is compared by the schema diff.

## 5.0 correctness update

### Fixed

- **A committed transaction is never reported as failed.** `CommitAsync` ran the cache invalidation inside the same `try` as the database commit, so an exception from a `DataCache.Invalidated` subscriber came back as a failed commit, and a caller that retried applied the work twice. Subscribers now run isolated from the write and from each other. When the outcome of a commit is unknown (the connection dropped), the written tables' cached results are dropped as well.
- **A cached read can no longer bring back data from before a write.** A load that raced a write could store its result after the invalidation had finished, and a read that started after a write could join a load that had started before it. Results are now published under the same lock as invalidation, and loads are shared only within one invalidation generation.
- **`Contains`, `StartsWith` and `EndsWith` with another column as the search text match it literally**, as in .NET: `Name.Contains(row.SearchText)` no longer treats a stored `%` or `_` (or `[` on SQL Server) as a wildcard. The column is escaped in SQL with nested `REPLACE` calls (`SqlDialect.EscapeLike(SqlExpr)`).
- `DataCache.RefreshAsync` also drops the key lookups of the refreshed tables, as `Invalidate` does.

#### Queries compute what .NET computes

- **Division keeps its .NET meaning.** `x.Stock / 2.0` and `(double)x.Done / x.Total` were written as integer division on PostgreSQL, SQL Server and SQLite (7 / 2.0 gave 3); a double or float literal now keeps its fraction (`2.0`) and an integer operand of a fractional division is cast. Integer division on MySQL uses `DIV` (`/` gave 3.5 there, so `x.Stock / 2 == 3` missed the row).
- **`(int)x.Price` and `(long)x.Price` discard the fraction** on every database; before, the cast was dropped from the SQL.
- **`Math.Round` rounds midpoints to even, as in .NET** (`Math.Round(2.5m)` is 2). `MidpointRounding.AwayFromZero` gives plain SQL `ROUND`; other modes are a translation error. Rounding a double works on PostgreSQL (there is no `round(double precision, integer)`) and no longer follows the platform's float rounding on MySQL. `SqlFn.Round` keeps SQL rounding (away from zero).
- `QueryBuilder.AverageAsync` over an integer column no longer truncates on SQL Server.
- **Cursor paging works with typed-id keys and with `DateOnly`, `TimeOnly` and `TimeSpan` sort columns** (page two returned `data.invalid_cursor` or bound the wrong value). `UpdateAndGetAsync` works for entities with a typed-id key.
- `-(-x.A)` is written `-(-"A")`; `--"A"` started a SQL comment.
- `SqlFn.BucketUtc(x.At, x.Minutes * 60)` parenthesizes a computed bucket size.

#### Read-your-writes, caching and background jobs

- **Reads stay on the primary after a transaction commits.** The `StickyAfterWriteMs` window started when each statement ran, not at the commit, so a read right after a long transaction could go to a replica that did not have the rows yet. The window now starts at the commit (also when its outcome is unknown), after a native bulk copy and after `WithConnectionAsync` used a primary connection.
- **A cancelled request no longer fails the other requests waiting for the same cached query.** Each caller observes only its own cancellation; a waiter whose shared load was cancelled by another caller loads again.
- `InTransactionAsync` returns `data.cancelled` when it is cancelled while waiting to retry; it threw `OperationCanceledException`.
- **The database invalidation bus no longer skips messages that commit out of order.** Ids are assigned at insert time, so a row could become visible after a higher id had been read. Polls now read a 10-second overlap again and skip what they have applied. A message that commits later than that is still missed; its entries live until their TTL.
- **A live `data` config change moves the background jobs with the connections.** The invalidation bus kept using the retired database (publish and poll failed silently about 30 seconds later), and replica probes of a removed or changed connection kept running. A failed bus poll is now reported through the scheduler once per outage.
- **Caches of single connections (`cacheEnabled` on a connection while `data.cache.enabled` is off) get the refresh loop and the invalidation bus.**

#### Replicas and sessions

- **A replica with its own `connectionString` connects to that server.** The primary's host, port, user name and password were written over it, so "replica" reads ran on the primary with the primary's credentials. A replica without a connection string still starts from the primary's settings; a replica's own `host`, `port`, `username` and `password` apply on top either way. `NodeEndpoint.Host` is null for a replica that only has a connection string.
- **Multi-row inserts report the right identities when `auto_increment_increment` is above 1** (Galera, group replication): see CodeLogic.Data.MySql.
- The session-state classifier treats MariaDB `/*M! ... */` comments as executable and follows PostgreSQL's nested block comments; on the other databases a block comment that contains `/*` makes the statement count as "may change the session" (servers disagree where it ends).

#### Schema sync

- **A removed property with `[ForeignKey]` and `[Index]` can be dropped.** The index of a foreign key that is no longer in the model was protected, so SQLite's rebuild recreated it on the missing column and SQL Server refused `DROP COLUMN` (error 5074) on every sync. Such an index is now dropped with its key at Additive or higher and reported as pending at Safe (this includes the key index MySQL creates itself).

#### Backup and restore

- **Restore checks everything before it drops a table,** and **is one transaction on PostgreSQL, SQL Server and SQLite**: the manifest, the DDL, and every rows file and its columns are checked first, and any later failure rolls back to the tables as they were. On MySQL (no transactional DDL) every row is parsed first and the tables are dropped in one atomic statement.
- **Restoring a parent table on SQLite no longer deletes or nulls the rows that reference it.** Restore runs with foreign keys off and checks them before the commit; a restore that would leave rows without their parent is rolled back with `data.foreign_key_violation`. On the other databases a table referenced by tables outside the backup is refused and nothing is changed (before, the other tables of the backup were already gone).
- Restore clears the sync fingerprint of the restored tables, so the next sync compares them with the models again.
- Restore leaves out columns the database fills itself (SQL Server `rowversion`).
- Unique indexes over nullable columns keep their NULL filter through backup and restore on SQL Server; backups made before this get the filter from the columns' nullability.

#### Generated mapping

- **Entities that inherit an init-only property materialize** (`MissingMethodException` before; reflection mapping worked). An init-only property declared in a generic base type falls back to reflection mapping with warning CLD001.
- Attributes inherited from a base class or an overridden property (`[CompositeIndex]`, `[Column(Primary = true)]`, `[Ignore]`) are part of the generated map, as they are with reflection mapping.

### Changed

- **`Take` and `Skip` before `Join`, `GroupBy`, `SumAsync`, `MinAsync`, `MaxAsync` or `AverageAsync` return `data.validation`.** They were silently ignored, so the join, group or aggregate covered every row. Page the joined or grouped query instead, or filter with `Where`. `CountAsync` still ignores paging, as documented.
- **`RestoreAsync` inside a transaction returns `data.validation`**; it runs in its own.
- On SQLite a restore fails when `PRAGMA foreign_key_check` reports a violation, including one that was there before.
- Cursors issued by earlier versions for a sort column with a value converter (other than an enum) are not accepted; request the first page again.
- `WithConnectionAsync` on the primary starts the read-your-writes window, whether or not the caller wrote.

### Added

- `Math.Round(x, MidpointRounding)` and `Math.Round(x, digits, MidpointRounding)` translate (`ToEven`, `AwayFromZero`).
- Backups record SQLite's `AUTOINCREMENT` high-water mark (`BackupTable.IdentityHighWater`, optional in the manifest; format version stays 1).
- Provider extension points: `DataProvider.IdentityStepSql`; `SqlDialect.IntegerDivideOperator`, `IntegralDecimalsAreIntegers`; `SqlBinaryOperator.IntegerDivide`; `SqlFunction.CastInteger`, `CastBigInteger`, `CastDouble`, `CastDecimal`, `RoundDouble`, `UtcOffset`; `SqlWriter.Operand`; `SqlLexicon.NestedComments`; `DdlGenerator.BackupColumn`, `RestoreValue`, `Insertable`, `IdentityHighWaterSql`, `IdentityInsertTeardown(table, highWater)`; `IndexSchema.NullFilterKnown`. `SqlWriter.FormatNumber` writes `2.0` for a whole double or float.

### Known limits

- SQL keeps its own NULL rules: `x.A != x.B`, `!list.Contains(x.A)` and `WhereNotIn` do not match rows where the column is NULL, and comparing two columns never matches two NULLs. Add `|| x.A == null` where those rows are wanted.
- `AnyAsync` ignores `Skip`.
- A backup holds columns, keys, indexes and foreign keys. Computed columns come back as plain columns on SQL Server and MySQL and are refused on PostgreSQL; CHECK constraints (other than a JSON column's) and triggers are not part of it.

## 5.0 schema and diagnostics update

### Added

- **Native array and range functions:** `SqlFn.Array` (`Contains`, `ContainsAll`, `ContainedBy`, `Overlaps`, `Length`) and `SqlFn.Range` (`Contains`, `ContainsRange`, `ContainedBy`, `Overlaps`, `Adjacent`, `IsEmpty`) translate to native SQL, with analyzer support. PostgreSQL implements them; other providers reject them at translation time.
- **`includeSensitiveErrorDetails`** connection option (default `false`): appends the raw driver messages to `Error.Details` for trusted troubleshooting.
- **Column storage hints are applied:** `[MySqlColumn(Charset = ...)]` and `[SqlServerColumn(Sparse = ...)]` are no longer obsolete. They are part of the schema fingerprint and compared with the database. Changing them on an existing column needs Full schema sync.
- Entities whose only column is a generated identity can be inserted, also in batches and through bulk copy (which uses the INSERT fallback).
- Provider extension points: `ProviderCapabilities.MaxInsertRows`, `DataProvider.GetColumnCharacterSet` / `GetColumnSparse`, `DdlGenerator.RequiresLiveSchema`, `SqlDialect.TryGetQueryFunction`, `SqlQueryMarkerAttribute`, `TableSchema.NativeMetadata` (never serialized, not part of portable backups).

### Changed

- **Error details no longer contain raw driver messages by default.** They keep the stable CL.Data error code and structured driver data (error numbers, SQLSTATE, PostgreSQL constraint names). An invalid connection string names the option that is wrong without echoing its value. Set `includeSensitiveErrorDetails` to get the driver text back.
- **Unique indexes keep their declared key** on providers without `INCLUDE` (MySQL, SQLite): covering columns are no longer appended to a unique key, which weakened the constraint. Existing widened indexes are replaced at Additive or Full sync, and the key values must be unique.
- An index that has the name of an existing index but another shape replaces it (drop, then create) at Additive or Full sync; before, the create failed.
- Schema sync and `IMigrationContext.ApplyAsync` generate the plan against the live table where the provider needs it (SQLite) and return changes the provider cannot make as `data.unsupported` instead of throwing.

### Fixed

- Multi-row inserts and the bulk fallback respect a provider's maximum row count per INSERT (SQL Server: 1,000), next to the parameter limit.
- `BulkOptions.ChunkSize` below 1 is a validation error, returned before the input is enumerated.
- The cache of parameter names grows safely when several threads render at once.

## 5.0 dependency refresh

- Build the bundled source generator with Roslyn 5.12.0, matching the .NET 11 SDK compiler. The generator remains part of this package.
- Keep legacy PostgreSQL multiplexing configuration readable. The updated PostgreSQL provider uses regular connection pooling.

## 5.0 maintenance update

### Performance

- **First-row reads avoid temporary lists:** ordinary and compiled `FirstOrDefaultAsync`, and repository key lookups with user filters, read the first entity directly through the existing command and cache pipeline. Ordinary first-row queries also avoid copying the query builder just to apply their one-row limit. SQL, parameters, filters, cache invalidation and interceptor handling are preserved.

### Fixed

- Require every applied migration above a rollback target to be registered and reversible before changing the database.
- Track related-table dependencies for all cached compiled query terminals, keep primary and replica cache entries separate, and replay retained database cache-bus messages on the first poll.
- Invalidate cached results after a failed bulk copy that may have committed rows, and support nullable sort columns in cursor paging.

## 5.0 (2026-11-10)

### Breaking

- **`ConnectionResetMode` replaces `MySqlConnectionReset`:** one enum (`WhenDirty`, `Always`, `Never`) for `mySql.connectionReset` and the new `postgreSql.connectionReset`. Configuration values are unchanged; C# code that names the old type must use the new one.

### Security

- **Bookkeeping reads use the primary:** schema sync state, migration and seed history, the database cache bus and every schema introspector (`ReadTableAsync`, `ListTablesAsync`) read the primary, whatever the read preference. Before, with replicas and the default `PreferReplica`, a lagging replica made startup sync try to create `cl_data_schema` a second time and let a second node re-apply migrations despite the advisory lock.
- **Raw SQL that writes runs as a write:** `SqlQueryAsync`, `SqlReadAsync`, `SqlScalarAsync` and `DataBatch.Sql` classify the statement conservatively (`SqlIntent.Auto`). Only a single plain `SELECT`, `WITH ... SELECT`, `VALUES` or `SHOW` is a read; anything else (`INSERT ... RETURNING`, data-modifying CTEs, `SELECT ... INTO`, `FOR UPDATE`, `EXEC`, several statements, ...) runs on the primary, is not retried once sent (no duplicate inserts after a transient error), and drops the connection's cached results. New overloads take an explicit `SqlIntent` (`Read`, `ReadPrimary`, `Write`, `SideEffect`); mark a `SELECT` that calls a function with side effects (`nextval`, `GET_LOCK`) as `Write` or `SideEffect`. **Behaviour change:** a raw non-`SELECT` statement through these APIs no longer goes to a replica and now clears the connection's cache.
- **Backup restore checks the manifest (breaking for unusual schemas):** `Backup.RestoreAsync` refuses (`data.validation`, before anything is dropped) a `manifest.json` whose store types, collations, defaults or table options are not plain values, and rows files outside the backup directory. Before, these were written into `CREATE TABLE` as they were, so anyone who could write the backup directory could run any SQL, and `file` could point anywhere. Store types must be a type name with an optional size and modifiers (`varchar(64)`, `timestamp(3) with time zone`, `bigint unsigned`, `enum('a','b')`); a default may only use literals, parentheses, casts and known functions (`CURRENT_TIMESTAMP`, `now()`, `newid()`, `gen_random_uuid()`, ...). Tables with user-defined types or computed defaults cannot be restored from a logical backup.
- **Cached results of array parameters:** the result-cache key writes array and list parameters element by element (and strings with their length). Before, an `int[]` parameter was keyed as `System.Int32[]`, so two cached queries over different arrays shared one result.
- **Large `InsertManyAsync` calls keep the command pipeline:** the switch to the native bulk path (`bulkThreshold`) is skipped when the database has command interceptors or middleware, so an auditing or policy interceptor sees every insert. Before, those inserts bypassed `OnExecutingAsync`/`OnExecutedAsync` silently.
- **Endpoints never print secrets:** `NodeEndpoint.ToString()` (and the record's generated member list) shows the name, role, host, port and user, never the password or the connection string. Before, logging an endpoint printed its password.
- **Slow-query plans never re-run statements:** `captureExplainOnSlowQuery` only explains a single plain read. Before, a slow `DataBatch` (or a multi-statement raw query) had `EXPLAIN` put in front of its first statement only, so the following statements ran a second time on the background connection.

### Fixed

- **Entity cache after a transaction with mixed writes:** a transaction that updated or deleted one row by key and also ran a set-based write on the same table (a set-based update or delete, an upsert, bulk copy) left the key lookups of the other rows cached after commit, so `GetByIdAsync` could return a row from before the set-based write until the entry expired. Whether a write names its rows is now decided per write, not for the transaction's writes together. Affects 5.0.119-preview with `entityCache` on.
- **Compiled queries are planned once per database, not once per view:** a transaction's `tx.Db`, `ReadFrom(...)` and `ForTenant(...)` are views of the database, and a compiled query planned itself again for every view (translation, SQL rendering and compiling its argument readers). Inside a transaction a compiled lookup allocated 24.4 KB and took about 0.2 ms longer than outside; it now allocates 10.7 KB, like a key lookup. Plans are kept per database and, within it, per tenant, user filters, read preference and (for locking reads) transaction.
- **Packages depend on a signed CodeLogic:** published nuspecs require CodeLogic `[5.0.35-preview, 6.0.0)` (the version the libraries are built against) instead of `[5.0.0-preview, 6.0.0)`. NuGet resolved the lowest match, 5.0.28-preview, whose `CodeLogic.dll` is not strong-name signed, so projects failed with `CS0012 'Result<>' is defined in an assembly that is not referenced` unless they referenced a newer CodeLogic themselves.
- **Advisory-lock release failures are no longer ignored:** when `RELEASE_LOCK` (or `pg_advisory_unlock`) fails or does not report the lock as released, the lock's connection is reset (MySQL) before it can be reused.
- **Provider table hints are applied:** `[PostgresTable(Unlogged, FillFactor, Tablespace)]` and `[SqlServerTable(FileGroup, DataCompression)]` now shape `CREATE TABLE` (new `DdlGenerator.CreateTableKeyword` hook). They apply when sync creates a table; existing tables are not altered. `[SqlServerColumn(Sparse)]` and `[MySqlColumn(Charset)]` are still not applied and are marked `[Obsolete]` (set `Collation`, which implies the MySQL character set). Before, all of them were declared and documented but ignored.
- **Compiled queries keep `WithCache()` and `ReadFrom()`:** a compiled chain's cache policy and read preference apply to every call. Before, both were dropped silently, so a compiled query was never cached and always followed the connection's read preference.
- **`SeedAppliedEvent` is published** for every seed a `SeedRunner` applies (and forwarded to the CodeLogic event bus by `DataLibrary`). Before, it was declared and documented but never raised.
- **Replicas configured by `host` keep the primary's database and credentials** when the primary uses `connectionString` (the documented pattern): the replica starts from the primary's connection string and puts its own host, port and credentials on top. Before, such a replica connected without a database, user or password.
- **Ordered and limited set-based deletes:** `Query<T>().Where(...).OrderBy(...).Take(n).DeleteAsync(hard: true)` deletes at most `n` rows in that order (MySQL `DELETE ... ORDER BY ... LIMIT`, SQL Server and the others through a key subquery). Before, `Take` and `OrderBy` were silently ignored and **every** matching row was deleted. `Skip`, and `Take` on a soft delete, now fail with `data.validation`.
- **Set-based updates with `Take`/`Skip`** fail with `data.validation` instead of updating every matching row.
- **Covering indexes on MySQL:** `[Index(Include = ...)]` columns are folded into the desired key where the database has no `INCLUDE` (MySQL), the same way the DDL creates the index. Before, every sync saw a missing index and planned to create it again.
- **MySQL rebuilds a table once per sync, not once per column:** a table's added, modified and dropped columns go into one `ALTER TABLE` (NULL backfills first). Before, every column change was its own statement, and MySQL copied large tables once per column. New `DdlGenerator.GenerateAll(changes)` hook; scripts and sync both use it.
- **Making a column NOT NULL** first replaces existing NULLs with the column's default (or an implicit one) in the same plan, so the `ALTER` no longer fails on tables that hold NULLs.
- **Tenant isolation on writes (security):**
  - **No tenant:** updating, deleting (soft or hard, by entity or by key) or adjusting a counter on a `[TenantKey]` entity without a tenant now fails with `data.tenant_missing`, exactly like reads. Before, such writes ran unscoped and could change another tenant's row by key.
  - **Upserts:** an upsert can no longer update another tenant's row that has the same conflict key. Every dialect guards the conflict update by the tenant column (PostgreSQL/SQLite `DO UPDATE ... WHERE`, MySQL `IF(...)` per assignment, SQL Server join condition), and a pre-check reports `data.conflict` before anything is written.
  - **Inserts, upserts and bulk copy (breaking):** these also need a tenant now. Before, an entity whose tenant column was already set could be inserted for any tenant through an unscoped database. Write for a specific tenant through `db.ForTenant(id)`.
  - **Retention:** a purge from a tenant view deletes only that tenant's expired rows. Without a tenant, the purge stays the system-wide job for every tenant's rows.
- **MySQL: saving an unchanged entity:** `UpdateAsync` of an entity whose values were already stored failed with `data.not_found` on MySQL. CL.Data turns on `UseAffectedRows`, which insert-ignore needs, and with it MySQL counts only rows that changed. An update reporting no rows is now confirmed with a `SELECT 1` using the same key, tenant and token conditions. This only happens on providers flagged `ProviderCapabilities.AffectedRowsCountChangesOnly`, and only in that case.
- **Column collation hints are per provider:** a column's collation now comes only from the hint of the provider being synced (`[MySqlColumn]`, `[PostgresColumn]`, `[SqlServerColumn]`, `[SqliteColumn]`). Before, the first hint of any provider was used, so an entity with both a MySQL and a SQL Server collation sent `COLLATE utf8mb4_bin` to SQL Server. Providers implement `DataProvider.GetColumnCollation`.
- **SQL Server: unique indexes over nullable columns:** they are created filtered (`WHERE col IS NOT NULL`), so many rows may leave the column empty, as on MySQL, PostgreSQL and SQLite. Before, SQL Server treated NULLs as equal and a second row without a value failed with `data.duplicate_key`. Existing indexes are matched by shape and left as they are; drop and re-sync to get the filtered form.
- **Dropped tables are recreated by the next sync:** `Admin.DropTableAsync` forgets the table's fingerprint in `cl_data_schema`. Before, a sync without `Force` reported the dropped table as unchanged and never recreated it.
- **Mixed identity upserts:** an `UpsertManyAsync` call mixing explicit and server-generated identities is split into two statements. Before, the identity column was dropped for every row and explicit identities were replaced.
- **Streaming:** `AsAsyncEnumerable` runs through the command pipeline: interceptors, telemetry, read routing (replicas, `ReadFrom`) and retries of the open. Before, streams always opened a primary connection directly.
- **Captured `SqlFn` calls:** a `SqlFn` call whose arguments are all captured values (for example `SqlFn.BucketUtc(at, 60)` in a projection) is translated to SQL. Before, it was evaluated on the client and failed.
- **Cache hits** no longer walk the statement to find the tables it reads; the tags are worked out only when a result is stored.
- **Mixed identity inserts:** when explicit and server-generated identities are interleaved in one `InsertManyAsync` call, generated identities are written back to the right entities. Before, a generated identity could overwrite an explicit entity's identity.

- Float-to-decimal materialization preserves the float's shortest round-trip representation instead
  of promoting it to double first (for example, `0.1f` now reads as `0.1m`).
- Converter registry version increments are atomic under concurrent registration/removal. Removing a
  nullable model type now removes the underlying registration, matching converter lookup.
- Query plan variants use volatile publication so concurrent readers see fully initialized snapshots.

### Changed

- **Rows are read by position where CL.Data wrote the SELECT list:** key lookups, whole-entity queries and compiled queries no longer ask the driver for column names. MySqlConnector decodes six strings per column when one name is read, about 1.4 KB per query for a six-column entity. A MySQL lookup by key allocates 7.1 KB instead of 8.5 KB (raw ADO.NET 5.1 KB, Dapper 6.9 KB) and, under 32 parallel workers, 6.1 KB instead of 7.6 KB (Dapper 6.8 KB). `Exclude(...)`, projections, raw SQL, replayed cache entries and statements an interceptor rewrote are matched by name, as before.
- **Cheaper cache hits:** the cache key is built in a reused buffer and hashed in place, and a hit needs neither the loader nor its closure. A cached key lookup allocates 0.62 KB instead of 1.63 KB (0.69 µs), a cached 100-row filter 13.5 KB instead of 16.2 KB, and the 95% lookup / 5% update mix 1.3 KB per operation instead of 2.4 KB.
- **Leaner writes:** inserts, updates and deletes without interceptors run without a delegate, a closure or extra async frames per write, and the write executor uses pooled state machines. An insert allocates 7.9 KB instead of 9.4 KB, an update 7.7 KB instead of 9.9 KB, a changed-columns update 6.6 KB instead of 8.1 KB (Dapper: 5.5 and 4.9 KB).
- **Less work per rendered statement:** quoted identifiers and table names are remembered per dialect, and an entity's SELECT list, table tags and default schema are built once instead of per call. A LINQ count allocates 8.4 KB instead of 9.5 KB, a 100-row filter 35.6 KB instead of 38.9 KB.
- **Large inserts and the entity cache:** an insert of more than 64 rows drops the table's key lookups as a whole instead of one tag per inserted row.
- **The entity cache drops only the rows a write names (behaviour change):** key lookups are tagged with their row instead of the table, so an update, delete, increment or adjustment by key keeps every other row's lookup cached, and an insert drops a cached "not found" for its keys. Writes whose rows are not known (set-based updates and deletes, upserts, bulk copy, raw SQL, `Invalidate` with a table tag, invalidations from the cache bus) still drop every lookup of the table. Query results are still dropped on any write to their tables. A 95% lookup / 5% update workload on a hot set went from 767 µs to 191 µs per operation (14.7 KB → 2.4 KB).
- **Faster key lookups:** `GetByIdAsync` / `GetByKeyAsync` build their SELECT once per entity, dialect, naming policy and schema and only bind the key (and tenant); entities with user filters keep the general path. A MySQL lookup by key allocates 8.9 KB instead of 11.9 KB and runs within the noise of raw ADO.NET and Dapper; a cached lookup takes 0.8 µs instead of 2.2 µs (1.6 KB instead of 4.0 KB).
- **Leaner command execution:** pooled async state machines on the per-command path, no closure per read, the registered value converter looked up once per type instead of per value, cached insert column lists, and an update's match check built only when the provider needs it. Under 32 parallel workers a lookup by key allocates 7.6 KB instead of 11.7 KB (Dapper: 6.8 KB), a 100-row filter runs 9% faster and an insert 13% faster; a single insert allocates 9.8 KB instead of 11.5 KB.
- **PostgreSQL resets only dirty sessions (behaviour change):** see `postgreSql.connectionReset` in the provider docs.
- **`prepareStatements` documents what it does:** PostgreSQL auto-prepare, and on MySQL `Prepare()` in code run through `WithConnectionAsync`. Preparing CL.Data's own key lookups on MySQL was measured (no gain) and not adopted.

- **MySQL skips the connection reset round trip (behaviour change):** pooled MySQL connections are no longer reset by the driver on every open, which cost one full round trip per command (a lookup by key took about twice as long against a remote server). CL.Data resets a connection itself, before it returns to the pool, only when it may carry session state: raw SQL that is not one plain query, DML or DDL statement (`SET`, `CALL`, transaction control, user variables, `GET_LOCK`, temporary tables, several statements), connections handed to `WithConnectionAsync`, advisory locks that were not released cleanly, SQL rewritten by an interceptor, and commands interrupted by anything but a plain statement error. `mySql.connectionReset` (`WhenDirty`, the default; `Always`, the old behaviour; `Never`) chooses. Without the reset on open, a pooled connection dropped while idle fails on its first command: keep `mySql.connectionIdleTimeoutSeconds` (default 180) below any proxy's idle timeout. See the MySQL section of the provider docs.
- N+1 diagnostics use a dedicated `System.Threading.Lock` for each counting window.

### Added

- **Benchmarks:** `--quick [name]` prints bytes and microseconds per call within seconds (`CL_BENCH_TYPES=1` adds the most allocated types), and the suite gains SQLite scenarios and key lookups inside a transaction.

- **Dialect-aware raw-SQL lexing:** `SqlDialect.Lexicon` (`SqlLexicon.Standard`, `.MySql`, `.PostgreSql`) tells the raw-SQL classifiers how the server lexes comments and literals: MySQL `#` comments and `-- ` with a space (`1--1` is arithmetic), PostgreSQL dollar quotes, `[identifiers]` only on SQL Server and SQLite. A `'...'` or `"..."` literal with a backslash is ambiguous (escaping depends on `sql_mode` / `E'...'`) and makes the statement count as a write that may change the session. Before, one lexer served every dialect, so text the server runs could look like a comment or literal (for example `SELECT 1--1, ...` on MySQL, or `$x$` identifiers), and `SqlIntent.Auto` could take a write for a plain read.
- **Dirty-session tracking for providers:** `DataProvider.ResetsDirtySessions`, `ResetSessionAsync`, `DiscardSessionAsync` and `MayChangeSession` let a provider run its pool without a reset on every open and reset only connections that may carry session state. `SessionSqlRules` classifies raw SQL conservatively (single statement, neutral first word, no user variables, executable comments or listed words; CL.Data's numbered parameters are not taken for variables). New metrics `cl.data.session.resets` and `cl.data.session.reset_failures`.
- **MySQL: index changes join the table's single ALTER:** `DROP INDEX` / `ADD [UNIQUE] INDEX` become clauses of the one `ALTER TABLE` per table (with the column changes), so a table copy no longer rebuilds an index that is dropped right after, and index-only changes are one in-place pass.
- **Slow-query log includes the plan:** with `captureExplainOnSlowQuery` the captured EXPLAIN is written to the library log under the SQL (`SlowQueryWithPlan`), not only carried on `SlowQueryEvent.Plan`.
- **Schema scripts:** `db.Schema.ScriptAsync(maps, level)` / `ScriptAsync<T>()` compares the models with the database and returns the DDL table sync would run, without running it (`SchemaScript`: per-table changes, pending items, `Statements`, `ToSql()`). Generate reviewed migration scripts from the models against a copy of production; an empty script means the database matches.
- **Stale-while-refresh cache:** `CachePolicy.InvalidateOnWrite = false` keeps a result through writes to its tables and reloads it at the next refresh tick (CL.MySQL2 SmartCache pools behaved like this). `DataCache.RefreshAsync(tags)` reloads warm results in place and drops the rest. `WithCache` on `ProjectedQuery` and `GroupProjection` (after `Select`, also after `GroupBy(...).Select(...)`).
- **Scoped raw SQL invalidation:** `ExecuteSqlAsync(sql, tables)` drops only the cached results reading those tables instead of the whole connection's.
- **Whole-second time columns:** `[Column(Precision = 0)]` on a time type gives MySQL `DATETIME`, SQL Server `datetime2(0)`, PostgreSQL `timestamptz(0)`. `Precision` now defaults to `-1` (unset: the provider maximum for time types, 18 for decimals).
- New package, part of the CL.Data database framework that replaces CL.MySQL2, CL.MSSQL, CL.PostgreSQL and
  CL.SQLite in the CodeLogic 5 line. Targets .NET 11 and CodeLogic 5.
- **Errors:** `DataErrors` holds every `data.*` error code, each always paired with the same error kind
  (NotFound, Conflict, Timeout, Unavailable, Unauthorized, Validation, Internal). Messages never contain
  parameter values or secrets.
- **Events:** `DataEvent` is a closed event hierarchy (query executed, slow query, N+1, cache hit/miss, schema
  synced and drift, migration, seed, retention, bulk copy, node health, circuit state). Each event carries the
  connection, provider and node.
- **Localization:** `DataStrings`, the localizable log messages (section `data`).
- **Configuration:**
  - `data` section (`DataConfig`): named connections (`DataConnectionConfig`) with provider, server, failover hosts,
    TLS, pooling, naming policy, sync mode, performance, diagnostics, resilience and replica settings, plus typed
    per-provider options (`MySql`, `PostgreSql`, `SqlServer`, `Sqlite`).
  - `data.cache` section (`DataCacheConfig`).
  - Validation reports field paths. Connection names stay case-insensitive after loading from JSON.
- **Mapping attributes:**
  - Entity and column attributes: `[Table]`, `[DataRow]`, `[Column]` (composite keys via `KeyOrder`), `[Ignore]`.
  - Relationship and index attributes: `[ForeignKey]` and `[ForeignKey<TEntity>]`, `[Index]` (multi-column, direction,
    included columns), `[CompositeIndex]`.
  - Behavior attributes: `[SoftDelete]`, `[RetainDays]`, `[ConcurrencyToken]`, `[CreatedAt]`/`[UpdatedAt]`/`[CreatedBy]`/
    `[UpdatedBy]` and `[TenantKey]`.
  - Types: a provider-neutral `DataType` enum, plus provider hint attributes (`[MySqlTable]`/`[MySqlColumn]`,
    `[PostgresTable]`/`[PostgresColumn]`, `[SqlServerTable]`/`[SqlServerColumn]`, `[SqliteTable]`/`[SqliteColumn]`).
- **Metadata model:**
  - `EntityMap` / `ColumnMap` / `KeyMap`: composite keys are first-class. Column roles: identity, soft delete,
    concurrency token, audit, tenant, retention. Also indexes and foreign keys.
  - Names are resolved per `NamingPolicy` (AsIs, SnakeCase, CamelCase) and cached.
  - Invalid models report every problem at once.
- **Entity keys:** `EntityKey` holds single and composite key values, normalized so `5` equals `5L`.
- **Accessors:** `IEntityAccessor<T>` with an `EntityAccessorRegistry` for generated accessors.
  - Types without generated mapping fall back to reflection (compiled delegates where dynamic code is available).
  - The fallback can be switched off with `CLDataReflectionMapping=false`; Native AOT publishes switch it off by default.
- **Value conversion:** `ValueReader<T>` / `ValueConversion` handle driver differences: integers as booleans or enums,
  bytes or text as GUIDs, `DateTime` as `DateTimeOffset` (UTC), and double → decimal through round-trip text.
- **Provider contract:**
  - `DataProvider` with `ProviderCapabilities`, `ITypeMapper`, `IErrorClassifier`, connection-string building per
    `NodeEndpoint` (the primary or a replica) and a `DbDataSource` per node.
  - `DataProviderRegistry` checks the contract version of each provider.
  - `SqlDialect` base with ANSI quoting, parameter names and LIKE escaping.
- **Database and raw SQL:**
  - `Database` (one per named connection) owns a pooled `DbDataSource` for the primary and each replica.
  - Raw SQL with `SqlQueryAsync<T>`, `ExecuteSqlAsync`, `SqlScalarAsync<T>` and `PingAsync`. Raw SQL is written as
    interpolated strings (`SqlText`): every hole becomes a typed parameter, and `Sql.Identifier(...)` holes become
    quoted identifiers. Values never reach the SQL text.
  - Failures and cancellation come back as `Result` errors, never exceptions.
- **Data sources:** `InitializingDataSource` is a base for data sources that need per-connection setup.
- **Command pipeline:** every command runs through one middleware chain (`ICommandMiddleware`, `CommandContext`,
  allocation-free `CommandNext<T>`). Application `IDataInterceptor`s run outermost: they can rewrite the SQL,
  refuse a command or observe its result. Caching, routing, resilience and telemetry plug into this chain.
- **Value converters:** one conversion layer for every boundary (reading rows, entity writes, raw SQL parameters,
  scalars).
  - `ValueConverter<TModel, TStore>` with a global `ValueConverters` registry and per-column `[Column(Converter = ...)]`.
  - Typed ids implement `IDataValue<TSelf, TStore>` (static abstract members, no reflection).
  - `EnumToStringConverter<TEnum>` stores enums by name.
  - `JsonValueConverter<T>` stores JSON columns through System.Text.Json source-gen metadata.
- **Background jobs:** `DataScheduler` runs CL.Data's background work on CL.Common's `JobScheduler`, with one
  clock (`TimeProvider`), no overlapping runs and failures reported per run. CL.Data now depends on CodeLogic.Common.
- **SQL tree:** statements are closed record trees (`SqlExpr`, `SqlStatement`: select with joins, grouping,
  HAVING, paging and locks; insert with RETURNING; update; limited delete; upsert).
  - `SqlWriter` renders them through dialect hooks with exhaustive switches, adding only the parentheses that
    precedence needs.
  - Limits and offsets are parameters, so the SQL text does not change with their values.
  - Literals accept only numbers and booleans.
- **LINQ translation** (`SqlTranslator`, strict). Anything that touches a column must translate or fail with
  `data.translation_failed`; values independent of the row are evaluated once and bound as parameters.
  - **Null handling:** comparisons with null (including captured nulls) become `IS NULL`.
  - **Booleans:** boolean columns used as conditions become `= TRUE`.
  - **Strings:** `Contains`/`StartsWith`/`EndsWith` become escaped LIKE patterns.
  - **Collections:** collection `Contains` becomes `IN`. This covers C# 14+ span-bound array calls, including the
    three-argument `MemoryExtensions.Contains` that nullable and enum arrays bind to. Long lists are split, and a
    null entry in the list matches NULL rows.
  - **Converters:** compared values go through the column's converter (enums stored as text bind their names).
  - **Functions:** arithmetic, string, math and date/time functions, plus `??` and `?:`.
- **SQL functions:** `SqlFn` holds query functions that work in `Where` too, not only in projections and updates.
  - Date parts, `BucketUtc`, `UtcNow`, `Coalesce`/`IfNull`, `Least`/`Greatest`, string functions, `Like`, and generic-math
    `Round`/`Floor`/`Ceiling`/`Abs`.
  - `SqlFn.Json.Value/Exists/Contains` and `SqlFn.FullText.Match` translate to neutral function nodes that each
    provider renders.
- **Dialect hooks:** conditions and boolean literals are rendered through dialect hooks (`RenderConditionLiteral`),
  `SqlPredicates.IsPredicate` is public, and dialects declare when an upsert needs a transaction
  (`UpsertRequiresTransaction`, `UpsertParameterMultiplier`).
- **Unified write path:** `WritePlanner` plans every entity write (insert, update, soft/hard delete, delete by key,
  upsert with overwrite, increments and ignore) in one place. It covers:
  - audit columns, tenant stamping and checks, and optimistic concurrency (integer tokens bumped after success;
    rowversion tokens returned);
  - server-generated identity (`RETURNING`/`OUTPUT`, or last-insert-id);
  - batching by the provider's parameter limit;
  - cache tags (`table:` and `entity:`).
- **Write context:** `IDataUserAccessor` and `IDataTenantAccessor` supply the current user and tenant.
- **Repositories:** `db.Repository<T>()`.
  - Writes: `InsertAsync`/`InsertManyAsync` write generated identities back, `UpdateAsync` (also for selected
    properties), `DeleteAsync` (soft), `HardDeleteAsync`, `DeleteByIdAsync`/`DeleteByKeyAsync`.
  - Reads: `GetByIdAsync`/`GetByKeyAsync` (composite keys), `GetAllAsync`, `FindAsync`, `CountAsync`, and
    `GetPagedAsync`, which counts only when asked and always sets `HasMore`.
  - Reads hide soft-deleted rows and other tenants' rows. A stale update fails with `data.concurrency`; a duplicate
    unique value fails with `data.duplicate_key`.
- **Write execution:** multi-statement upserts run in a serializable transaction. Generated values come from
  RETURNING/OUTPUT, or from the provider's last-insert-id. When the provider's RETURNING does not keep insert order,
  rows with generated keys are inserted one per statement.
- **Upserts and counters:** `UpsertAsync`/`UpsertManyAsync` (conflict on the key, a unique index or chosen properties),
  `UpsertWithIncrementsAsync`, `InsertIgnoreAsync` (`InsertOutcome.Inserted`/`Duplicate`) and `InsertManyIgnoreAsync`,
  plus atomic `IncrementAsync`/`DecrementAsync`/`AdjustAsync` (generic math). Each update also writes the audit
  columns and bumps the concurrency token.
- **Query builder:** `db.Query<T>()` is immutable and translates its lambdas at the terminal call.
  - Shaping: `Where`, `OrderBy`/`ThenBy` (and descending), `Take`/`Skip`, `Exclude`, `IncludeDeleted`.
  - Subqueries: correlated `WhereExists`/`WhereNotExists`, and `WhereIn`/`WhereNotIn` (the inner entity's filters apply).
  - Reads: `ToListAsync`, `FirstOrDefaultAsync`, `CountAsync`, `AnyAsync`, `Max`/`Min`/`Sum`/`AverageAsync`.
    Aggregates over no rows return null, and sums return zero.
  - Set-based writes: `UpdateAsync(x => new T { ... })` (values may use the row's columns; audit columns are written and
    the token bumped) and `DeleteAsync` (soft unless `hard`).
- **Paging and streaming:** `ToPagedListAsync` (offset paging, count only on request), `ToCursorPageAsync` and
  `AsAsyncEnumerable`.
  - Cursor paging is keyset paging: the order is completed with the key, so ties are broken and the cost does not grow
    with depth. Cursors from a differently ordered query fail with `data.invalid_cursor`.
  - Streams hold one connection while you enumerate. A failure mid-stream throws `DataQueryException`, the one place
    CL.Data throws.
- **Projections:** `Select` projects into scalars, anonymous types, records and DTOs.
  - Projected values can be computed: arithmetic, string concatenation, comparisons, `?:` and `SqlFn` functions.
  - `Distinct()` removes duplicate results.
  - A projected column keeps its column converter, so enums stored as text come back as enums.
  - Rows are built with the constructor and setters named in the expression (no extra reflection; Native AOT safe).
- **Joins:** typed `Join`/`LeftJoin` over 2 to 5 tables, including self-joins and key-selector joins (composite keys
  through anonymous types).
  - Lambdas take one parameter per table.
  - `Where`/`OrderBy`/`ThenBy`/`Take`/`Skip`, `Select` projections, `CountAsync`, and `ToListAsync` returning
    entity tuples (null for an unmatched LEFT JOIN).
  - Joined entities' soft-delete and tenant filters go into their ON clause.
- **Grouping:** `GroupBy` takes a value, an anonymous type of columns, or a computed key.
  - `Having`, `OrderBy`/`ThenBy` over aggregates, `Take`/`Skip`, and `Select` into any projection.
  - Group lambdas receive `IDataGroup<TKey, T>`: `Key`, `Count`, `Count(predicate)`, `LongCount`, `CountDistinct`,
    `Sum`, `Average`, `Min`, `Max`, `Any`.
  - Sums of NULLs are zero, and integer averages are not truncated (SQL Server).
- **Transactions:** `BeginTransactionAsync` returns a `DataTransaction` whose `Db`, `Repository` and `Query` run
  inside it; disposing without commit rolls back. Also savepoints.
  - `InTransactionAsync` commits on success, rolls back on failure or exception, and retries after deadlocks and lock
    timeouts. Nested calls join the outer transaction.
- **Locking reads:** `ForUpdate`/`ForShare` with `LockWait.NoWait`/`SkipLocked` need a transaction.
- **`UpdateAndGetAsync`:** locks the matching keys, updates them and returns the updated rows (RETURNING where
  available). With `OrderBy`/`Take`/`SkipLocked` it is a safe job-queue claim.
- **Batches:** `db.Batch()` sends several queries in one round trip: `Add(query)`, `Count(query)`, `Sql<T>(...)`, then
  `ExecuteAsync` and each result's `Value`.
  - It uses `DbBatch` where the driver supports it, otherwise one multi-statement command with globally numbered
    parameters.
  - A planning error (such as a translation failure) runs nothing.
- **Fixes found on MySQL:**
  - Upserts qualify target columns (shared `QualifyColumns`), because the incoming-row alias has the same column names.
  - Savepoints fall back to standard `SAVEPOINT` SQL when a driver has no savepoint API.
- **Upsert fix (found on PostgreSQL):** `ON CONFLICT DO UPDATE` qualifies target columns, because PostgreSQL treats a
  bare name as ambiguous with `EXCLUDED`.
- **Grouping fix (found on SQL Server):** a condition used as a group key is grouped as a CASE value, because SQL
  Server cannot group by a predicate.
- **Breaking:** `SqlServerAuthentication.EntraPassword` was removed (deprecated by Microsoft).
- **Schema model:** `TableSchema` (columns, keys, indexes, foreign keys, options), `SchemaBuilder.FromMap` (the
  desired table per provider and naming policy, generated index and key names cut to the provider's identifier
  limit with a hash) and `SchemaBuilder.Fingerprint`.
  - `SchemaDiff.Compare` plans closed `SchemaChange`s by sync level. Safe: create, add, rename through
    `PreviousName`, widen, add indexes and foreign keys. Additive: also drop indexes and foreign keys. Full: also drop
    columns and narrow.
  - Indexes and foreign keys are matched by shape; indexes that back foreign keys are kept.
- **Provider hooks:** `NormalizeStoreType` and `TableOptions`; PostgreSQL normalizes its type aliases.
- **DDL generation:** `DdlGenerator` writes standard DDL for every `SchemaChange`; `DataProvider.Ddl` exposes it.
  - **Implicit defaults:** a NOT NULL column added without a default gets one, so existing rows stay valid.
  - **Covering columns:** where the provider has no `INCLUDE`, they are appended to the index key.
- **Schema introspection:** `SchemaIntrospector` (`ReadTableAsync`, `ListTablesAsync`), exposed as `DataProvider.Introspector`.
  - **Type normalization:** `StoreTypeNormalizer` converts the type names catalogs report into the names the type mappers write.
  - **New query method:** `Database.SqlReadAsync(sql, read)` builds each row of a raw query with your own reader function.
  - **Schema conformance:** generated DDL is run, the table is read back, and the diff against the model must be empty; changes apply with the rows kept.
- **Table sync:** `db.Schema.SyncAsync` (and `SyncAsync<T>`, `PlanAsync<T>`) creates and alters tables to match their entity models.
  - **Order:** tables referenced by foreign keys come first.
  - **Fingerprint skip:** a table whose fingerprint matches its row in `cl_data_schema` is skipped. `Force` inspects every table.
  - **Drift:** changes the sync level does not allow are reported as drift (`SchemaDriftDetectedEvent`) and are not recorded, so the next run looks again.
  - **One transaction per table** where DDL is transactional. On SQLite, foreign keys are off during the change and checked before commit, so a rebuild never cascades.
  - **One process at a time:** the run holds an advisory lock.
- **Advisory locks:** `db.AcquireLockAsync(name, timeout)` returns a `DataLock`, held on its own connection. It uses GET_LOCK on MySQL, pg_try_advisory_lock on PostgreSQL and sp_getapplock on SQL Server; SQLite returns `data.unsupported`.
- **Events:** `DatabaseOptions.Events` receives CL.Data events.
- **Migrations:** `IMigration`/`Migration` with `MigrationVersion` (semantic app version plus order, written `1.2.0/003`).
  - **Context:** `IMigrationContext` gives a `Db` bound to the migration's transaction, plus `ExecuteAsync`, `ApplyAsync(SchemaChange)`, `ReadTableAsync` and `SyncTableAsync<T>`.
  - **Runner:** `db.Migrations(...)` creates a `MigrationRunner` with `PendingAsync`, `AppliedAsync`, `MigrateAsync` and `RollbackAsync(target)`.
  - **History:** each migration commits in one transaction with its row in `cl_data_migrations`.
  - **Checksums** (XxHash128 of version and description) detect migrations edited after they were applied.
  - **Safety:** `AppVersion` filters which migrations run; a rollback that includes an irreversible migration is refused before anything changes; runs take an advisory lock.
  - **Discovery:** `MigrationRunner.FromAssembly` finds migrations by reflection (annotated for trimming).
- **`DataTransaction`:** can run session setup and teardown statements around the transaction (SQLite foreign keys).
- **Administration (`db.Admin`):**
  - **Databases:** `DatabaseName`, `DatabaseExistsAsync`, `EnsureDatabaseAsync`, `CreateDatabaseAsync` and `DropDatabaseAsync` (the name is always explicit).
  - **Tables:** `ListTablesAsync`, `TableExistsAsync`, `DropTableAsync` and `TruncateAsync`, each by name or entity type.
  - **Provider hook:** `DatabaseAdmin`; `ServerDatabaseAdmin` connects to the server-level database for the server providers.
- **Retention (`db.Retention`):** `PurgeAsync<T>` deletes rows past their `[RetainDays]` limit in batches of `BatchSize` and publishes `RetentionPurgedEvent`. `Schedule(scheduler, maps, every)` runs it on `DataScheduler`.
- **Dialect hooks:** `RenderTruncate` and `RenderBatchedDelete`.
- **Backups (`db.Backup`):** `BackupAsync(directory, tables?, schema?)` writes a portable logical backup.
  - **Contents:** `manifest.json` holds the table definitions in dependency order, and each table's rows go to a typed JSON-lines file, streamed with sequential access. Values whose type differs from their column's (SQLite) are tagged inline.
  - **Restore:** `RestoreAsync(directory)` recreates the tables on the same provider and reinserts the rows in multi-row chunks, one transaction per table, keeping identity values.
  - **Snapshot:** `SnapshotAsync(file)` makes a native whole-file copy (SQLite `VACUUM INTO`).
- **Backup before alter:** with `BackupDirectory` set, table sync backs up a table before dropping or altering its columns. If the backup fails, nothing is changed.
- **Provider hooks:** `DdlGenerator.IdentityInsertSetup`/`IdentityInsertTeardown`; `DataProvider.SnapshotSql`.
- **Query plan cache (`QueryPlanCache`):** a lambda whose shape was translated before is not translated again.
  - **How it works:** its captured values are read again and bound into the cached SQL tree.
  - **Variants:** shapes that depend on a captured value (a null that becomes `IS NULL`, the length of an `IN` list, a null `LIKE` argument, nulls in a params array) keep one plan per variant.
  - **Constants:** literals written in code are part of the shape. Values computed at call time (`DateTimeOffset.UtcNow`) are computed again on every use.
  - **Not cached:** grouped-query lambdas and unusual expression nodes are translated every time.
  - **Settings and stats:** `Enabled`, `Capacity`, `MaxVariantsPerShape`, `Hits`, `Misses`, `Count`, `Clear()`.
  - **Effect on a typical predicate:** about 20% less translation time and 56% fewer allocations.
- **Source generator:** every `[Table]` / `[DataRow]` class gets a generated `IEntityAccessor<T>`, registered by a module initializer.
  - **Map:** built on first use, from the same attribute instances reflection reads.
  - **Typed access:** materialization uses `GeneratedMapping.Read<T>`. Columns that aren't selected keep their property initializers.
  - **Constructors and members:** positional records bind through the constructor, `required` members are set in the object initializer, and init-only setters go through `UnsafeAccessor` (no reflection).
  - **Writes:** column writes are typed and don't allocate.
  - **Fallback:** generic, abstract, private nested and file-local types stay on reflection mapping.
- **Shared mapping logic:** `GeneratedMapping.Column`/`Entity` hold the column and entity rules; reflection mapping uses them too, so both describe a type identically. A parity test compares them for every generated type.
- **Performance (in-memory reader):** about 1.9x faster than reflection when materializing; parameter writes allocate nothing (reflection boxed every value).
- **Mapping analyzer:** mapping mistakes in `[Table]`/`[DataRow]` types are build errors, reported at the offending member, instead of `InvalidOperationException` at first use.
  - **CLD002** constructor cannot bind
  - **CLD003** bad converter
  - **CLD004** nullable key
  - **CLD005** composite key without (or with repeated) KeyOrder
  - **CLD006** column type doesn't fit its role
  - **CLD007** role used twice
  - **CLD008** unknown property in an index
  - **CLD009** duplicate or unsafe name
  - **CLD010** SET NULL on a non-nullable column
  - **CLD011** table maps no columns
  - **CLD001** (warning): the type cannot use generated mapping, so it falls back to reflection, which Native AOT doesn't support.
- **Native AOT:** the `samples/Data.AotSmoke` app does CRUD, LINQ queries (expression trees run interpreted), plan-cached repeats, transactions, schema sync and raw SQL on SQLite as a 6.6 MB native executable. The publish has no trim/AOT warnings from CL.Data, CL.Common or CodeLogic, and CI (`data-aot`) publishes and runs it.
  - **MySqlConnector and Npgsql:** add no warnings either.
- **Changed-column updates:** these write only the columns that changed, plus audit columns and the concurrency token, and send nothing when nothing changed.
  - **`Repository.UpdateAsync(entity, change)`:** applies your change, then writes the difference.
  - **`UpdateAsync(entity, snapshot)`:** writes what changed since `Repository.Snapshot(entity)`.
  - **`UpdateChangedAsync(original, modified)`:** for detached copies.
  - **Accessors:** both kinds implement `IEntityAccessor<T>.Snapshot`. Generated snapshots keep typed fields and compare without boxing.
  - **In-place changes:** byte arrays are copied and converter columns are compared in stored form, so they are detected.
  - **Effect:** a concurrent change to another column is no longer overwritten.
- **Breaking:** `IEntityAccessor<T>` gains `Snapshot`.
- **Compiled queries:** `CompiledQuery.For<T, TArgs>((q, args) => q.Where(p => p.Id == args)...)` plans a query once per database (and tenant) and replays it.
  - **Per call:** only the arguments are bound. Building expression trees, translating and rendering SQL are skipped.
  - **Terminals:** `ToListAsync`, `FirstOrDefaultAsync`, `CountAsync` and `AnyAsync`.
  - **Variants:** shapes that depend on an argument (null checks, `IN` list lengths) get their own variant.
  - **Restriction:** non-lambda arguments in the chain (`Take(10)`) must not depend on the arguments.
  - **Measured on in-memory SQLite (by id):** 41.7 → 30.4 µs per call and 8.5 → 4.2 KB allocated.
- **Query lambda analyzer:** `QueryBuilder` predicate and ordering lambdas that can't be translated are reported at build time instead of as `data.translation_failed` at runtime.
  - **CLD101** unsupported method, or `Contains` on a collection that depends on the row
  - **CLD102** unsupported member on a row value
  - **CLD103** unmapped or `[Ignore]` property
  - **Severity:** warnings (raise them to errors with `.editorconfig`). The checks mirror the translator's supported surface; parts that don't read the row are never flagged.
- **Entity save hooks:** `IDataInterceptor.OnSavingAsync`/`OnSavedAsync` with `EntitySaveContext` (kind, entities, changed properties) run around inserts, updates, upserts and deletes.
  - **Before planning:** `OnSavingAsync` runs first, so changes it makes to the entities are saved, and returning an error cancels the save.
  - **Cost:** nothing extra without interceptors.
- **Auditing conformance:** `[CreatedAt]`/`[UpdatedAt]` (from `DatabaseOptions.Time`) and `[CreatedBy]`/`[UpdatedBy]` (from `IDataUserAccessor`) are verified on insert, update, both upsert paths, set-based updates and counters. An update never writes the created columns.
- **Global filters:** `DataFilter.For<T>(predicate, name)` in `DatabaseOptions.Filters` adds standing conditions to every read of the targeted entities.
  - **Targets:** `T` can be an entity, a base class or an interface; one filter covers every mapped type that implements it.
  - **Where they apply:** queries, key lookups, joins, subqueries, set-based updates and deletes, and compiled queries. Entity writes by key aren't filtered, and `UpdateAndGet` returns the rows it updated even if they no longer match.
  - **`QueryBuilder.IgnoreFilters()`** lifts all user filters, or only the named ones. The tenant filter always applies.
- **`Database.ForTenant(tenant)`:** a cheap view scoped to one tenant (filters and stamps `[TenantKey]` entities). It shares the connection pools; disposing the view does nothing.
- **Seeding:** `IDataSeed`/`DataSeed` (id, order, version) and `DataSeed.Rows<T>(id, rows)`, an idempotent upsert seed.
  - **Runner:** `db.Seeds(...).RunAsync()` runs seeds that are new or have a higher version than recorded, in order. Each seed commits in one transaction with its row in `cl_data_seeds`, under an advisory lock.
  - **Failures:** a failed seed rolls back and is retried on the next run.
- **Internal:** schema sync, migrations and seeds share one helper for their bookkeeping tables and locks.
- **Result cache:** `DataCache` (shareable, `DatabaseOptions.Cache`), built on CL.Common's `MemoryCache`.
  - **Opting in:** `QueryBuilder.WithCache(policy | ttl)` caches lists, first-or-default, count/any and aggregates, plus projections, groups and joins built from that query. `DataCacheConfig.EntityCache` caches repository key lookups.
  - **Fresh objects:** results are stored as raw rows and materialized fresh on every hit, so callers can't change the cache.
  - **Invalidation:** every write through CL.Data drops the results of the tables it touches, including the tables a join or subquery reads. Raw `ExecuteSqlAsync` drops the connection's entries.
  - **Transactions:** reads inside a transaction bypass the cache, and invalidations wait for commit; a rollback drops nothing.
  - **Concurrency:** concurrent misses run once, and a write during a load keeps the stale result out of the cache.
  - **Measured on MySQL:** a key lookup takes 1.66 µs from cache against 1.4 ms from the database; a 100-row filter takes 18 µs against 1.6 ms.
- **Warm queries:** set `CachePolicy.Refresh` to keep a result warm.
  - The cache re-reads it in the background every period, so hits never wait for the database. It is dropped after `IdleRefreshes` periods without a hit.
  - Start the loop with `DataCache.StartRefreshing(scheduler)`, or call `RefreshDueAsync` from your own scheduler.
- **Cross-node invalidation:** `ICacheInvalidationBus` plus `DataCache.UseBus(bus)`. Local invalidations are published, and remote ones drop matching results without being re-published.
  - `InProcessCacheBus` links caches inside one process.
  - `DatabaseCacheBus` polls a shared `cl_data_cache_bus` table: no extra infrastructure, old rows are pruned, and polling starts with `Start(scheduler)`.
  - A failed publish leaves the other nodes on their TTL; the local write is unaffected.
- **Resilience:** an innermost pipeline step, built on CL.Common `RetryPolicy` and `CircuitBreaker`, configured by `RetryCount`, `RetryBaseDelayMs`, `CircuitBreakerThreshold` and `CircuitBreakSeconds`.
  - **Retries:** reads retry transient failures with backoff and jitter. Writes retry only when the statement certainly didn't take effect: the connection couldn't be opened, or the server rolled it back (deadlock, lock timeout). A failed commit is never retried.
  - **Transactions:** nothing retries inside a user transaction.
  - **Errors:** after the last attempt the original `data.*` error is returned unchanged.
  - **Circuit breaker:** each node (`DataNode.Breaker`, `IsHealthy`) has one, and it counts only node failures (unreachable, connection lost). While it is open, commands fail fast with `data.circuit_open` until a trial call succeeds.
- **Read routing:** on connections with replicas, reads go to a healthy replica, chosen at random by weight.
  - **Skipped replicas:** those whose circuit is open, and those lagging beyond `MaxReplicaLagMs` (`DataNode.LagMs`).
  - **Always the primary:** writes and transactions.
  - **Read preference:** set per connection (`ReadPreference`), per view (`db.ReadFrom(preference)`) or per query (`QueryBuilder.ReadFrom`).
  - **Reads-your-writes:** for `StickyAfterWriteMs` after a write, reads stay on the primary.
  - **No usable replica:** `PreferReplica` falls back to the primary and `ReplicaOnly` fails with `data.no_healthy_node`. A read whose replica turns out to be down runs again on the primary.
- **Replica lag probes:** `DataProvider.ReplicaProbe` measures lag on each server provider. SQLite has none.
  - **MySQL:** `SHOW REPLICA STATUS`.
  - **PostgreSQL:** replay LSN and timestamp.
  - **SQL Server:** `sys.dm_hadr_database_replica_states`.
- **Running probes:** `db.ProbeReplicasAsync()`, or `db.StartReplicaProbes(scheduler)` to run them every `ReplicaProbeIntervalSeconds`.
  - Each probe updates `DataNode.LagMs` and feeds the replica's circuit breaker, so a recovered replica gets back into rotation through the probe.
  - When replication is stopped, the probe reports `ReplicaProbe.Broken`, which keeps that replica out of rotation.
- **Node health:** `db.CheckHealthAsync()` pings every node, skipping routing and retries. For each node it reports reachability, circuit state, lag, latency and any error (`NodeHealth.IsUsable`).
  - Primary failover through the drivers was already mapped: MySQL failover hosts, Npgsql `TargetSessionAttributes=primary`, and SQL Server `MultiSubnetFailover` and `FailoverPartner` (primary only, now tested).
- **Live replica tests:** `tests/replicas/docker-compose.yml` starts a MySQL 8.4 GTID pair and a PostgreSQL 18 streaming pair.
  - `LiveReplicaSuite` covers replica reads seeing primary writes, live lag, skipping a paused replica until it catches up, and falling back to the primary when the replica is down.
  - It runs with `CL_DATA_REPLICAS=1`, in the non-required CI job `data-replicas`.
- **Telemetry:** `DataTelemetry` exposes `ActivitySource` and `Meter` "CL.Data", following the OpenTelemetry database conventions.
  - **Spans:** one client span per logical command (retries included), tagged `db.system.name`, `db.namespace`, `db.operation.name`, `db.collection.name`, parameterized `db.query.text`, `server.address`, returned rows, `error.type` and attempts.
  - **Metrics:** `db.client.operation.duration`, `cl.data.rows`, `cl.data.retries`, `cl.data.cache.hits` and `cl.data.cache.misses`, `cl.data.circuit.opened`, and the gauge `cl.data.replica.lag`.
  - **Cost:** nothing is built without a listener.
- **Diagnostics:**
  - `SlowQueryEvent` fires above `SlowQueryThresholdMs`. With `CaptureExplainOnSlowQuery`, the plan is captured in the background by each provider's `QueryExplainer`: MySQL `EXPLAIN FORMAT=TREE`, PostgreSQL `EXPLAIN`, SQLite `EXPLAIN QUERY PLAN`, SQL Server `SHOWPLAN_TEXT`.
  - `NPlusOneDetectedEvent` fires once per one-second window.
  - `QueryExecutedEvent` is opt-in (`PublishQueryEvents`).
  - `CircuitStateChangedEvent` is published on every breaker transition.
- **Bulk copy:** `db.Bulk<T>().InsertAsync(IEnumerable<T> | IAsyncEnumerable<T>, BulkOptions)` returns a `BulkCopyReceipt`.
  - **Native paths:** MySqlBulkCopy, SqlBulkCopy, PostgreSQL `COPY BINARY` with each column's real type, and prepared inserts in one transaction on SQLite. Without a native path, rows are batched into multi-row inserts.
  - **Same rows as an insert:** values are stamped and converted exactly as an insert does.
  - **Large input:** input is streamed in chunks.
  - **Transactions and cache:** a copy joins a transaction view and drops the table's cached results.
  - **`InsertManyAsync`** switches to bulk at `BulkThreshold` when nothing has to be read back.
- **Faster write path:** placeholder names are cached per dialect, and the SQL writer is reused on each thread. Inserting 100 rows went from 5.90 ms / 298 KB to 5.51 ms / 226 KB, which beats CL.MySQL2 4.9.
- **Performance budgets:** `benchmarks/budgets.json` sets limits per benchmark: allocations per operation, and time as a ratio to the category's Dapper or ADO.NET baseline.
  - `Data.Benchmarks --check-budgets` runs a short BenchmarkDotNet pass and exits 1 when a benchmark is over budget.
  - It runs in the CI job `data-perf` (MySQL, not required yet).
- **Hosting:** `DataLibrary` (`ILibrary`, `IConfigReloadable`) owns the `data` and `data.cache` config sections and provides `Db(name)`.
  - **Start:** it warms each node's pool up to `MinPoolSize` and starts replica probes, warm-query refresh and the cache invalidation bus (`None`, `Events` through the new `EventBusCacheBus`, or `Database`), all on one `DataScheduler`.
  - **Events:** CL.Data events are forwarded to the CodeLogic event bus under their concrete types, and slow queries, N+1 patterns, drift and circuit changes are logged.
  - **Live reload:** applied per connection.
  - **Health:** checked per node, with `NodeHealthChangedEvent` published on each change.
  - **Provider libraries:** they now declare `Dependencies = [Required("CL.Data")]`.
- **Provider extensions:** C# extension members expose provider-only operations. Each fails with `data.unsupported` on another provider.
  - `db.MySql`: `OptimizeTableAsync<T>` and `AnalyzeTableAsync<T>`, which return the per-table messages.
  - `db.Postgres`: `NotifyAsync`, `ListenAsync` (on a dedicated connection, until disposed) and `VacuumAnalyzeAsync<T>`.
  - `db.SqlServer`: `UpdateStatisticsAsync<T>(fullScan)`.
  - `DataAdmin.QuotedTable<T>()` is now public for provider-specific statements.
  - Maintenance runs as a read, so cached results stay valid.
- **Gaps against the 4.x libraries closed:**
  - `DataLibrary` registers and uses the `DataStrings` localization.
  - SQL Server JSON columns get `CHECK (ISJSON(col) = 1)`.
  - `db.Admin.ServerVersionAsync()` is new.
  - `db.WithConnectionAsync(...)` gives raw driver access and joins a transaction view.
  - New tests cover aggregates over empty sets and key-column safety in set-based updates.
- **Settings:**
  - **Now honored:** `CacheEnabled` per connection (opts out of the shared cache, or opts in when the cache is off for everyone else), `CreateDatabaseIfMissing` (at startup and on reload), and `data.cache.PublishEvents` (`CacheHitEvent` / `CacheMissEvent`).
  - **Parameter limit:** queries over the provider's parameter limit fail with `data.parameter_limit` before they are sent.
  - **Removed** (they never did anything): `MaxInClauseValues` and `data.cache.TimeQuantizeSeconds`.
- **Documentation:** eight pages under `docs/libs/data/`: overview, providers, queries and writes, caching, replicas and resilience, schema and migrations, telemetry, and performance.
  - Added the docfx table of contents and index cards, plus real READMEs for the core and each provider.
  - The docs build passes with 0 warnings. The generator's analyzer-release files are no longer included twice.
- **Strong-named** with the CodeLogic key (public key token `53a89305eedc5d98`), like every CodeLogic assembly. Releases are fully signed and verified before push.

### Documentation

- Table sync stores a model fingerprint (a hash), not a CRC; `backupDirectory` backs up only before changes that can lose data; seeds run by `Order`, then id; telemetry lists the `batch` operation, the cache counter units and `nPlusOneThreshold` (default 0, off); the overview shows the CodeLogic 5 `Result` patterns and which `Error` kind each `data.*` code maps to.
