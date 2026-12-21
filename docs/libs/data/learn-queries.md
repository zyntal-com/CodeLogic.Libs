# Simple queries

**Learning path:** Basics 2 of 4 · Previous: [Entities & tables](learn-entities.md) · Next: [Insert, update & delete](learn-writes.md)

`db.Query<T>()` starts a query. You chain `Where`, `OrderBy`, `Skip`, `Take` and `Select`, and an `...Async` call
runs it. CL.Data turns the lambdas into SQL, and every value you capture from your code becomes a parameter. The queries
below run against the [sample data](learn-entities.md#the-sample-data); the comments show what they return.

## By key, all rows, count

`db.Repository<T>()` covers the simple cases:

[!code-csharp[By key](../../../samples/Data.Tutorial/Queries.cs#by-key)]

A missing row is `null`, not an error. Errors are for failures: an unreachable server, a timeout, a query CL.Data can't translate.

## Filter with Where

[!code-csharp[Where](../../../samples/Data.Tutorial/Queries.cs#where)]

`maxPrice` is sent as a parameter (`@p0`, `@p1`, ...), and the SQL text stays the same for every value. CL.Data
caches the translated SQL by the query's shape, so running the query again skips the translation step.

## Strings

[!code-csharp[String filters](../../../samples/Data.Tutorial/Queries.cs#strings)]

`StartsWith`, `EndsWith` and `Contains` become `LIKE` with the wildcards escaped. Whether the comparison ignores case
depends on the column's collation (case-insensitive by default on MySQL and SQL Server, case-sensitive on PostgreSQL).
`ToUpper()`/`ToLower()` compare the same way everywhere.

## Lists: IN and NOT IN

[!code-csharp[Lists](../../../samples/Data.Tutorial/Queries.cs#lists)]

## NULL checks

[!code-csharp[Nulls](../../../samples/Data.Tutorial/Queries.cs#nulls)]

**NULL follows SQL, not C#:** `p.Description != "x"` doesn't match rows where `Description` is NULL, and neither does
`!list.Contains(p.Column)`. Add `|| p.Description == null` when you want those rows too.

## Sort and page

[!code-csharp[Order and page](../../../samples/Data.Tutorial/Queries.cs#order)]

Always sort before `Skip`/`Take`, or the database may return the rows in any order. For large tables, use
[cursor paging](learn-paging.md#cursor-paging).

## One row, or whether any exist

[!code-csharp[Single rows](../../../samples/Data.Tutorial/Queries.cs#single)]

## Count, sum, min, max, average

[!code-csharp[Aggregates](../../../samples/Data.Tutorial/Queries.cs#aggregates)]

`MinAsync`, `MaxAsync` and `AverageAsync` return `null` over no rows; `SumAsync` returns 0.

## Choose columns with Select

[!code-csharp[Projections](../../../samples/Data.Tutorial/Queries.cs#select)]

A projection reads only the columns it uses, and expressions such as `p.Price * p.Stock` are computed by the database.
To read whole entities without one large column, use `Exclude`:

[!code-csharp[Exclude a column](../../../samples/Data.Tutorial/Queries.cs#exclude)]

## Handle the result

Every query returns a `Result<T>`. The examples call `ValueOrThrow()` to stay short. In application code, check for an error:

[!code-csharp[Results](../../../samples/Data.Tutorial/Queries.cs#results)]

## What translates

- **Operators:** comparisons, `&&`, `||`, `!`, arithmetic, the conditional operator `?:` (as `CASE`), null checks, bitwise `&` and `|`, `Enum.HasFlag`.
- **Strings:** `Contains`, `StartsWith`, `EndsWith`, `ToUpper`/`ToLower`, `Trim`, `TrimStart`/`TrimEnd`, `IndexOf(string)`, `Replace`, `Substring`,
  `string.IsNullOrEmpty`/`IsNullOrWhiteSpace`, `string.Concat`.
- **Math:** `Math.Abs`, `Round`, `Floor`, `Ceiling`, `Min`, `Max`. Integer division drops the fraction, as in C#.
- **Collections:** `list.Contains(x.Column)` for arrays, lists and sets.
- **SQL functions:** `SqlFn` has date parts, `Like`, `Coalesce`, JSON, full-text and more ([Joins, grouping & functions](learn-joins.md#sql-functions)).

Anything else fails with `data.translation_failed` (and a CLD101–CLD103 build warning). CL.Data never runs part of a
query in memory, so a query never quietly reads a whole table.

**Next:** [Insert, update & delete](learn-writes.md)
