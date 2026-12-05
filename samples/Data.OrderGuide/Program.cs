using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Query;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

var file = Path.Combine(Path.GetTempPath(), $"cl-orders-{Guid.NewGuid():N}.db");
try
{
    #region connect
    await using var db = Database.Create("orders", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = file, Pooling = false }).ValueOrThrow();
    (await db.Schema.SyncAsync<Order>()).ValueOrThrow();
    (await db.Schema.SyncAsync<OrderLine>()).ValueOrThrow();
    #endregion

    #region navigation
    var lines = NavigationMapping.HasMany<Order, OrderLine, long>(
        order => order.Lines, order => order.Id, line => line.OrderId,
        (order, rows) => order.Lines = rows.ToList());
    #endregion

    #region insert
    var work = db.CreateUnitOfWork();
    var order = new Order { Customer = "Avery", Lines = [
        new OrderLine { Sku = "BOOK", Quantity = 2 },
        new OrderLine { Sku = "PEN", Quantity = 1 }
    ] };
    work.AddGraph(order).ValueOrThrow();
    var saved = (await work.SaveChangesAsync()).ValueOrThrow();
    Console.WriteLine($"Saved {saved} rows for {order.Customer}.");
    #endregion

    #region include
    var parent = new ReferenceRelationship<OrderLine, Order, long>(
        l => l.OrderId, o => o.Id, (l, o) => l.Order = o);
    var page = (await db.Query<Order>().OrderBy(o => o.Id).Take(10)
        .Include(lines).ThenInclude(parent).ToListAsync()).ValueOrThrow();
    var first = page.Single();
    Console.WriteLine($"{first.Customer} has {first.Lines.Count} lines.");
    #endregion
    if (saved != 3 || order.Lines.Any(l => l.OrderId != order.Id) ||
        first.Lines.Any(l => !ReferenceEquals(l.Order, first))) throw new InvalidOperationException("Graph mismatch.");

    #region query
    var wanted = "BOOK";
    var customers = (await db.AsQueryable<Order>()
        .Where(o => o.Lines.Any(l => l.Sku == wanted))
        .OrderBy(o => o.Id).Select(o => o.Customer).ToDataListAsync()).ValueOrThrow();
    Console.WriteLine($"Ordered {wanted}: {string.Join(", ", customers)}");
    #endregion
    #region edit
    var edit = db.CreateUnitOfWork();
    var tracked = (await edit.LoadAsync<OrderLine>(q => q.Where(l => l.Sku == wanted))).ValueOrThrow().Single();
    tracked.Quantity++;
    var written = (await edit.SaveChangesAsync()).ValueOrThrow();
    var pending = (await edit.SaveChangesAsync()).ValueOrThrow();
    Console.WriteLine($"Updated {written} line. Pending writes: {pending}.");
    #endregion
    if (customers is not ["Avery"] || written != 1 || pending != 0) throw new InvalidOperationException("Query or tracking mismatch.");
}
finally { File.Delete(file); }

#region model
/// <summary>Sales order with a generated key and an explicitly loaded line collection.</summary>
[Table(Name = "guide_orders")]
public sealed partial class Order
{
    /// <summary>Database-generated order number.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Customer display name.</summary>
    public string Customer { get; set; } = "";
    /// <summary>Lines assigned when this navigation is included.</summary>
    [Ignore] public List<OrderLine> Lines { get; set; } = [];
}

/// <summary>Quantity of one SKU on an order.</summary>
[Table(Name = "guide_order_lines")]
public sealed partial class OrderLine
{
    /// <summary>Database-generated line identifier.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Foreign key to the order.</summary>
    [ForeignKey<Order>(nameof(Order.Id))] public long OrderId { get; set; }
    /// <summary>Catalog SKU.</summary>
    public string Sku { get; set; } = "";
    /// <summary>Number of units ordered.</summary>
    public int Quantity { get; set; }
    /// <summary>Order assigned by the inverse reference loader.</summary>
    [Ignore] public Order? Order { get; set; }
}
#endregion
