using CL.Data.Caching;
using CL.Data.Execution;
using CL.Data.Query;
using CodeLogic.Core.Results;

namespace Tutorial;

static class PagingLesson
{
    #region compiled-define
    // Planned once per database; later calls only bind the argument (no expression tree, no translation).
    static readonly CompiledQuery<Product, decimal> CheaperThan =
        CompiledQuery.For<Product, decimal>((q, max) => q.Where(p => p.Price < max).OrderBy(p => p.Price));

    // Several arguments: use a tuple.
    static readonly CompiledQuery<Product, (long Category, int MinStock)> InCategory =
        CompiledQuery.For<Product, (long Category, int MinStock)>((q, a) => q.Where(p => p.CategoryId == a.Category && p.Stock >= a.MinStock));
    #endregion

    public static async Task RunAsync(Database db)
    {
        #region paged
        var query = db.Query<Product>().OrderBy(p => p.Id);

        var page1 = (await query.ToPagedListAsync(page: 1, pageSize: 3)).ValueOrThrow();
        // page1.Items (3 rows), page1.HasMore (true); no COUNT(*) is run unless you ask for it:
        var withTotal = (await query.ToPagedListAsync(page: 2, pageSize: 3, withTotal: true)).ValueOrThrow();
        Console.WriteLine($"Page {withTotal.Page} of {withTotal.TotalPages} ({withTotal.TotalCount} products)");
        #endregion
        Check.That(page1.Items.Count == 3 && page1.HasMore && withTotal.TotalCount > 3, "paged");

        #region cursor
        // Keyset paging: stable and fast on large tables, because it seeks instead of skipping rows.
        var first = (await query.ToCursorPageAsync(pageSize: 4)).ValueOrThrow();
        var next = (await query.ToCursorPageAsync(pageSize: 4, after: first.NextCursor)).ValueOrThrow();
        // next.NextCursor is null on the last page; send the cursor string to the client as an opaque token.
        #endregion
        Check.That(first.Items.Count == 4 && first.NextCursor is not null && next.Items[0].Id > first.Items[^1].Id, "cursor");

        #region stream
        var streamed = 0;
        await foreach (var product in db.Query<Product>().OrderBy(p => p.Id).AsAsyncEnumerable())
        {
            streamed++;                                                          // one row at a time; no list in memory
        }
        #endregion
        Check.That(streamed == withTotal.TotalCount, "stream");

        #region batch
        var batch = db.Batch();                                                  // several queries, one round trip
        var cheapest = batch.Add(db.Query<Product>().OrderBy(p => p.Price).Take(3));
        var customerCount = batch.Count(db.Query<Customer>());
        var orderCount = batch.Count(db.Query<Order>());
        (await batch.ExecuteAsync()).ThrowIfFailure();
        Console.WriteLine($"{cheapest.Value.Count} cheapest, {customerCount.Value} customers, {orderCount.Value} orders");
        #endregion
        Check.That(cheapest.Value.Count == 3 && customerCount.Value >= 3, "batch");

        #region compiled-use
        var under10 = (await CheaperThan.ToListAsync(db, 10m)).ValueOrThrow();
        var under100 = (await CheaperThan.CountAsync(db, 100m)).ValueOrThrow();
        var officeStock = (await InCategory.ToListAsync(db, (Category: 1, MinStock: 10))).ValueOrThrow();
        #endregion
        Check.That(under10.Count > 0 && under100 > under10.Count && officeStock.Count > 0, "compiled");

        #region cache
        // Needs a cache: DatabaseOptions.Cache, or the DataLibrary's config.data.cache.json.
        var categories = (await db.Query<Category>()
            .OrderBy(c => c.Name)
            .WithCache(TimeSpan.FromMinutes(5))                                  // later calls are served from memory
            .ToListAsync()).ValueOrThrow();

        var tagged = (await db.Query<Product>()
            .Where(p => p.Status == ProductStatus.Active)
            .WithCache(new CachePolicy { Ttl = TimeSpan.FromMinutes(1), Tags = ["catalog"] })
            .ToListAsync()).ValueOrThrow();
        // A write through CL.Data to tut_products drops the cached results that read that table.
        #endregion
        Check.That(categories.Count == 2 && tagged.Count > 0, "cache");
    }
}
