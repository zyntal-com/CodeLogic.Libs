# Compose SQL queries with IQueryable

Use `db.AsQueryable<T>()` when a caller wants to compose standard LINQ expressions before execution. Import `CL.Data.Query` for `ToDataListAsync()`. The async terminal returns a CodeLogic result. It translates captured values to SQL parameters and reports unsupported expression shapes as errors.

## Compose a filter and projection

```csharp
var orders = db.AsQueryable<Order>();
if (customerPrefix.Length > 0)
    orders = orders.Where(o => o.Customer.StartsWith(customerPrefix));

var result = await orders.OrderBy(o => o.Id).Take(20)
    .Select(o => new { o.Id, o.Customer }).ToDataListAsync(ct);
if (result.IsFailure)
{
    Console.Error.WriteLine(result.Error!.Code);
    return;
}
foreach (var row in result.Value!) Console.WriteLine($"{row.Id} {row.Customer}");
```

Keep filtering and ordering on the entity before the terminal DTO or scalar projection. Indexed predicates, arbitrary application methods and synchronous scalar execution through `IQueryProvider.Execute` are outside the adapter's supported shapes. For counts, grouping, aggregate queries or compiled queries, use the [typed query builder](queries.md).

## Preserve the meaning of paging

The query below finds all lines belonging to the first ten orders. Applying the limit after a join in SQL would take ten joined rows. If one order has twelve lines, taking ten joined rows can truncate that order's lines.

```csharp
var firstTen = db.AsQueryable<Order>().OrderBy(o => o.Id).Take(10);
var pageLines = await firstTen.Join(db.AsQueryable<OrderLine>(),
    o => o.Id, l => l.OrderId, (o, l) => new { o.Customer, l.Sku })
    .ToDataListAsync(ct);
```

The adapter wraps a paged source as a derived table before joining or applying a later filter. Specify a deterministic order, preferably ending with a unique key, whenever the identity of the page matters. `Join` (with its result selector) must be the final operator: filter, order and page each side before joining. The joined rows keep the outer side's order, then the inner side's, as in LINQ to Objects. A join produces a flat projection. To return parents with assigned child collections, use [Include](graph-persistence.md).

## Test membership without materializing children

With a registered collection, `Where(o => o.Lines.Any(l => l.Sku == wanted))` translates the relationship into a correlated SQL `EXISTS`. The `Any` call must be the entire predicate of that `Where`; chain a second `Where` for other conditions. Navigation `Any` works through `db.AsQueryable<T>()`, not `db.Query<T>().Where(...)`. A captured CL.Data query also works when a navigation has not been declared.

```csharp
var largerLines = db.AsQueryable<OrderLine>().Where(l => l.Quantity >= 5);
var customers = await db.AsQueryable<Order>()
    .Where(o => largerLines.Any(l => l.OrderId == o.Id))
    .Select(o => o.Customer).ToDataListAsync(ct);
```

Use sources from the same database view for correlation, joins and set operations. A different tenant or transaction view can carry different filtering or execution rules.

## Combine entity queries

```csharp
var orders = db.AsQueryable<Order>();
var a = orders.Where(o => o.Customer == "Avery");
var b = orders.Where(o => o.Id < 100);
var union = await a.Union(b).OrderBy(o => o.Id).Select(o => o.Id).ToDataListAsync(ct);
```

`Union` removes duplicate rows, `Concat` retains them, `Intersect` returns the common rows, and `Except` removes rows from the left that also occur on the right. Compose these operations over queries with the same mapped entity shape; apply the final projection afterward. The database supplies SQL equality and collation semantics.

## Diagnose an unsupported expression

```csharp
var result = await db.AsQueryable<Order>().Reverse().ToDataListAsync(ct);
if (result.IsFailure) Console.WriteLine(result.Error!.Code); // data.translation_failed
```

This shape fails during translation. For descending key order use `OrderByDescending(o => o.Id)`. Keep `ToDataListAsync` at the boundary where the application can handle a failed result. Calling `AsEnumerable()` explicitly switches subsequent operators to ordinary in-memory LINQ.

## API reference

[DataQueryable](xref:CL.Data.Query.DataQueryable)
