# Transactions & errors

**Learning path:** Basics 4 of 4 · Previous: [Insert, update & delete](learn-writes.md) · Next: [Joins, grouping & functions](learn-joins.md)

## Run a block in a transaction

`InTransactionAsync` is the simplest form. Work inside it through `tx`, not `db`:

[!code-csharp[InTransactionAsync](../../../samples/Data.Tutorial/Transactions.cs#in-transaction)]

**What the block decides:**
- **Success** commits.
- **An error result** rolls back, and `InTransactionAsync` returns that error.
- **An exception** rolls back and propagates.
- A deadlock, serialization failure or lock timeout, returned by the callback or by the commit, permits another attempt only after successful rollback. An unconfirmed commit never does. The default is three total attempts. Let the helper own commit and rollback. Recreate mutable inputs on each attempt. Use `maxAttempts: 1` for external side effects, procedures with independent commits or MySQL DDL.

### Recovering after a failure

**A failed statement and the rest of the transaction.** Databases disagree about what a failed statement leaves behind, and CL.Data reports the difference instead of hiding it:

| Database | After a statement fails inside a transaction |
|---|---|
| PostgreSQL | The whole transaction is discarded by the server. Every later command and the commit return `data.transaction_aborted` (its `InnerError` is the original failure); `tx.IsAborted` is true. Roll back, or roll back to a savepoint taken before the failure, which makes the transaction usable again. |
| MySQL, SQL Server | Only the statement is undone and the transaction continues, except for a deadlock: the server has already rolled the transaction back, so it reports `data.transaction_aborted` from then on. |
| SQLite | Only the statement is undone. |

Without this, a PostgreSQL `COMMIT` after an ignored error answers `ROLLBACK` and looks like success. `InTransactionAsync` treats `data.transaction_aborted` like its cause: a deadlock inside it still gives another attempt. Check `Capabilities.ErrorAbortsTransaction` when code must behave the same on every database, or take a savepoint before a statement that is allowed to fail.

A failed savepoint rollback blocks further commands and commit. Roll back the entire transaction and discard its scopes. On `data.rollback_failed`, follow `InnerError` to see the original failure followed by the recovery failure.

Cancellation before commit dispatch returns `data.cancelled`. Known rejections such as a deferred foreign-key violation keep their specific codes. Lost acknowledgement, cancellation during commit or unconfirmed synchronous replication can return `data.commit_unconfirmed`. Commit attempts never retry. Disposal cannot prove whether the server committed. Check nested errors from migration and schema operations too.

Use a durable unique operation ID and reconcile on the authoritative primary without caching. An interrupted autocommit write, procedure or bulk copy can also have taken effect even if it returns a timeout, cancellation or provider error. Never replay a write based solely on its error kind.

[!code-csharp[Roll back with an error](../../../samples/Data.Tutorial/Transactions.cs#rollback)]

### Carrying on after a failed statement (PostgreSQL)

```csharp
tx.StatementSavepoints = true;
```

Each statement then runs inside a savepoint, so a failed statement (a duplicate key you expect, say) is undone on its
own and the transaction goes on, as it does on the other databases. It costs two extra round trips per statement, so it
is off by default. It has no effect on MySQL, SQL Server and SQLite.

### A limit on retrying

`retryBudgetMs` caps the time one command, or one `InTransactionAsync` unit, spends on its attempts and the waits
between them. Once it is spent no further attempt starts and the last error is returned. An attempt that is already
running is not cut short: that is what the command timeout is for.

## Explicit transactions, row locks and savepoints

When the work doesn't fit in one lambda, begin the transaction yourself:

[!code-csharp[Explicit transaction](../../../samples/Data.Tutorial/Transactions.cs#explicit)]

**Rules:**
- **Disposing without `CommitAsync`** rolls back.
- **`ForUpdate()`** locks the selected rows until the end of the transaction (`FOR UPDATE`, or table hints on SQL
  Server). `ForShare()` takes a shared lock. `LockWait.NoWait` fails at once with `data.lock_not_acquired` instead of waiting.
- **Savepoints** roll back part of a transaction, on every provider.
- **Isolation:** `BeginTransactionAsync(IsolationLevel.Serializable)` and `InTransactionAsync(work, isolation: ...)` set the level.
- **Inside a transaction:** reads skip the cache, nothing is retried, everything runs on the primary, and cache
  invalidations are published on commit.

## Advisory locks

A named lock that only one process can hold, for jobs that must not run twice:

[!code-csharp[Advisory lock](../../../samples/Data.Tutorial/Transactions.cs#lock)]

## Handle errors

Every CL.Data call returns `Result` or `Result<T>`. Switch on it to handle the cases you care about:

[!code-csharp[Error kinds](../../../samples/Data.Tutorial/Transactions.cs#errors)]

**Common error codes:**

| Kind | Codes | Typical cause |
|---|---|---|
| `ConflictError` | `data.duplicate_key`, `data.concurrency`, `data.deadlock`, `data.conflict`, `data.commit_unconfirmed`, `data.transaction_aborted`, `data.foreign_key_violation`, `data.constraint_violation` | A unique index, a stale `[ConcurrencyToken]`, a foreign key |
| `ValidationError` | `data.validation`, `data.translation_failed`, `data.parameter_limit`, `data.tenant_missing`, `data.value_out_of_range`, `data.invalid_cursor` | A query or value CL.Data refuses before sending anything, or a value the database refuses because it does not fit its column (too long, or outside the column's range) |
| `TimeoutError` | `data.timeout`, `data.lock_timeout` | `commandTimeoutSeconds` passed, or a row lock wasn't granted in time |
| `UnavailableError` | `data.unavailable`, `data.cancelled`, `data.circuit_open`, `data.no_healthy_node`, `data.lock_not_acquired` | Server down, circuit open, `CancellationToken` cancelled, lock held elsewhere |
| `InternalError` | `data.rollback_failed` | Recovery failed and the transaction must be discarded |
| `NotFoundError` | `data.not_found` | A row the operation requires doesn't exist |

`DataErrors` (`CL.Data.Errors`) has every code as a constant. Codes are stable across versions, so it's safe to match on them.

**Where exceptions still happen:** `ValueOrThrow()` and `ThrowIfFailure()` throw `ResultFailedException` on purpose,
for startup code and tests. A stream (`AsAsyncEnumerable`) that fails mid-way throws `DataQueryException`, because an
`await foreach` has no result to return.

**Next:** [Joins, grouping & functions](learn-joins.md)
