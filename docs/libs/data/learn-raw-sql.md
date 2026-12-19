# Raw SQL & bulk copy

**Learning path:** Intermediate 4 of 4 · Previous: [Auditing, tenancy & filters](learn-behaviours.md) · Next: [Caching](caching.md), [Schema & migrations](schema-migrations.md)

## Raw queries

When a query is easier to write in SQL, write it in SQL. Values in the interpolated string still become parameters:

[!code-csharp[Raw queries](../../../samples/Data.Tutorial/RawSql.cs#raw-query)]

**Ways to read the result:**
- **`SqlQueryAsync<T>`:** maps columns to a class by name, or to a single value such as `string` or `long`.
- **`SqlScalarAsync<T>`:** returns the first column of the first row.
- **`SqlReadAsync`:** hands you each `DbDataReader` row to read yourself.

## Raw writes

[!code-csharp[Raw writes](../../../samples/Data.Tutorial/RawSql.cs#raw-write)]

`SqlText.Raw` skips the parameter handling, so never pass it text that contains user input.

## Tell CL.Data what a statement does

[!code-csharp[SqlIntent](../../../samples/Data.Tutorial/RawSql.cs#intent)]

CL.Data reads the start of a raw statement to decide whether it is a read (replica allowed, retried, cache kept) or a
write (primary, dropped cache). When it can't tell, it plays safe and treats the statement as a write. Pass `SqlIntent`
to say it yourself: `Read`, `ReadPrimary`, `Write` or `SideEffect`. The [reference](queries.md#raw-sql) lists the rules.

## The driver connection

[!code-csharp[WithConnectionAsync](../../../samples/Data.Tutorial/RawSql.cs#connection)]

`WithConnectionAsync` hands you the open driver connection (`MySqlConnection`, `NpgsqlConnection`, ...), for features
CL.Data doesn't wrap. Session state you change there is reset before the connection returns to the pool.

## Bulk copy

[!code-csharp[Bulk copy](../../../samples/Data.Tutorial/RawSql.cs#bulk)]

`db.Bulk<T>().InsertAsync` takes an `IEnumerable` or `IAsyncEnumerable` and streams it in chunks through each
database's fastest path: `COPY` on PostgreSQL, `SqlBulkCopy` on SQL Server, `MySqlBulkCopy` on MySQL (with local
infile enabled), and prepared inserts in one transaction on SQLite.

**What bulk copy skips:** values are stamped and converted as for any insert, but generated keys are not read back and
entity save hooks don't run. When you need the keys, use `InsertManyAsync`.

**Next:** the advanced topics: [Caching](caching.md), [Schema & migrations](schema-migrations.md),
[Related rows & graphs](graph-persistence.md), [Mappings & inheritance](mapping-models.md), or the full
[Queries & writes reference](queries.md).

## Lists and reusable fragments

```csharp
var ids = new[] { 1, 2, 3 };
var rows = await db.SqlQueryAsync<Product>($"SELECT * FROM products WHERE id IN {Sql.In(ids)}");

SqlText active = $"status = {Status.Active} AND deleted_at IS NULL";
var count = await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM products WHERE {active} AND price > {min}");
```

`Sql.In(list)` writes one parameter per value. An empty list renders as `(NULL)`, which matches nothing, also after
`NOT IN`. A `SqlText` inside another `SqlText` is spliced in and its parameters are renumbered: conditions can be built
in pieces without ever concatenating strings.
