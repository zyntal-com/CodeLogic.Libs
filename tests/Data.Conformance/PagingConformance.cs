using CL.Data;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Offset paging, keyset (cursor) paging and streaming.</summary>
public abstract class PagingConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private async Task<List<Product>> SeedAsync(int count)
    {
        // Prices repeat so the key has to break ties.
        var products = Enumerable.Range(0, count)
            .Select(i => new Product { Sku = $"S{i:000}", Name = $"N{i}", Price = i % 3, Stock = i })
            .ToList();
        (await Db.Repository<Product>().InsertManyAsync(products)).ValueOrThrow();
        return products;
    }

    [SkippableFact]
    public async Task Offset_pages()
    {
        RequireProvider();
        await SeedAsync(10);
        var q = Db.Query<Product>().OrderBy(p => p.Sku);

        var page2 = (await q.ToPagedListAsync(2, 4, withTotal: true)).ValueOrThrow();
        Assert.Equal(["S004", "S005", "S006", "S007"], page2.Items.Select(p => p.Sku));
        Assert.True(page2.HasMore);
        Assert.Equal(10L, page2.TotalCount);

        var page3 = (await q.ToPagedListAsync(3, 4)).ValueOrThrow();
        Assert.Equal(2, page3.Items.Count);
        Assert.False(page3.HasMore);
        Assert.Null(page3.TotalCount);
    }

    [SkippableFact]
    public async Task Cursor_pages_cover_every_row_once_with_ties()
    {
        RequireProvider();
        await SeedAsync(23);
        var q = Db.Query<Product>().Where(p => p.Stock >= 0).OrderByDescending(p => p.Price);

        List<string> seen = [];
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = (await q.ToCursorPageAsync(5, cursor)).ValueOrThrow();
            seen.AddRange(page.Items.Select(p => p.Sku));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null);

        Assert.Equal(5, pages);
        Assert.Equal(23, seen.Count);
        Assert.Equal(23, seen.Distinct().Count());
        var all = (await q.ToListAsync()).ValueOrThrow();
        Assert.Equal(all.OrderByDescending(p => p.Price).ThenByDescending(p => p.Id).Select(p => p.Sku), seen);
    }

    [SkippableFact]
    public async Task Cursor_pages_cover_null_and_non_null_sort_values_in_both_directions()
    {
        RequireProvider();
        var products = Enumerable.Range(0, 6).Select(i => new Product
        {
            Sku = $"nullable-{i}",
            Name = "paging",
            Description = i % 2 == 0 ? null : "same",
        }).ToArray();
        (await Db.Repository<Product>().InsertManyAsync(products)).ValueOrThrow();

        foreach (var query in new[] { Db.Query<Product>().OrderBy(p => p.Description).ThenBy(p => p.Id),
                     Db.Query<Product>().OrderByDescending(p => p.Description).ThenByDescending(p => p.Id) })
        {
            var expected = (await query.ToListAsync()).ValueOrThrow().Select(p => p.Id);
            List<long> seen = [];
            string? cursor = null;
            for (var i = 0; i < products.Length; i++)
            {
                var page = (await query.ToCursorPageAsync(1, cursor)).ValueOrThrow();
                seen.Add(Assert.Single(page.Items).Id);
                cursor = page.NextCursor;
            }
            Assert.Null(cursor);
            Assert.Equal(expected, seen);
        }
    }

    [SkippableFact]
    public async Task Cursor_survives_inserts_between_pages()
    {
        RequireProvider();
        await SeedAsync(6);
        var q = Db.Query<Product>().OrderBy(p => p.Sku);
        var first = (await q.ToCursorPageAsync(3)).ValueOrThrow();
        Assert.Equal(["S000", "S001", "S002"], first.Items.Select(p => p.Sku));

        await Db.Repository<Product>().InsertAsync(new Product { Sku = "S000a", Name = "late" });   // sorts before the cursor
        var second = (await q.ToCursorPageAsync(3, first.NextCursor)).ValueOrThrow();
        Assert.Equal(["S003", "S004", "S005"], second.Items.Select(p => p.Sku));
    }

    [SkippableFact]
    public async Task Foreign_or_broken_cursors_are_rejected()
    {
        RequireProvider();
        await SeedAsync(4);
        var cursor = (await Db.Query<Product>().OrderBy(p => p.Sku).ToCursorPageAsync(2)).ValueOrThrow().NextCursor;

        var otherOrder = await Db.Query<Product>().OrderBy(p => p.Name).ToCursorPageAsync(2, cursor);
        Assert.Equal(DataErrors.InvalidCursorCode, otherOrder.Error!.Code);
        var garbage = await Db.Query<Product>().OrderBy(p => p.Sku).ToCursorPageAsync(2, "not-a-cursor!");
        Assert.Equal(DataErrors.InvalidCursorCode, garbage.Error!.Code);
    }

    [SkippableFact]
    public async Task Streaming_yields_every_row()
    {
        RequireProvider();
        await SeedAsync(50);
        var count = 0;
        long stock = 0;
        await foreach (var p in Db.Query<Product>().Where(p => p.Stock >= 10).AsAsyncEnumerable())
        {
            count++;
            stock += p.Stock;
        }
        Assert.Equal(40, count);
        Assert.Equal(Enumerable.Range(10, 40).Sum(), stock);
    }

    [SkippableFact]
    public async Task Streaming_failures_throw_data_query_exceptions()
    {
        RequireProvider();
        var ex = await Assert.ThrowsAsync<DataQueryException>(async () =>
        {
#pragma warning disable CLD101 // intentionally untranslatable
            await foreach (var _ in Db.Query<Product>().Where(p => p.Name.GetHashCode() == 0).AsAsyncEnumerable()) { }
#pragma warning restore CLD101
        });
        Assert.Equal(DataErrors.TranslationFailedCode, ex.Error.Code);
    }

    private sealed class Gate(Error? refuse) : IDataInterceptor
    {
        public List<string?> Operations { get; } = [];

        public ValueTask<Error?> OnExecutingAsync(CommandContext context)
        {
            lock (Operations) Operations.Add(context.Operation);
            return ValueTask.FromResult(refuse);
        }
    }

    [SkippableFact]
    public async Task Streams_run_through_the_command_pipeline()
    {
        RequireProvider();
        await SeedAsync(5);

        var seen = new Gate(null);
        await using (var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [seen] }))
        {
            var count = 0;
            await foreach (var _ in db.Query<Product>().AsAsyncEnumerable()) count++;
            Assert.Equal(5, count);
        }
        Assert.Contains("select", seen.Operations);

        // An interceptor can refuse a stream like any other command.
        var refused = DataErrors.Validation("refused by policy");
        await using var guarded = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [new Gate(refused)] });
        var ex = await Assert.ThrowsAsync<DataQueryException>(async () => { await foreach (var _ in guarded.Query<Product>().AsAsyncEnumerable()) { } });
        Assert.Equal(refused.Code, ex.Error.Code);
    }
}
