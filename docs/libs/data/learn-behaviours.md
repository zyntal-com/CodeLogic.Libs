# Auditing, tenancy & filters

**Learning path:** Intermediate 3 of 4 · Previous: [Paging, batches & compiled queries](learn-paging.md) · Next: [Raw SQL & bulk copy](learn-raw-sql.md)

Some rules apply to every query or write of an entity. CL.Data applies them for you, on every path: repositories,
set-based writes, upserts and bulk copy.

## Audit columns

[!code-csharp[Audit](../../../samples/Data.Tutorial/Behaviour.cs#audit)]

`[CreatedAt]`/`[UpdatedAt]` take UTC time from `DatabaseOptions.Time` (a `TimeProvider`, handy in tests).
`[CreatedBy]`/`[UpdatedBy]` come from `DatabaseOptions.UserAccessor`, set when the database was opened:

[!code-csharp[The user accessor](../../../samples/Data.Tutorial/Program.cs#user)]

## Optimistic concurrency

[!code-csharp[Concurrency](../../../samples/Data.Tutorial/Behaviour.cs#concurrency)]

A `[ConcurrencyToken]` integer is part of every update's `WHERE` clause and goes up by one on success. When someone
else saved first, the update matches no row and returns `data.concurrency`: reload the row and apply the change again.
A `byte[]` token works on every database: CL.Data writes eight new random bytes on each insert and update. On SQL Server
`[Column(DataType = DataType.RowVersion)]` lets the server maintain it instead; other databases have no such type and refuse
that mapping with `data.unsupported`. `IncrementAsync` and `DecrementAsync` refuse key, identity, `[TenantKey]` and
`[ConcurrencyToken]` columns with `data.validation`.
`DeleteAsync(entity)` checks the token too. A null token only matches a row whose token is NULL; `DeleteByIdAsync` deletes
without a check.
On SQL Server, a `rowversion` column works too.

## Soft delete

`[SoftDelete]` on a nullable timestamp turns `DeleteAsync` into an update, and every query skips those rows. See
[Delete](learn-writes.md#delete). `IncludeDeleted()` shows them; `HardDeleteAsync` and `DeleteAsync(hard: true)` remove them.
`[RetainDays(n)]` on a timestamp makes the retention worker delete rows older than n days by that timestamp ([Schema & migrations](schema-migrations.md)).

## Multi-tenancy

[!code-csharp[Tenancy](../../../samples/Data.Tutorial/Behaviour.cs#tenancy)]

**How tenancy works:**
- **Reads and writes:** a `[TenantKey]` column is filtered on every read and stamped on every write. A tenant value you
  set on the entity yourself is not trusted.
- **Where the tenant comes from:** `db.ForTenant(id)` gives a view with a fixed tenant; `DatabaseOptions.TenantAccessor`
  reads it from the current request.
- **No tenant:** returns `data.tenant_missing` and never reads every tenant's rows.
- **Keys:** shared across tenants unless the tenant column is part of the primary key or unique index; see [the reference](queries.md#auditing-concurrency-tenancy-filters).

## Global filters

[!code-csharp[Filters](../../../samples/Data.Tutorial/Behaviour.cs#filters)]

A `DataFilter` is a standing condition for one entity type, such as "only active products" or "only published posts".
`IgnoreFilters()` lifts it for one query. It doesn't lift soft delete (`IncludeDeleted()`) or the tenant filter.

## Interceptors

An interceptor runs around every command and every entity save:

[!code-csharp[An interceptor](../../../samples/Data.Tutorial/Behaviour.cs#interceptor)]

[!code-csharp[Using it](../../../samples/Data.Tutorial/Behaviour.cs#intercept)]

`OnSavingAsync` can veto a save by returning an error, before any SQL is sent. `OnExecutingAsync`/`OnExecutedAsync` see
every command, with its operation, table and duration, which suits logging, metrics or extra checks. For full control
over execution, implement `ICommandMiddleware` (`DatabaseOptions.Middleware`).

**Next:** [Raw SQL & bulk copy](learn-raw-sql.md)
