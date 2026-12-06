using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace Tutorial;

/// <summary>A DTO filled by a projection.</summary>
public sealed record ProductRow(string Sku, decimal Price);

static class QueriesLesson
{
    public static async Task RunAsync(Database db)
    {
        #region by-key
        var products = db.Repository<Product>();
        var all = (await products.GetAllAsync()).ValueOrThrow();               // List<Product>, 6 rows
        var total = (await products.CountAsync()).ValueOrThrow();               // 6
        var first = (await products.GetByIdAsync(all[0].Id)).ValueOrThrow();   // Product?, null when there is no such row
        var missing = (await products.GetByIdAsync(999_999)).ValueOrThrow();   // null: not an error
        #endregion
        Check.That(all.Count == 6 && total == 6 && first?.Sku == all[0].Sku && missing is null, "by-key");

        #region where
        var maxPrice = 20m;                                                     // a captured value: sent as a parameter
        var cheap = (await db.Query<Product>()
            .Where(p => p.Price < maxPrice)
            .ToListAsync()).ValueOrThrow();                                     // PEN, BOOK, MUG

        var cheapInStock = (await db.Query<Product>()
            .Where(p => p.Price < maxPrice && p.Stock > 50)                     // && is AND, || is OR
            .ToListAsync()).ValueOrThrow();                                     // PEN

        var notActive = (await db.Query<Product>()
            .Where(p => p.Status != ProductStatus.Active)                       // enums compare as their values
            .ToListAsync()).ValueOrThrow();                                     // CHAIR

        var chained = (await db.Query<Product>()
            .Where(p => p.CategoryId == first!.CategoryId)                      // several Where calls are combined with AND
            .Where(p => p.Stock > 10)
            .ToListAsync()).ValueOrThrow();                                     // PEN, BOOK
        #endregion
        Check.That(cheap.Count == 3 && cheapInStock.Single().Sku == "PEN" && notActive.Single().Sku == "CHAIR" && chained.Count == 2, "where");

        #region strings
        var desks = (await db.Query<Product>().Where(p => p.Name.StartsWith("Desk")).ToListAsync()).ValueOrThrow();     // DESK, LAMP
        var lamps = (await db.Query<Product>().Where(p => p.Name.EndsWith("lamp")).ToListAsync()).ValueOrThrow();       // LAMP
        var withO = (await db.Query<Product>().Where(p => p.Name.Contains("oo")).ToListAsync()).ValueOrThrow();         // BOOK
        var upper = (await db.Query<Product>().Where(p => p.Name.ToUpper() == "MUG").ToListAsync()).ValueOrThrow();     // MUG
        var noText = (await db.Query<Product>().Where(p => string.IsNullOrEmpty(p.Description)).CountAsync()).ValueOrThrow();   // 5
        #endregion
        Check.That(desks.Count == 2 && lamps.Single().Sku == "LAMP" && withO.Single().Sku == "BOOK" && upper.Single().Sku == "MUG" && noText == 5, "strings");

        #region lists
        string[] skus = ["PEN", "MUG", "NOPE"];
        var picked = (await db.Query<Product>().Where(p => skus.Contains(p.Sku)).ToListAsync()).ValueOrThrow();     // IN (...): PEN, MUG
        var others = (await db.Query<Product>().Where(p => !skus.Contains(p.Sku)).CountAsync()).ValueOrThrow();     // NOT IN (...): 4
        #endregion
        Check.That(picked.Count == 2 && others == 4, "lists");

        #region nulls
        var described = (await db.Query<Product>().Where(p => p.Description != null).ToListAsync()).ValueOrThrow();   // IS NOT NULL: BOOK
        var noCity = (await db.Query<Customer>().Where(c => c.City == null).ToListAsync()).ValueOrThrow();             // IS NULL: Blake
        #endregion
        Check.That(described.Single().Sku == "BOOK" && noCity.Single().Name == "Blake", "nulls");

        #region order
        var byPrice = (await db.Query<Product>()
            .OrderBy(p => p.Status)                                             // first sort key
            .ThenByDescending(p => p.Price)                                     // then the next
            .Skip(1).Take(3)                                                    // paging: skip 1 row, return 3
            .ToListAsync()).ValueOrThrow();                                     // CHAIR (Draft) sorts first and is skipped: DESK, LAMP, MUG
        #endregion
        Check.That(byPrice.Select(p => p.Sku).SequenceEqual(["DESK", "LAMP", "MUG"]), "order");

        #region single
        var priciest = (await db.Query<Product>().OrderByDescending(p => p.Price).FirstOrDefaultAsync()).ValueOrThrow();   // DESK
        var mug = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "MUG")).ValueOrThrow();                    // MUG
        var none = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Price > 1000m)).ValueOrThrow();                   // null
        var anySoldOut = (await db.Query<Product>().AnyAsync(p => p.Stock == 0)).ValueOrThrow();                           // true
        #endregion
        Check.That(priciest?.Sku == "DESK" && mug?.Sku == "MUG" && none is null && anySoldOut, "single");

        #region aggregates
        var inStock = (await db.Query<Product>().Where(p => p.Stock > 0).CountAsync()).ValueOrThrow();        // 5
        var units = (await db.Query<Product>().SumAsync(p => p.Stock)).ValueOrThrow();                         // 172
        var lowest = (await db.Query<Product>().MinAsync(p => p.Price)).ValueOrThrow();                        // 1.50
        var highest = (await db.Query<Product>().MaxAsync(p => p.Price)).ValueOrThrow();                       // 250.00
        var average = (await db.Query<Product>().Where(p => p.CategoryId == mug!.CategoryId)
            .AverageAsync(p => p.Price)).ValueOrThrow();                                                       // 42.67 (decimal?)
        var nothing = (await db.Query<Product>().Where(p => p.Price > 1000m).MaxAsync(p => p.Price)).ValueOrThrow();   // null over no rows
        #endregion
        Check.That(inStock == 5 && units == 172 && lowest == 1.50m && highest == 250m && Math.Round(average!.Value, 2) == 42.67m && nothing is null, "aggregates");

        #region select
        var names = (await db.Query<Product>()
            .OrderBy(p => p.Name).Select(p => p.Name).ToListAsync()).ValueOrThrow();                 // one column: List<string>

        var rows = (await db.Query<Product>()
            .Where(p => p.Stock > 0)
            .Select(p => new { p.Sku, Value = p.Price * p.Stock })                                   // computed in SQL
            .ToListAsync()).ValueOrThrow();

        var dtos = (await db.Query<Product>()
            .Select(p => new ProductRow(p.Sku, p.Price)).ToListAsync()).ValueOrThrow();              // records and classes work too

        var categoryIds = (await db.Query<Product>()
            .Select(p => p.CategoryId).Distinct().ToListAsync()).ValueOrThrow();                     // SELECT DISTINCT: 2 values
        #endregion
        Check.That(names.Count == 6 && names[0] == "Chair" && rows.Count == 5 && rows.Single(r => r.Sku == "PEN").Value == 150m
                   && dtos.Count == 6 && categoryIds.Count == 2, "select");

        #region exclude
        var light = (await db.Query<Product>().Exclude(p => p.Description).ToListAsync()).ValueOrThrow();   // the column is not read
        #endregion
        Check.That(light.All(p => p.Description is null), "exclude");

        #region results
        var result = await db.Query<Product>().Where(p => p.Price < maxPrice).ToListAsync();   // Result<List<Product>>
        switch (result)
        {
            case List<Product> list:
                Console.WriteLine($"{list.Count} cheap products");
                break;
            case Error error:
                Console.WriteLine($"{error.Code}: {error.Message}");                       // e.g. data.timeout, data.translation_failed
                break;
        }
        if (result.IsFailure) return;                                                      // or test the flag
        #endregion
        Check.That(result.ValueOrThrow().Count == 3, "results");
    }
}
