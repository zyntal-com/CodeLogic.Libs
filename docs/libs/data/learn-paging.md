# Paging, batches & compiled queries

**Learning path:** Intermediate 2 of 4 · Previous: [Joins, grouping & functions](learn-joins.md) · Next: [Auditing, tenancy & filters](learn-behaviours.md)

## Page numbers

[!code-csharp[Paged list](../../../samples/Data.Tutorial/Paging.cs#paged)]

`ToPagedListAsync` reads one extra row to fill `HasMore`, so a "next page" link costs no `COUNT(*)`. Ask for
`withTotal: true` only when the UI shows a page count. Page numbers start at 1. Both `ToPagedListAsync` and repository `GetPagedAsync` accept page sizes from 1 through `int.MaxValue - 1` and return `data.validation` outside that range. On grouped and joined queries, a negative `Take` or `Skip` throws `ArgumentOutOfRangeException` when you build the query.

## Cursor paging

[!code-csharp[Cursor paging](../../../samples/Data.Tutorial/Paging.cs#cursor)]

Offset paging reads and discards every skipped row, so page 1,000 is slow. A cursor page continues after the last row
it returned (`WHERE Id > @last`), which is just as fast on page 1,000 as on page 1, and rows inserted meanwhile don't
shift the pages. CL.Data completes your `OrderBy` with the primary key, so rows with equal sort values are never skipped or repeated
(only property sorts are allowed). Sort keys can be numbers, text, dates and times, GUIDs, enums, `bool`, `char` and
`byte[]` (for example a SQL Server `rowversion`). An invalid cursor returns `data.invalid_cursor`.

**Going back.** A page also carries `PreviousCursor` and `HasPrevious`; `ToCursorPageBeforeAsync(pageSize, cursor)`
returns the page before it, in the same order.

**Signed cursors.** A cursor is readable base64 by default: a client can edit it, which only moves the position inside
the query you run anyway. Set `CursorSigningKey` (`DatabaseOptions`, or the connection's configuration) and every
cursor is signed with HMAC-SHA256; an unsigned, changed or other tenant's cursor is then `data.invalid_cursor`. Every
instance that serves the same clients needs the same key.

## Stream rows

[!code-csharp[Stream](../../../samples/Data.Tutorial/Paging.cs#stream)]

Streaming holds one connection open until the loop ends and keeps only the current row in memory, which suits exports
and background jobs. It skips the result cache; routing, telemetry and interceptors still apply.

## Several queries in one round trip

[!code-csharp[Batch](../../../samples/Data.Tutorial/Paging.cs#batch)]

A dashboard that needs five small results pays one network round trip instead of five. Read `.Value` only after
`ExecuteAsync` succeeded.

## Compiled queries

A query on a hot path can be compiled once and then called with arguments:

[!code-csharp[Define compiled queries](../../../samples/Data.Tutorial/Paging.cs#compiled-define)]

[!code-csharp[Call them](../../../samples/Data.Tutorial/Paging.cs#compiled-use)]

An ordinary query reuses a translation while its shape is in the plan cache. A compiled query also skips rebuilding
the expression tree and hashing its shape. See [compiled queries](queries.md#compiled-queries) for the per-database plan limits. `ToListAsync`,
`FirstOrDefaultAsync`, `CountAsync` and `AnyAsync` are available. Key lookups (`GetByIdAsync`) are already this fast.

## Cache results

[!code-csharp[Cache](../../../samples/Data.Tutorial/Paging.cs#cache)]

**How the cache behaves:**
- **Invalidation:** a write through CL.Data drops the cached results of the tables it touched, and with a cache bus also on other nodes.
- **Policy:** `CachePolicy` adds sliding expiry, tags and background refresh ("warm" queries).
- **Configuration:** with the CodeLogic runtime, the cache is set up from `config.data.cache.json`.

[Caching](caching.md) covers the entity cache, cache tags and cross-node invalidation.

**Next:** [Auditing, tenancy & filters](learn-behaviours.md)
