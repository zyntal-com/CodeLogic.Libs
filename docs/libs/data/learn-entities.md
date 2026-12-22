# Entities & tables

**Learning path:** Basics 1 of 4 · Next: [Simple queries](learn-queries.md)

An entity is a plain C# class marked with `[Table]`. Each public property with a getter and setter becomes a column.
The source generator in `CodeLogic.Data` writes the mapping code at build time, so reading and writing rows uses no
reflection, and mapping mistakes are build errors.

All examples on these pages come from the runnable project `samples/Data.Tutorial`, a small shop with categories,
products, customers and orders. Run it with `dotnet run -c Release --project samples/Data.Tutorial`.

## A first entity

[!code-csharp[A category](../../../samples/Data.Tutorial/Model.cs#category)]

**Mark the class `partial`** so the generator can add the mapping code. The basics:
- **Table name:** `[Table(Name = "...")]`. Without a name, the class name is used, adjusted by the connection's `namingPolicy`.
- **Primary key:** `[Column(Primary = true)]`. Add `AutoIncrement = true` and the database generates the value, which
  CL.Data writes back to the entity after an insert.
- **Strings:** `Size` sets the length (`VARCHAR(50)`). Without a size, a string gets the connection's `defaultStringSize` (255); `Size = -1` makes it unbounded text.
- **Unique values:** `Unique = true` creates a unique index.

## Types, nulls, enums and indexes

[!code-csharp[A product](../../../samples/Data.Tutorial/Model.cs#product)]

[!code-csharp[Its status enum](../../../samples/Data.Tutorial/Model.cs#status)]

**What each part does:**
- **Decimals:** `Precision` and `Scale` give `DECIMAL(10,2)`. Use `decimal` for money, never `double`.
- **Nullability:** follows C#. `string?` and `DateTimeOffset?` become `NULL` columns; `string`, `int` and other non-nullable types become `NOT NULL`.
- **Enums:** stored as their integer value. To store names instead, register an enum converter (see [value converters](index.md#value-converters)).
- **Other C# types:** `Uri`, `Version`, `BigInteger`, `IPAddress`, lists, dictionaries and many more need nothing extra; your own classes are stored as JSON with `[Column(DataType = DataType.Json)]`. What each is stored as: [Stored types](stored-types.md).
- **Indexes:** `[Index]` indexes one column. `[CompositeIndex]` on the class indexes several (shown below).
- **Foreign keys:** `[ForeignKey<Category>(nameof(Category.Id))]` creates a foreign key to the category table.
- **Behaviour columns:** `[CreatedAt]`, `[UpdatedAt]`, `[ConcurrencyToken]` and `[SoftDelete]` are filled in by CL.Data.
  [Auditing, tenancy & filters](learn-behaviours.md) shows them at work.

## Composite keys and composite indexes

A key of several columns needs `KeyOrder` on each part, starting at 1:

[!code-csharp[A composite key](../../../samples/Data.Tutorial/Model.cs#stats)]

A unique index over two columns, declared on the class:

[!code-csharp[Orders and lines](../../../samples/Data.Tutorial/Model.cs#order)]

## Create the tables

Open a database and call `SyncAsync` for each entity. It creates a missing table, and adds missing columns and indexes
to an existing one. Sync parents before the tables that reference them:

[!code-csharp[Open the database](../../../samples/Data.Tutorial/Program.cs#open)]

[!code-csharp[Sync the schema](../../../samples/Data.Tutorial/Entities.cs#sync)]

`ScriptAsync` returns the DDL without running it, for a review or a deployment script:

[!code-csharp[Script the schema](../../../samples/Data.Tutorial/Entities.cs#script)]

**How far sync goes** depends on the connection's `syncMode`. `Developer` applies every change. `Production` only adds
tables, columns, indexes and foreign keys, widens types, and never drops anything. `Migration` changes nothing and leaves the schema to versioned
migrations. See [Schema & migrations](schema-migrations.md).

## The sample data

The next lessons query this data:

[!code-csharp[Seed the shop](../../../samples/Data.Tutorial/Entities.cs#seed)]

## Attribute reference

| Purpose | Attributes |
|---|---|
| Tables and columns | `[Table]` (`Name`, `Schema`, `Comment`), `[Column]` (`Name`, `Primary`, `AutoIncrement`, `KeyOrder`, `Size`, `Precision`/`Scale`, `NotNull`, `Unique`, `Index`, `DefaultSql`, `DataType`, `NativeType`, `Converter`, `PreviousName`, `Comment`), `[Ignore]` |
| Indexes and keys | `[Index]` (`Name`, `Unique`, `Order`, `Direction`, `Include`), `[CompositeIndex]`, `[ForeignKey]`, `[ForeignKey<TEntity>]`, `[TableForeignKey]` |
| Behaviour | `[SoftDelete]`, `[ConcurrencyToken]`, `[CreatedAt]`, `[UpdatedAt]`, `[CreatedBy]`, `[UpdatedBy]`, `[TenantKey]`, `[RetainDays]` |
| Provider hints | `[MySqlTable]`/`[MySqlColumn]`, `[PostgresTable]`/`[PostgresColumn]`, `[SqlServerTable]`/`[SqlServerColumn]`, `[SqliteTable]`/`[SqliteColumn]` |
| Read-only rows | `[DataRow]` for query results that are not tables |

**Build-time checks:** CLD001 warns when an entity falls back to reflection. CLD002–CLD011 are build errors, for example
a nullable key column, a composite key without `KeyOrder`, or a property named twice as a column.

**Next:** [Simple queries](learn-queries.md)
