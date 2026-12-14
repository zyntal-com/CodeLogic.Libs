# CL.Data reliability audit

The 5.x checkout at e3e9698 has no CL.Data or provider source differences from 533f287. Paths below are relative to CL.Data/src unless otherwise indicated. These assessments describe the starting code. The regression plan and verification results are separate.

## 1. Migration checksums · Informational · Intentional behavior

Migrations/MigrationRunner.cs, Checksum, AppliedAsync, Pending and ChangedChecksums. History is indexed by version. XXH128 covers the version and description. Replacing UpAsync or DownAsync alone produces no warning. Changing a version creates a different identity. The schema guide accurately describes the fields, though the XML comment suggests broader edit detection. Keep existing rows and comparisons. Test two delegates with identical metadata and different bodies alongside the description change test.

An arbitrary migration can branch on the provider, read external inputs and call other code. Neither IL nor a dry run reliably captures its effects across compilers and platforms. For stronger guarantees, review a separate design for a versioned digest of an immutable input manifest (canonical UTF-8, LF, ordered paths, provider variants and dependencies). Store it explicitly for new migrations, treat legacy rows as metadata-only and never backfill from today's implementation without provenance. A manually maintained fingerprint alone cannot detect an omitted update.

## 2. Failed savepoint recovery · High · Confirmed

Execution/DataUnitOfWork.cs, SaveChangesAsync returns the write error before finally ignores the rollback result and undoes generated values. Execution/Database.Statements.cs, ExecuteWritesCoreAsync also ignores a failed rollback. Execution/DataTransaction.cs, SavepointCoreAsync leaves CommitAsync available. A missing savepoint or interrupted rollback can leave the first insert live after a second fails. Require full rollback, block subsequent commands and commit, keep both errors and discard the uncertain scope. Successful recovery must still allow earlier work to commit. Exercise missing savepoints across providers and inject rollback failure during a tracked batch.

## 3. Commit outcome · High · Partially confirmed

Execution/DataTransaction.cs, CommitAsync, Execution/DataSession.cs, CommitAsync and Execution/Database.Statements.cs, ExecuteInTransactionAsync map driver failures like ordinary statement errors. Losing a reply after COMMIT can produce a timeout or cancellation even when rows are durable. A caller replay can duplicate them. Execution/DataNode.cs, ConfirmResult and Execution/CommandExecutor.cs, Map already distinguish lost synchronous acknowledgement. Explicit commit exceptions already invalidate deferred tags and start primary stickiness. Pipeline/ResilienceMiddleware.cs bypasses user transactions. An ambiguous commit must never drive a retry or be counted as evidence of a node outage by itself.

Distinguish pre-cancellation and known rejections from transport, in-flight cancellation and unknown driver outcomes at the commit boundary. Keep the underlying classification in Errors/DataErrors.cs. Block further use and prevent disposal from masking the outcome. Inject faults after a real commit and test deferred constraint rejection. This broadens data.commit_unconfirmed. Autocommit commands lack a distinct COMMIT call. Treat any interrupted write as requiring reconciliation even when the ordinary command code survives.

## 4. Joined tracking · Medium · Intentional behavior

Execution/DataUnitOfWork.cs, SaveChangesAsync, BeforeWrite, Accept and Forget. Releasing a savepoint advances the baseline for subsequent saves, including generated identities, relationship keys, tokens and forgotten deletes. An outer rollback cannot undo caller object mutations. The graph guide requires discarding the scope. Reusing an unchanged scope can still report zero after rollback because planning precedes transaction checks. Reject use of ended or rollback-only scopes, retain provisional snapshots and test two saves plus outer rollback. Rewinding arbitrary caller edits or manual savepoint rollbacks would require a separate tracking contract.

## 5. Retry safety · High · Confirmed

Pipeline/ResilienceMiddleware.cs, IsRetryable accepts deadlock and lock timeout for all writes. A later error in a batch or procedure can replay an already committed prefix. Test with an actual SQLite batch and an injected classification. Retry only connection opens for writes. Preserve transient read retries and transaction bypass. Execution/Database.Statements.cs, InTransactionAsync must check full rollback before replaying a callback. A callback that ends its own transaction, performs implicit commits or has external effects is unsafe to replay. Use maxAttempts = 1 for such work. Reduced automatic retries can surface more contention errors.

The Classify methods in the four provider projects describe errors, not replay safety.

- CL.Data.MySql/src/MySqlDataProvider.cs maps 1213 and 1205. [InnoDB](https://dev.mysql.com/doc/refman/8.4/en/innodb-error-handling.html) rolls back deadlock victims but normally only the timed-out statement.
- CL.Data.PostgreSql/src/PostgreSqlDataProvider.cs maps 40P01 and 40001. An aborted transaction requires rollback or [savepoint recovery](https://www.postgresql.org/docs/14/sql-release-savepoint.html). Prior committed work is independent.
- CL.Data.SqlServer/src/SqlServerDataProvider.cs maps 1205 and 3960. A [deadlock victim](https://learn.microsoft.com/sql/relational-databases/sql-server-deadlocks-guide) loses the current transaction. A [lock request timeout](https://learn.microsoft.com/en-us/sql/relational-databases/sql-server-transaction-locking-and-row-versioning-guide) cancels the statement and can leave the transaction open. SQL Server 1222 maps to LockNotAcquired, outside the old retry set.
- CL.Data.Sqlite/src/SqliteParts.cs maps BUSY and LOCKED. A [busy COMMIT](https://www.sqlite.org/lang_transaction.html) can leave a transaction open. Earlier autocommit statements can survive.

## 6. Cache failures · Medium · Partially confirmed

Caching/DataCache.cs, Invalidate, PublishSafelyAsync and RefreshDueAsync, Caching/CacheBus.cs, PublishAsync and PollAsync. Publish errors disappear and a throwing receiver is marked seen before it succeeds. A peer can serve stale rows until expiry. Record failures without failing the write and retry undelivered rows on the next poll. Test subscriber failure and recovery. The ten-second overlap handles bounded reordering only. A durable outbox and subscriber offsets would change storage and delivery semantics.

Existing removal tokens guard ordinary concurrent loads. Shielded entries intentionally retain values. Execution/Database.Statements.cs, ExecuteWritesAsync and Bulk/DataBulk.cs, InsertAsync already invalidate attempted batches in finally. Routing/RoutingMiddleware.cs, InvokeAsync provides a finite primary window. ReplicaOnly, cross-process lag and stale replica fills after that window preclude unconditional read-your-writes. Use uncached primary reads for reconciliation. Retain the publication, refresh race, bus ordering and sticky routing suites.

## 7. DDL and restore · High · Partially confirmed

Migrations/MigrationRunner.cs, RunAsync records history on the migration transaction. Backup/DataBackup.cs, RestoreAsync and RestoreTablesAsync plan before drops. PostgreSQL, SQL Server and SQLite use transactional DDL for supported operations. SQLite's SqliteDdlGenerator sets foreign keys off before BEGIN, checks integrity before commit and restores enforcement on teardown. SQLite connections also configure enforcement on open. MySqlDdlGenerator.TransactionalDdl is false. [MySQL DDL](https://dev.mysql.com/doc/refman/8.4/en/implicit-commit.html) can commit before history, and restore commits each table's rows separately. Cancellation after DROP can leave missing tables. Preflight cannot prevent that. Require exclusive maintenance, a verified backup and schema/history inspection before resuming. Staging and cutover need provider-specific design.

Schema/SystemTables.cs, LockAsync and Execution/DataLock.cs, DisposeAsync hold an advisory lock on a separate session until release. Loss of that session can admit a peer while work continues. SQLite has no such lock. A unique history row alone cannot serialize external effects. Consider same-session locking for server providers. SQLite can recheck each step under its existing writer lock. Run MigrationConformance and backup tests. Check cancellation thrown by a migration delegate, which currently escapes the Result boundary.

## 8. Performance · Informational · Intentional behavior

Caching/CacheHashAlgorithm.cs, Caching/MeowHash.cs, Query/CompiledQuery.cs (Plan, Build and DeferredParameters.WriteKey) and Translation/QueryPlan.cs. ResultCacheKey.Create and Equals verify the encoded bytes for XXH3-64. Compiled argument deferral requires scalar roots and no custom tags. benchmarks/Data.Benchmarks/CacheScenarios.cs and Scenarios.cs exercise hot keys, argument binding and database paths. benchmarks/baseline/cache-key-strategies-20261206.md reports shared XXH128 command versus compiled argument allocations of 280 versus 208 bytes. This supports an opt-in fast path. Hash-only timings vary with input size and do not establish end-to-end benefit for experimental SIMD code. Retain defaults and compatibility. Before expanding or retiring algorithms, measure hit ratios, concurrency, allocations and p95 latency with realistic network, row counts and hardware. Keep existing equivalence and platform tests.

## Reproductions and fixes

| Finding | Evidence and implementation | Regression coverage |
|---|---|---|
| 1 | A new delegate with unchanged metadata leaves history unchanged. Clarified XML and guidance, kept the checksum format. | MigrationConformance.Rollback_refuses_irreversible_migrations_and_checksums_detect_edits |
| 2 | A missing savepoint let SQLite commit a pending insert. A trigger ending a transaction hid the rollback failure behind data.constraint_violation. DataTransaction.Inactive now guards commands, handles, savepoints and commit. The tracked batch preserves generated values until the caller discards the scope. data.rollback_failed links the original error to the recovery error. | TransactionConformance.Failed_savepoint_rollback_requires_full_rollback and SqliteExecutionFixesTests.A_trigger_ending_the_transaction_during_save_reports_both_errors |
| 3 | A real SQLite commit followed by a simulated lost reply returned data.provider_error, data.timeout or data.cancelled. CommandExecutor.CommitAsync now maps all three explicit commit sites. A known constraint, deadlock, permission or lock rejection keeps its code. Other dispatched failures are conservatively unconfirmed. Cleanup cannot replace that result. | CommitOutcomeTests, CommandExecutorTests and the existing sticky routing tests |
| 4 | An empty save after outer rollback returned success. The scope now checks transaction state before work. No changes to provisional identity assignment or snapshot progression. | ChangedUpdateConformance.Tracking_scope_joins_the_callers_transaction |
| 5 | SQLite stored three copies of an autocommitted prefix with two retries. A callback that ended its transaction could also run three times. Dispatch now ends middleware write retry eligibility. A callback may repeat only after its work reports contention and full rollback succeeds. Commit errors never initiate replay. | ResilienceTests covers the real batch, injected classifications, opens, breaker, callback replay and transactions. |
| 6 | A throwing receiver skipped later in-process deliveries. A database bus receiver exception escaped PollAsync and the row was marked seen. All in-process recipients now get an attempt and failed database deliveries remain eligible. The cl.data.recovery.failures counter records publication, delivery and cleanup failures. | DataCachePublicationTests, DatabaseCacheBusOrderTests, CommitOutcomeTests, DataCacheRefreshRaceTests, CacheConformance and bulk conformance |
| 7 | Two SQLite runners passed the same history barrier and executed the same callback twice. RunStepAsync rechecks the ID after BEGIN for both directions. A cancelled delegate now returns data.cancelled. On MySQL an insert followed by CREATE TABLE and an injected failure left one durable row while the cache reported zero. Failed nontransactional steps now refresh the primary window and invalidate the connection cache. | MigrationConformance.Concurrent_sqlite_runners_execute_each_direction_once, Cancelled_delegate_returns_a_failure_without_history and Failed_ddl_migration_does_not_leave_pre_ddl_rows_cached. BackupConformance exercises existing restore protections. |
| 8 | No algorithm changes. The local --cache-hashes profile on x64 measured XXH128 versus MeowHash128 encode-and-hash at 174 versus 105 ns for 8 bytes and 184 versus 646 ns for 4096 bytes. The --quick Compiled profile measured cached SQLite key reads at 0.2?0.6 microseconds and an uncached MySQL compiled key read at about 752 microseconds. The latter measurements involve different databases and cannot establish a hashing speedup. | CacheKeyTests, CacheConformance, CompiledQueryConformance and Native AOT smoke |

## Decisions still needed

1. Decide whether to define a versioned immutable migration manifest. Keep released inputs immutable in the meantime.
2. Choose a server-side migration fencing strategy, a first-run concurrency policy for history table creation and a staged MySQL restore design. The SQLite recheck covers matching steps in the same direction. It does not serialize conflicting deployment plans.
3. Decide whether the cache needs durable invalidation and replication-position-aware reads. Failed publication still relies on expiry. A repeatedly failing receiver can delay subsequent rows. Raw driver writes through WithConnectionAsync still need caller invalidation.
4. Decide whether providers should expose finer commit evidence. The driver API does not expose a universal dispatch marker. Unknown exceptions after entry into CommitAsync can include local failures. Autocommit and arbitrary procedures have no separate commit boundary. Keep transaction callbacks replayable, avoid independent commits and use a durable deduplication key.
5. Automatic rewind of user edits and generated values across manual savepoints would need a new tracking contract. A failed recovery requires discarding the affected objects even after a successful full rollback.

## Verification on Windows x64, .NET SDK 11.0.101

Release builds used the sibling CodeLogic checkout. The main provider run included the MySQL and PostgreSQL replica pairs. Forced reflection ran the provider suites separately without the replica flag.

| Suite | Main passed | Main skipped | Reflection passed | Reflection skipped |
|---|---:|---:|---:|---:|
| Data.Tests | 428 | 0 | ? | ? |
| Data.Generator.Tests | 13 | 0 | ? | ? |
| SQLite | 335 | 20 | 335 | 20 |
| MySQL 8.4 | 362 | 16 | 358 | 20 |
| PostgreSQL 18 | 293 | 18 | 288 | 23 |
| SQL Server 2019 | 268 | 22 | 268 | 22 |
| Total | 1,699 | 76 | 1,249 | 85 |

Both runs finished with zero failures. Skips include provider-specific cases, optional fixtures and unsupported paths. The separate InnoDB, Patroni and SQL Server availability-group tests each passed. The first Patroni run timed out during election with two replicas and no leader. The rerun passed after verifying synchronous standby registration. This leaves a fixture timing risk. No assertion was relaxed. Both live replica restart checks observed writes made during the outage. The win-x64 Data.AotSmoke executable exited zero with no trim or AOT warnings.

The lost-reply tests inject driver faults after a real SQLite commit. They do not sever the wire at a precise point for each vendor driver. The live failover tests exercise writer eligibility, recovery and availability under failure. The performance work used the repository baselines and quick profiles. The full BenchmarkDotNet budget suite was outside this verification run.

## Production assessment

The tested transaction and retry paths are stronger. Stage the changed failure codes and retry behavior with applications that consume them. Require operation-level reconciliation for interrupted writes and a tested MySQL restore procedure before relying on these paths for critical data. Cross-node cache delivery remains best effort. No package or release was published.
