# Insert, update & delete

**Learning path:** Basics 3 of 4 · Previous: [Simple queries](learn-queries.md) · Next: [Transactions & errors](learn-transactions.md)

Writes go through `db.Repository<T>()` for single entities, or through a query for set-based changes. Every write stamps
the audit columns, checks the concurrency token, applies the tenant and drops cached results for the table.

## Insert

[!code-csharp[Insert](../../../samples/Data.Tutorial/Writes.cs#insert)]

`InsertManyAsync` sends multi-row `INSERT` statements sized to the provider's parameter limit. At `bulkThreshold`
rows or more (default 5,000), when nothing has to be read back, it switches to the native bulk path (see [bulk copy](learn-raw-sql.md#bulk-copy)).

**A duplicate key is a result, not an exception:**

[!code-csharp[Duplicate key](../../../samples/Data.Tutorial/Writes.cs#duplicate)]

## Update

[!code-csharp[Update](../../../samples/Data.Tutorial/Writes.cs#update)]

**Four ways to update:**
- **`UpdateAsync(entity)`:** writes every column.
- **`UpdateAsync(entity, change)`:** applies the change, then saves.
- **`UpdateAsync(entity, snapshot)`:** writes only the columns that differ from a `Snapshot`. When nothing changed, nothing is sent.
- **`UpdateAsync(entity, [columns])`:** writes only the listed columns.

Each update increments `[ConcurrencyToken]` columns and moves `[UpdatedAt]`. The returned entity carries the new values.

## Delete

[!code-csharp[Delete](../../../samples/Data.Tutorial/Writes.cs#delete)]

`Product` has a `[SoftDelete]` column, so `DeleteAsync` sets `DeletedAt` instead of removing the row, and queries skip
the row from then on. `IncludeDeleted()` shows it again, and `HardDeleteAsync` removes it for good. Entities without
`[SoftDelete]` are always removed. A soft delete advances a numeric concurrency token whether you delete the entity, delete by key, or delete through a query. Updating a copy that still carries the old token returns `data.concurrency`.

## Set-based update and delete

Change many rows in one statement, without loading them:

[!code-csharp[Set-based](../../../samples/Data.Tutorial/Writes.cs#set-based)]

The `new Product { ... }` in `UpdateAsync` lists the columns to set. Its values can use the row's current values
(`p.Price * 2`). Both `UpdateAsync` and `UpdateAndGetAsync` apply the target column converter to captured values and literals in the setter. Key and tenant columns can't be set this way (`data.validation`).

A set-based write needs a filter. Without a `Where` (or a `Take`, on `DeleteAsync` and `UpdateAndGetAsync`) it returns `data.validation` and changes
nothing, so a forgotten condition can't empty a table. When every row is meant, say so:

```csharp
await db.Query<Session>().AllRows().DeleteAsync();
```

## Upsert and insert-ignore

[!code-csharp[Upsert](../../../samples/Data.Tutorial/Writes.cs#upsert)]

`UpsertAsync` inserts, or updates the row with the same key. `UpsertOptions.ConflictProperties` matches on a unique
index instead. `UpsertWithIncrementsAsync` adds to counters instead of overwriting them, which makes it a safe hit
counter under concurrency. Each provider uses its own strategy (`ON CONFLICT`, or an update-then-insert in a
transaction); see [Providers](providers.md).

## Atomic counters

[!code-csharp[Counters](../../../samples/Data.Tutorial/Writes.cs#counters)]

These run `UPDATE ... SET Stock = Stock + @p` without reading the row first, so two concurrent calls never lose an update.

## Claim work from a queue

[!code-csharp[Job queue](../../../samples/Data.Tutorial/Writes.cs#queue)]

`UpdateAndGetAsync` locks the matching rows, updates them and returns the new values in one transaction. Large selections are updated in batches sized for the provider. A failed batch rolls back the preceding batches, including inside a caller-owned transaction. With
`LockWait.SkipLocked`, several workers can poll the same table without blocking each other or claiming the same job.

**Next:** [Transactions & errors](learn-transactions.md)
