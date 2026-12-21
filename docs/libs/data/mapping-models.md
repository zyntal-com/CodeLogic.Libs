# Map value objects and inheritance

CL.Data queries, snapshots and writes use an entity accessor. Attribute mapping and the source generator remain convenient for ordinary table classes. A fluent accessor lets you decide how a column populates an immutable value object, or which constructor to call when a row's discriminator selects a subtype.

## Flatten an immutable value object

Suppose a legacy inventory table has columns `Id`, `Active`, `Name` and `Stock`. The domain exposes the last two values together.

```csharp
using CL.Data;
using CL.Data.Mapping;

public record Details(string Name, int Stock);

[FluentMapping]
public abstract class Item
{
    public long Id { get; set; }
    public bool Active { get; set; }
    public Details Details { get; set; } = new("", 0);
}
public sealed class ActiveItem : Item;
public sealed class InactiveItem : Item;
```

Register the entire map during startup, before a query or schema operation resolves `Item`. Each nested leaf needs an explicit column name. A setter for an immutable object must preserve the other leaves when reconstructing it.

```csharp
var map = new EntityModelBuilder<Item>(
    new TableAttribute { Name = "inventory" }, () => new ActiveItem())
    .Property(i => i.Id, (i, v) => i.Id = v, new() { Name = "Id", Primary = true })
    .Property(i => i.Active, (i, v) => i.Active = v, new() { Name = "Active" })
    .Property(i => i.Details.Name, (i, v) => i.Details = i.Details with { Name = v },
        new() { Name = "Name" })
    .Property(i => i.Details.Stock, (i, v) => i.Details = i.Details with { Stock = v },
        new() { Name = "Stock" })
    .Discriminate(i => i.Active, active => active ? new ActiveItem() : new InactiveItem())
    .Register().ValueOrThrow();
```

The same path now works in a translated predicate. The discriminator column selects the CLR subtype as rows are read.

```csharp
var empty = await db.Query<Item>().Where(i => i.Details.Stock == 0)
    .OrderBy(i => i.Id).ToListAsync();
```

Use the typed `Property<TValue,TStore>` overload with a constructed `ValueConverter<TValue,TStore>` when a whole model value occupies one column. The converter defines its storage representation for binding, reading and change comparison. Use separate leaf bindings when the database needs to filter or index individual parts of the value. Pass `nullable: true` for a nullable reference column. Keep the configured factory and setters valid for every stored discriminator value.

## Choose a physical layout

| Existing database layout | API | How rows become objects |
| --- | --- | --- |
| One table with a discriminator column, declared with attributes | `[Discriminator]` and `[DerivedType<T>]` on the base class | Each row becomes the type its discriminator names, through generated mapping ([below](#one-table-per-hierarchy-with-attributes)) |
| One table with a discriminator column, fluent | `Discriminate` on the base map | One base query chooses a concrete factory per row |
| A table per concrete type | `EntityHierarchy<TBase>.Concrete<TDerived>()` | Each registered type reads through its mapped repository/query pipeline |
| A base table and a detail table | `EntityHierarchy<TBase>.Joined(...)` | A join on the supplied keys projects the two rows into one concrete object |

For independent concrete tables, register each concrete type once. `ToListAsync` returns the combined rows in mapping order. Use the hierarchy write methods to dispatch by runtime type.

```csharp
var payments = new EntityHierarchy<Payment>().Concrete<CardPayment>().Concrete<BankPayment>();
var all = await payments.ToListAsync(db);
var saved = await payments.InsertAsync(db, cardPayment);
```

For a joined layout, the read-only overload needs two key selectors and a projection. The writable overload additionally needs functions that reconstruct detached copies of both rows and a setter for the detail key. Here `DeviceRow` holds the generated key and concurrency token, while `SensorRow` holds the unit.

```csharp
var devices = new EntityHierarchy<Device>().Joined<DeviceRow, SensorRow, long, Sensor>(
    b => b.Id, s => s.DeviceId,
    (b, s) => new Sensor { Id = b.Id, Name = b.Name, Version = b.Version, Unit = s.Unit },
    s => new DeviceRow { Id = s.Id, Name = s.Name, Version = s.Version },
    s => new SensorRow { DeviceId = s.Id, Unit = s.Unit },
    (row, key) => row.DeviceId = key);
var stored = (await devices.InsertAsync(db, new Sensor { Name = "Boiler", Unit = "C" })).ValueOrThrow();
```

Include every persisted field required by each table in the reconstruction functions. Return generated keys and concurrency tokens in the projection and carry that returned object into the next update. Joined writes use one transaction. Inside a caller-owned transaction they create a savepoint, so a failed detail insert rolls back its parent insert and you can still commit earlier work. Inserts write the principal before assigning its key to the detail. Deletes remove the detail first.

## One table per hierarchy with attributes

Put `[Discriminator]` on the base class, with its `[Table]`, and list every concrete type with its discriminator value. The derived classes need no attributes of their own; the source generator maps each of them.

```csharp
[Table(Name = "pets")]
[Discriminator(nameof(Kind))]
[DerivedType<Dog>("dog")]
[DerivedType<Puppy>("puppy")]
[DerivedType<Cat>("cat")]
public abstract class Pet
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    [Column(Size = 16)] public string Kind { get; set; } = "";
    [Column(Size = 50)] public string Name { get; set; } = "";
}
public class Dog : Pet { public bool Barks { get; set; } }
public sealed class Puppy : Dog { public int AgeWeeks { get; set; } }
public sealed class Cat : Pet { public int Lives { get; set; } }

await db.Schema.SyncAsync<Pet>();                                    // one table with every type's columns
await db.Repository<Pet>().InsertAsync(new Cat { Name = "Tom" });    // Kind = "cat" is written for you
var pets = await db.Query<Pet>().ToListAsync();                      // Dog, Puppy and Cat instances
var dogs = await db.Query<Dog>().Where(d => d.Barks).ToListAsync();  // dogs and puppies only
```

- `Query<Base>()` returns every listed type; `Query<Derived>()` returns that type and the listed types derived from it. The filter on the discriminator applies to reads, key lookups, counts, joins, set-based updates and deletes, and retention, like a soft-delete filter. Updates, deletes and counters by key through a derived type's repository only touch rows of that type: the key of another type's row gives `data.not_found` or `false`, and an upsert that meets one gives `data.conflict`.
- Repositories of any type in the hierarchy insert, update and delete instances of the types they can return; an insert sets the discriminator property to the type's value.
- The table has the columns of every listed type. A column that some listed types do not have allows NULL, whatever its CLR type. Syncing, planning or scripting any type of the hierarchy works on the base type's table.
- The discriminator can be a string, a whole number or an enum (`[DerivedType<Dog>(PetKind.Dog)]`). A concrete base class that has rows of its own lists itself too.
- Within a unit of work, `Query<Pet>()` and `Query<Dog>()` track separately: read a row through one type per scope.

## Composite keys across tables

A table-level foreign key lists local **property names** in the same order as the target **database column names**. Set `ReferencedSchema` for a cross-schema target on a provider with schema support. Scaffolding emits this mapping for catalog foreign keys.

```csharp
[Table(Name = "shipment_lines")]
[TableForeignKey("fk_shipment_order", new[] { nameof(Shop), nameof(OrderNumber) },
    "orders", new[] { "shop_id", "order_no" }, ReferencedSchema = "sales")]
public partial class ShipmentLine
{
    [Column(Primary = true)] public long Id { get; set; }
    public int Shop { get; set; }
    public long OrderNumber { get; set; }
}
```

The referenced table must expose a compatible key in that order. The constraint describes the database schema. Declare an explicit relationship descriptor separately when the application also needs navigation loading.

## API reference

[EntityModelBuilder&lt;T&gt;](xref:CL.Data.Mapping.EntityModelBuilder%601) | [EntityHierarchy&lt;TBase&gt;](xref:CL.Data.Query.EntityHierarchy%601)
