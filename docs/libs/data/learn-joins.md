# Joins, grouping & functions

**Learning path:** Intermediate 1 of 4 · Previous: [Transactions & errors](learn-transactions.md) · Next: [Paging, batches & compiled queries](learn-paging.md)

## Inner join

`Join<T2>` adds a table. From then on, every lambda receives one parameter per table:

[!code-csharp[Join](../../../samples/Data.Tutorial/Joins.cs#join)]

## Left join

[!code-csharp[Left join](../../../samples/Data.Tutorial/Joins.cs#left-join)]

Without `Select`, a join returns tuples; the left-joined entity is `null` where nothing matched. Inside a lambda,
`o == null` means "no row matched" (CL.Data tests the joined table's key column) and `o != null` means a row matched.
For "rows without a match", `WhereNotExists` (below) is an alternative that needs no join.

## Three or more tables

[!code-csharp[Four tables](../../../samples/Data.Tutorial/Joins.cs#multi-join)]

A query joins up to eight tables. Past seven, the tuple from `ToListAsync` has an `Item8` like any C# tuple; a `Select` projection is usually easier to read. `Join<T2, TKey>(left => left.Key, right => right.Key)` is a shorter form for joins on one key.

## Filter and sort what an include loads

```csharp
// Order.Lines is an [Ignore] List<OrderLine> property.
var lines = new CollectionRelationship<Order, OrderLine, long>(o => o.Id, l => l.OrderId, (o, list) => o.Lines = list.ToList());
var bulk = lines.Where(l => l.Quantity > 1).OrderByDescending(l => l.UnitPrice);
var orders = await db.Query<Order>().Where(o => o.CustomerId == id).Include(bulk).ToListAsync();
```

`Where`, `OrderBy` and `OrderByDescending` return a new relationship; the declared one is unchanged. The filter runs in
the database, and a parent without matching children gets an empty list.

## Group and aggregate

[!code-csharp[Group by](../../../samples/Data.Tutorial/Joins.cs#group)]

Inside `Having`, `OrderBy` and `Select`, the group `g` offers `Key`, `Count()`, `Count(predicate)`,
`LongCount()`, `CountDistinct(...)`, `Sum`, `Average`, `Min` and `Max`. A key of several columns is an anonymous
type, read through `g.Key.Year`.

## Sub-queries: IN and EXISTS

[!code-csharp[Sub-queries](../../../samples/Data.Tutorial/Joins.cs#subquery)]

`WhereIn`/`WhereNotIn` take a sub-query over another entity; for a list of values, use `list.Contains(p.Column)`.
`WhereExists`/`WhereNotExists` correlate the inner row with the outer one. The inner entity's own filters (soft
delete, tenant) still apply.

## SQL functions

`SqlFn` (namespace `CL.Data`) holds functions that exist only inside queries. Each translates to the right SQL for
the provider:

[!code-csharp[Functions](../../../samples/Data.Tutorial/Joins.cs#functions)]

| Group | Functions |
|---|---|
| Dates (UTC) | `Year`, `Month`, `Day`, `Hour`, `Minute`, `DayOfWeek`, `Date`, `BucketUtc(value, seconds)`, `UtcNow()` |
| Values | `Coalesce`, `IfNull`, `Least`, `Greatest` (NULL arguments are skipped on PostgreSQL and SQL Server; on MySQL and SQLite one NULL makes the result NULL) |
| Strings | `Lower`, `Upper`, `Trim`, `Length`, `Concat`, `Like(value, pattern)` |
| Numbers | `Round(value, digits)`, `Floor`, `Ceiling`, `Abs` |
| JSON | `SqlFn.Json.Value<T>(column, "$.a.b")`, `Exists`, `Contains` |
| Full-text | `SqlFn.FullText.Match(column, terms)` (needs the provider's full-text index) |
| PostgreSQL only | `SqlFn.Array.Contains`/`ContainsAll`/`ContainedBy`/`Overlaps`/`Length`, `SqlFn.Range.Contains`/`Overlaps`/... |

`BucketUtc` groups timestamps into fixed buckets (`BucketUtc(o.PlacedAt, 3600)` for hourly totals), which is useful
for time-series charts. A bucket starts at or before the timestamp, including dates before the Unix epoch.

**Next:** [Paging, batches & compiled queries](learn-paging.md)
