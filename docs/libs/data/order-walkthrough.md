# Build an order application with SQLite

This walkthrough creates two tables in a temporary SQLite file. An order owns two lines. Saving the graph assigns the generated order key to both lines. Reading it back shows when CL.Data reuses an object and when it issues another query.

From the repository root, run the example with the .NET 11 SDK.

```sh
dotnet run -c Release --project samples/Data.OrderGuide
```

The example prints these results and removes its temporary database when it exits.

```text
Saved 3 rows for Avery.
Avery has 2 lines.
Ordered BOOK: Avery
Updated 1 line. Pending writes: 0.
```

### 1. Map the two tables

Each table has a generated primary key. The foreign-key attribute tells schema sync how the tables relate. The two navigation properties are ordinary CLR references marked with `[Ignore]` so they occupy no column. Their assignments are configured separately.

[!code-csharp[The order and line entities](../../../samples/Data.OrderGuide/Program.cs#model)]

### 2. Open the database and create the schema

In an application consuming published packages, reference `CodeLogic.Data.Sqlite`. It brings in `CodeLogic.Data`. The repository sample references the local projects so you can run it against the implementation on this branch.

[!code-csharp[Open SQLite and sync tables](../../../samples/Data.OrderGuide/Program.cs#connect)]

The file survives across pooled or separate connections. This example disables pooling to release the file immediately on disposal. Sync the parent table before the table containing the foreign key. `ValueOrThrow()` makes an unexpected failure end the sample with its CodeLogic error. Application code can inspect `result.IsFailure` and `result.Error.Code` before using the value.

### 3. Register the navigation and save the graph

Register this mapping once during application startup. The first selector identifies the collection. The next two identify the parent and child key values. The last callback assigns the children after an include.

[!code-csharp[Register the order lines navigation](../../../samples/Data.OrderGuide/Program.cs#navigation)]

[!code-csharp[Insert the order and both lines](../../../samples/Data.OrderGuide/Program.cs#insert)]

Until the save, the graph exists only in memory. The save inserts the order first, copies its key to the lines and commits all three inserts in one transaction. The returned count is the number of tracked entries written.

### 4. Read one page with its lines

[!code-csharp[Page orders and load both directions](../../../samples/Data.OrderGuide/Program.cs#include)]

Paging applies to orders first. An order with many lines still occupies one place on the page. The inverse reference points to the same order object already in the result. A new execution creates its own identity map.

### 5. Query and change one line

[!code-csharp[Find customers using a navigation predicate](../../../samples/Data.OrderGuide/Program.cs#query)]

[!code-csharp[Update one row and verify an empty second save](../../../samples/Data.OrderGuide/Program.cs#edit)]

The filter runs in SQL with the SKU bound as a parameter. The edit scope snapshots the matching line at load time. Increasing its quantity makes one row dirty. After the commit the snapshot includes that quantity, so the second save returns zero.

Continue with [loading and saving related rows](graph-persistence.md) or [composing LINQ expressions](standard-linq.md).
