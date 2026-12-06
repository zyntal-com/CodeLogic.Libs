using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

// The quick tour on the CL.Data overview page (docs/libs/data/index.md). CI runs it, so keep the two in step.
var file = Path.Combine(Path.GetTempPath(), $"cl-quicktour-{Guid.NewGuid():N}.db");
try
{
    // 1. Open a database and create the table.
    await using var db = Database.Create("shop", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = file, Pooling = false }).ValueOrThrow();
    (await db.Schema.SyncAsync<Product>()).ValueOrThrow();

    // 2. Insert rows; the generated key is filled in.
    var products = db.Repository<Product>();
    var pen = (await products.InsertAsync(new Product { Sku = "PEN", Name = "Pen", Price = 1.50m, Stock = 100 })).ValueOrThrow();
    (await products.InsertManyAsync([
        new Product { Sku = "BOOK", Name = "Book", Price = 12.00m, Stock = 10 },
        new Product { Sku = "LAMP", Name = "Lamp", Price = 30.00m, Stock = 0 },
    ])).ValueOrThrow();
    Console.WriteLine($"Inserted pen with id {pen.Id}.");

    // 3. Read by key and query with LINQ; captured values become parameters.
    var byId = (await products.GetByIdAsync(pen.Id)).ValueOrThrow();
    var maxPrice = 20m;
    var cheap = (await db.Query<Product>()
        .Where(p => p.Price < maxPrice && p.Stock > 0)
        .OrderBy(p => p.Price)
        .ToListAsync()).ValueOrThrow();
    var inStock = (await db.Query<Product>().Where(p => p.Stock > 0).CountAsync()).ValueOrThrow();
    var names = (await db.Query<Product>().OrderBy(p => p.Name).Select(p => p.Name).ToListAsync()).ValueOrThrow();
    var pens = (await products.FindAsync(p => p.Sku.StartsWith("PEN"))).ValueOrThrow();
    Console.WriteLine($"Found {byId?.Name} ({pens.Count} by prefix); cheap: {string.Join(", ", cheap.Select(p => p.Sku))}; in stock: {inStock}; all: {string.Join(", ", names)}.");

    // 4. Update and delete.
    pen.Price = 1.75m;
    (await products.UpdateAsync(pen)).ValueOrThrow();
    var soldOut = (await db.Query<Product>().Where(p => p.Stock == 0).DeleteAsync()).ValueOrThrow();
    (await products.DeleteAsync(pen)).ValueOrThrow();
    Console.WriteLine($"Updated the pen price; deleted {soldOut} sold-out product and the pen.");

    // 5. Several writes in one transaction: all or nothing.
    (await db.InTransactionAsync(async (tx, ct) =>
    {
        var repo = tx.Repository<Product>();
        var book = (await repo.FindAsync(p => p.Sku == "BOOK", ct)).ValueOrThrow().Single();
        book.Stock -= 1;
        if (await repo.UpdateAsync(book, ct) is Error e) return e;
        return await repo.InsertAsync(new Product { Sku = "MUG", Name = "Mug", Price = 8.00m, Stock = 5 }, ct) switch
        {
            Error error => error,
            _ => Result.Success(),
        };
    })).ThrowIfFailure();

    // 6. Raw SQL when you need it; interpolated values are parameters too.
    var minStock = 5;
    var total = (await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM quick_products WHERE Stock >= {minStock}")).ValueOrThrow();
    (await db.ExecuteSqlAsync($"UPDATE quick_products SET Stock = 0 WHERE Sku = {"MUG"}")).ValueOrThrow();
    Console.WriteLine($"{total} products have at least {minStock} in stock.");

    if (inStock != 2 || soldOut != 1 || total != 2 || pens.Count != 1) throw new InvalidOperationException("Quick tour mismatch.");
}
finally { File.Delete(file); }

/// <summary>A product in the quick tour's catalog.</summary>
[Table(Name = "quick_products")]
public sealed partial class Product
{
    /// <summary>Database-generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Unique stock-keeping unit.</summary>
    [Column(Size = 32, Unique = true)] public string Sku { get; set; } = "";
    /// <summary>Display name.</summary>
    [Column(Size = 100)] public string Name { get; set; } = "";
    /// <summary>Unit price.</summary>
    [Column(Precision = 10, Scale = 2)] public decimal Price { get; set; }
    /// <summary>Units on hand.</summary>
    public int Stock { get; set; }
}
