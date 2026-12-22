# Load and save related rows

Use a repository for an immediate write to one mapped type. Use a unit of work when a group of edits needs a single commit, a generated key must flow to a child, or several queries must return the same tracked object for a key. Creating a unit of work on a database leaves the existing repository APIs available.

## Select the relationship

| Relationship | How rows match | What the assignment receives |
| --- | --- | --- |
| `CollectionRelationship` | Parent key to child foreign key | All matching children, including an empty collection |
| `ReferenceRelationship` | Source foreign key to a unique target key | One related instance or null. Multiple matches produce a validation failure |
| `ManyToManyRelationship` | Parent key to link entity, then link's target key to related row | Related rows reached through the mapped links |
| `NavigationMapping.HasMany` | Registered collection property plus the two key selectors | A reusable collection descriptor for include, graph insert and navigation `Any` |

For a read-only association, construct the descriptor directly. For example, a catalog can load the tags for each product through a `ProductTag` link table. Here the link stores the two IDs and both target IDs are mapped primary keys.

```csharp
var tags = new ManyToManyRelationship<Product, ProductTag, Tag, long, long>(
    product => product.Id, link => link.ProductId,
    link => link.TagId, tag => tag.Id,
    (product, matches) => product.Tags = matches.ToList());

var products = await db.Query<Product>().OrderBy(p => p.Id)
    .Take(25).Include(tags).ToListAsync();
```

CL.Data batches key lookups within the provider's parameter limit and the connection's batch size. A link table requires two legs of reads after the root page. A tag shared by several products resolves to one instance during this query. Include executes multiple statements. For a consistent point-in-time view across those statements, run the read on a transaction view at an isolation level that provides the required database snapshot.

## Track what you query

Queries made through a unit of work are tracked: every row comes back as the instance the scope already tracks for its key, or is attached as it is read. Edit the objects and save; there is no `Attach` step, and only the changed columns are written.

```csharp
var work = db.CreateUnitOfWork();
var order = (await work.Query<Order>().Include(lines).SingleAsync(o => o.Id == id)).ValueOrThrow();
order.Status = OrderStatus.Shipped;                      // a changed column
order.Lines = [.. order.Lines.Where(l => l.Sku != "OLD"),  // a removed child is deleted
               new OrderLine { Sku = "NEW", Quantity = 1 }]; // a new child is inserted with the order's key
await work.SaveChangesAsync();
```

- Lists, `FirstOrDefaultAsync`, `SingleAsync`, offset and cursor pages, streams, includes and the entities of a join are all tracked. Projections (`Select`), groups and aggregates return values, not entities, and are not tracked.
- A tracked instance keeps its in-memory values: reading the row again returns the same object with its unsaved edits, not the stored values. `AsNoTracking()` reads a detached copy that the scope does not save.
- A collection loaded by `Include` with a relationship declared by `NavigationMapping.HasMany` is compared with what was loaded when you save. A new child is inserted (with the rows reachable from it through registered navigations) and gets the parent's key; a child moved from another tracked collection gets the new parent's key; a child that is in no tracked collection any more is deleted, unless you pointed its foreign key at another parent (that moves it). Removing the parent deletes the children loaded with it, except those that moved to another parent. `relationship.OnOrphan(OrphanAction.Keep)` keeps removed children in the database instead.
- Including a collection again refreshes the list on the parent and its baseline, unless the list has unsaved changes: then it stays as it is. Use `AsNoTracking()` to read the stored rows.
- `work.HasChanges` tells whether a save has anything to write.
- `db.Query<T>()` and repositories are never tracked: a unit of work is short-lived and belongs to one caller, so the long-lived `Database` holds no entities.

## Load navigations lazily

A `LazyList<T>` or `LazyRef<T>` property is a navigation that a unit of work loads when it is first needed. Declare it once at startup; mappers never treat it as a column.

```csharp
public sealed class Order
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public LazyList<OrderLine> Lines { get; } = new();
}
public sealed class OrderLine
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public long OrderId { get; set; }
    [Column(Size = 32)] public string Sku { get; set; } = "";
    public LazyRef<Order> Order { get; } = new();
}

var lines = NavigationMapping.HasMany<Order, OrderLine, long>(o => o.Lines, o => o.Id, l => l.OrderId);
var order = NavigationMapping.HasOne<OrderLine, Order, long>(l => l.Order, l => l.OrderId, o => o.Id);

var work = db.CreateUnitOfWork();
var orders = (await work.Query<Order>().OrderBy(o => o.Id).Take(50).ToListAsync()).ValueOrThrow();
await orders[0].Lines.LoadAsync();         // one query loads the lines of every order the scope tracks
orders[0].Lines.Add(new OrderLine { Sku = "PEN" });
await work.SaveChangesAsync();             // inserted with the order's key, like any tracked collection
```

- **Batched:** the first load of a navigation loads it for every entity of the type that the unit of work tracks and has not loaded it yet, in one query per batch of keys. A loop over a page of orders runs one query, not one per order.
- **Async by default:** reading or changing a navigation before it is loaded throws `InvalidOperationException`: await `LoadAsync()` (or `LazyRef.GetAsync()`) first. Set `work.LazyLoading = LazyLoadMode.Blocking` to load on first read instead; that blocks the thread on database I/O, so keep it for scripts, tools and tests.
- **Include still works:** `Include(lines)` loads up front and marks the navigation loaded.
- **Outside a unit of work** a lazy navigation is a plain holder: it contains what was included or assigned, and `LoadAsync()` does nothing.
- Loaded rows are tracked, so a `LazyRef` to a row the scope already holds is the same instance. Assigning `LazyRef.Value` does not change the foreign key: set the key property instead.

## Choose a tracking operation

| Starting state | Operation | Effect |
| --- | --- | --- |
| A row already exists | `LoadAsync` or `Attach` | Tracks original values and returns the canonical instance for the key |
| One new entity | `Add` | Queues an insert |
| A new parent with new children | `AddGraph` | Walks registered collections and stages their inserts and key dependencies |
| An existing principal and a new dependent | `Attach`, `Add`, then `Relate` | Tracks each state explicitly and links the child's foreign key to the principal |
| An existing row to delete | `Remove` | Schedules its repository delete, including configured soft-delete behavior |
| A newly added row to discard | `Remove` before save | Cancels that queued insert |

For example, to add one more line to an existing order, use the canonical attached instance returned by the tracking scope. Here `lines` is the descriptor from the SQLite walkthrough.

```csharp
var work = db.CreateUnitOfWork();
var existing = work.Attach(orderFromEarlierQuery).ValueOrThrow();
var extra = work.Add(new OrderLine { Sku = "RULER", Quantity = 1 }).ValueOrThrow();
work.Relate(existing, extra, lines).ThrowIfFailure();
var changed = await work.SaveChangesAsync();
```

An attached entity's current values become its baseline. Attach it before making edits that the scope should detect. To remove rows with registered dependencies, schedule both the dependent and principal deletes. The save deletes children first only for pairs linked in this unit of work with `Relate` or `AddGraph`; otherwise writes run in tracking order, so remove dependents before their principal (registering a navigation with `HasMany` does not link rows you loaded). Removing an item from a CLR list alone does not schedule a database delete.

## Handle failures at save time

A scope belongs to one caller and tenant. A scope created on a transaction view (`tx.Db.CreateUnitOfWork()`) joins that transaction: its save runs under a savepoint, a failed save rolls back to the savepoint, and the caller still commits. Successful saves advance the scope's snapshots so subsequent saves send only new changes. Keys, tokens, relationship fixups and deleted entries remain provisional. Ending the transaction closes the scope. Discard its entities after rollback or an uncertain commit. Rolling back manually to an earlier savepoint also requires a fresh scope because object changes are never rewound automatically. An empty save completes with zero writes. New rows of one type that follow each other are sent as multi-row inserts, so a save interceptor may see several entities in one `EntitySaveContext`. Before opening the transaction, CL.Data checks dependency cycles, invalid changes to tracked keys and remaining dependents of deleted principals. During the transaction it preserves repository concurrency checks and tracks changes to generated keys and audit values.

If a write fails before commit, the transaction rolls back and the scope restores generated values and foreign-key fixups. Correct the conflicting input before retrying. If the **commit outcome is unknown**, use a fresh database view to reconcile the application's operation identifier or business key. Start a fresh tracking scope after reconciliation. Replaying a possibly committed insert can duplicate an operation.

The [SQLite walkthrough](order-walkthrough.md) demonstrates the complete insert, include and edit sequence.

## API reference

[DataUnitOfWork](xref:CL.Data.Execution.DataUnitOfWork) | [NavigationMapping](xref:CL.Data.Mapping.NavigationMapping)
