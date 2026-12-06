# Transactions & errors

**Learning path:** Basics 4 of 4 · Previous: [Insert, update & delete](learn-writes.md) · Next: [Joins, grouping & functions](learn-joins.md)

## Run a block in a transaction

`InTransactionAsync` is the simplest form. Work inside it through `tx`, not `db`:

[!code-csharp[InTransactionAsync](../../../samples/Data.Tutorial/Transactions.cs#in-transaction)]

**What the block decides:**
- **Success** commits.
- **An error result** rolls back, and `InTransactionAsync` returns that error.
- **An exception** rolls back and propagates.
- **A deadlock or lock timeout** retries the whole block, up to `maxAttempts` (3) times. Keep the block free of side
  effects outside the database, such as sending e-mail, because it may run more than once.

[!code-csharp[Roll back with an error](../../../samples/Data.Tutorial/Transactions.cs#rollback)]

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
| `ConflictError` | `data.duplicate_key`, `data.concurrency`, `data.deadlock`, `data.conflict`, `data.commit_unconfirmed`, `data.foreign_key_violation`, `data.constraint_violation` | A unique index, a stale `[ConcurrencyToken]`, a foreign key |
| `ValidationError` | `data.validation`, `data.translation_failed`, `data.parameter_limit`, `data.tenant_missing` | A query or value CL.Data refuses before sending anything |
| `TimeoutError` | `data.timeout`, `data.lock_timeout` | `commandTimeoutSeconds` passed, or a row lock wasn't granted in time |
| `UnavailableError` | `data.unavailable`, `data.cancelled`, `data.circuit_open`, `data.no_healthy_node`, `data.lock_not_acquired` | Server down, circuit open, `CancellationToken` cancelled, lock held elsewhere |
| `NotFoundError` | `data.not_found` | A row the operation requires doesn't exist |

`DataErrors` (`CL.Data.Errors`) has every code as a constant. Codes are stable across versions, so it's safe to match on them.

**Where exceptions still happen:** `ValueOrThrow()` and `ThrowIfFailure()` throw `ResultFailedException` on purpose,
for startup code and tests. A stream (`AsAsyncEnumerable`) that fails mid-way throws `DataQueryException`, because an
`await foreach` has no result to return.

**Next:** [Joins, grouping & functions](learn-joins.md)
