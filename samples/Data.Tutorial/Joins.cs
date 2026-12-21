using CL.Data.Execution;
using CL.Data;
using CodeLogic.Core.Results;

namespace Tutorial;

static class JoinsLesson
{
    public static async Task RunAsync(Database db)
    {
        #region join
        var orderCustomers = (await db.Query<Order>()
            .Join<Customer>((o, c) => o.CustomerId == c.Id)                         // INNER JOIN
            .Where((o, c) => o.Total >= 10m)
            .OrderBy((o, c) => o.PlacedAt)
            .Select((o, c) => new { o.Id, Customer = c.Name, o.Total })
            .ToListAsync()).ValueOrThrow();                                          // Avery 11.00, Avery 250.00, Blake 16.00
        #endregion
        Check.That(orderCustomers.Count == 3 && orderCustomers[0].Customer == "Avery", "join");

        #region left-join
        var customersAndOrders = (await db.Query<Customer>()
            .LeftJoin<Order>((c, o) => c.Id == o.CustomerId)                        // LEFT JOIN: customers without orders stay
            .Where((c, o) => o == null)                                                  // ... and keep only those (key IS NULL)
            .Select((c, o) => c.Name)
            .ToListAsync()).ValueOrThrow();                                          // Casey

        var pairs = (await db.Query<Customer>()
            .LeftJoin<Order>((c, o) => c.Id == o.CustomerId)
            .ToListAsync()).ValueOrThrow();                                          // List<(Customer, Order?)>, no Select needed
        #endregion
        Check.That(customersAndOrders.Single() == "Casey" && pairs.Any(p => p.Item2 is null), "left-join");

        #region multi-join
        var lines = (await db.Query<OrderLine>()
            .Join<Order>((l, o) => l.OrderId == o.Id)
            .Join<Product>((l, o, p) => l.ProductId == p.Id)
            .Join<Customer>((l, o, p, c) => o.CustomerId == c.Id)                   // up to eight tables
            .Where((l, o, p, c) => c.Name == "Avery")
            .Select((l, o, p, c) => new { o.Id, p.Sku, l.Quantity, LineTotal = l.Quantity * l.UnitPrice })
            .ToListAsync()).ValueOrThrow();
        #endregion
        Check.That(lines.Any(l => l.Sku == "DESK" && l.LineTotal == 250m), "multi-join");

        #region group
        var perCategory = (await db.Query<Product>()
            .GroupBy(p => p.CategoryId)
            .Select(g => new
            {
                CategoryId = g.Key,
                Products = g.Count(),
                Units = g.Sum(p => p.Stock),
                Cheapest = g.Min(p => p.Price),
                AveragePrice = g.Average(p => p.Price),
            })
            .ToListAsync()).ValueOrThrow();

        var bigSpenders = (await db.Query<Order>()
            .GroupBy(o => o.CustomerId)
            .Having(g => g.Sum(o => o.Total) > 100m)                                 // filter groups
            .OrderByDescending(g => g.Sum(o => o.Total))
            .Select(g => new { CustomerId = g.Key, Spent = g.Sum(o => o.Total), Orders = g.Count() })
            .ToListAsync()).ValueOrThrow();                                          // Avery

        var perMonth = (await db.Query<Order>()
            .GroupBy(o => new { Year = SqlFn.Year(o.PlacedAt), Month = SqlFn.Month(o.PlacedAt) })   // composite key
            .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g => new { g.Key.Year, g.Key.Month, Revenue = g.Sum(o => o.Total) })
            .ToListAsync()).ValueOrThrow();
        #endregion
        Check.That(perCategory.Count == 2 && bigSpenders.Count == 1 && perMonth.Count >= 2 && perMonth[0].Month == 1, "group");

        #region subquery
        // Products that were ever ordered: WHERE Id IN (SELECT ProductId FROM tut_order_lines WHERE Quantity >= 2)
        var orderedTwice = (await db.Query<Product>()
            .WhereIn<OrderLine, long>(p => p.Id, l => l.ProductId, l => l.Quantity >= 2)
            .ToListAsync()).ValueOrThrow();

        // Customers with at least one order (correlated EXISTS), and those with none (NOT EXISTS).
        var buyers = (await db.Query<Customer>().WhereExists<Order>((c, o) => o.CustomerId == c.Id).ToListAsync()).ValueOrThrow();
        var idle = (await db.Query<Customer>().WhereNotExists<Order>((c, o) => o.CustomerId == c.Id).ToListAsync()).ValueOrThrow();
        #endregion
        Check.That(orderedTwice.Count >= 3 && buyers.Count == 2 && idle.Single().Name == "Casey", "subquery");

        #region functions
        var report = (await db.Query<Product>()
            .Where(p => SqlFn.Like(p.Name, "%desk%") || SqlFn.Length(p.Sku) <= 3)
            .Select(p => new
            {
                Code = SqlFn.Lower(p.Sku),
                Label = SqlFn.Concat(p.Name, " (", p.Sku, ")"),
                Notes = SqlFn.Coalesce(p.Description, "-"),                         // first non-null value
                Rounded = SqlFn.Round(p.Price * 1.25m, 1),
                Level = p.Stock == 0 ? "out" : p.Stock < 10 ? "low" : "ok",           // CASE WHEN ... END
            })
            .ToListAsync()).ValueOrThrow();

        var januaryOrders = (await db.Query<Order>()
            .Where(o => SqlFn.Year(o.PlacedAt) == 2026 && SqlFn.Month(o.PlacedAt) == 1)   // date parts in UTC
            .CountAsync()).ValueOrThrow();                                                 // 1
        #endregion
        Check.That(report.Any(r => r.Code == "pen" && r.Level == "ok" && r.Notes == "-") && januaryOrders == 1, "functions");
    }
}
