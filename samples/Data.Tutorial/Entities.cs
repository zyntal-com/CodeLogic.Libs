using CL.Data.Execution;
using CL.Data.Schema;
using CodeLogic.Core.Results;

namespace Tutorial;

static class EntitiesLesson
{
    public static async Task RunAsync(Database db)
    {
        #region sync
        // Create the tables, or add what is missing. Parents first, so their foreign keys can be created.
        (await db.Schema.SyncAsync<Category>()).ValueOrThrow();
        (await db.Schema.SyncAsync<Product>()).ValueOrThrow();
        (await db.Schema.SyncAsync<Customer>()).ValueOrThrow();
        (await db.Schema.SyncAsync<Order>()).ValueOrThrow();
        var report = (await db.Schema.SyncAsync<OrderLine>()).ValueOrThrow();
        foreach (var table in report.Tables) Console.WriteLine($"{table.Table}: {table.Outcome}");
        #endregion

        (await db.Schema.SyncAsync<PageHits>()).ValueOrThrow();
        (await db.Schema.SyncAsync<Note>()).ValueOrThrow();
        (await db.Schema.SyncAsync<Job>()).ValueOrThrow();

        #region script
        // Preview the DDL without running it, e.g. for a review or a deployment script.
        var script = (await db.Schema.ScriptAsync<Product>()).ValueOrThrow();
        string sql = script.ToSql();                     // empty here: the table is already up to date
        #endregion
        Check.That(script.IsEmpty, "script is empty after sync");
    }
}

static class Seed
{
    public static async Task RunAsync(Database db)
    {
        #region seed
        var categories = db.Repository<Category>();
        var office = (await categories.InsertAsync(new Category { Name = "Office" })).ValueOrThrow();
        var home = (await categories.InsertAsync(new Category { Name = "Home" })).ValueOrThrow();

        (await db.Repository<Product>().InsertManyAsync([
            new Product { Sku = "PEN",   Name = "Pen",        CategoryId = office.Id, Price = 1.50m,  Stock = 100 },
            new Product { Sku = "BOOK",  Name = "Notebook",   CategoryId = office.Id, Price = 4.00m,  Stock = 40, Description = "A5, dotted" },
            new Product { Sku = "DESK",  Name = "Desk",       CategoryId = office.Id, Price = 250.00m, Stock = 2 },
            new Product { Sku = "LAMP",  Name = "Desk lamp",  CategoryId = home.Id,   Price = 30.00m, Stock = 0 },
            new Product { Sku = "MUG",   Name = "Mug",        CategoryId = home.Id,   Price = 8.00m,  Stock = 25 },
            new Product { Sku = "CHAIR", Name = "Chair",      CategoryId = home.Id,   Price = 90.00m, Stock = 5, Status = ProductStatus.Draft },
        ])).ValueOrThrow();

        var customers = db.Repository<Customer>();
        var avery = (await customers.InsertAsync(new Customer { Name = "Avery", Email = "avery@example.com", City = "Aarhus" })).ValueOrThrow();
        var blake = (await customers.InsertAsync(new Customer { Name = "Blake", Email = "blake@example.com" })).ValueOrThrow();
        (await customers.InsertAsync(new Customer { Name = "Casey", Email = "casey@example.com", City = "Odense" })).ValueOrThrow();

        var orders = db.Repository<Order>();
        var o1 = (await orders.InsertAsync(new Order { CustomerId = avery.Id, PlacedAt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero), Total = 11.00m })).ValueOrThrow();
        var o2 = (await orders.InsertAsync(new Order { CustomerId = avery.Id, PlacedAt = new(2026, 2, 9, 15, 30, 0, TimeSpan.Zero), Total = 250.00m })).ValueOrThrow();
        var o3 = (await orders.InsertAsync(new Order { CustomerId = blake.Id, PlacedAt = new(2026, 2, 20, 9, 0, 0, TimeSpan.Zero), Total = 16.00m })).ValueOrThrow();

        var pen = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "PEN")).ValueOrThrow()!;
        var book = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "BOOK")).ValueOrThrow()!;
        var desk = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "DESK")).ValueOrThrow()!;
        var mug = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "MUG")).ValueOrThrow()!;
        (await db.Repository<OrderLine>().InsertManyAsync([
            new OrderLine { OrderId = o1.Id, ProductId = pen.Id,  Quantity = 2, UnitPrice = 1.50m },
            new OrderLine { OrderId = o1.Id, ProductId = book.Id, Quantity = 2, UnitPrice = 4.00m },
            new OrderLine { OrderId = o2.Id, ProductId = desk.Id, Quantity = 1, UnitPrice = 250.00m },
            new OrderLine { OrderId = o3.Id, ProductId = mug.Id,  Quantity = 2, UnitPrice = 8.00m },
        ])).ValueOrThrow();
        #endregion
    }
}
