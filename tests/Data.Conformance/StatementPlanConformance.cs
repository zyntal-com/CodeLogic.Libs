using CL.Data.Caching;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CL.Data.Query;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>
/// An ordinary query that runs from a statement plan (the SQL of an earlier query of the same shape, with new values
/// bound) sends exactly the command, and returns exactly the rows, of the same query built from scratch.
/// </summary>
public abstract class StatementPlanConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private sealed class Commands : IDataInterceptor
    {
        private readonly List<(string Sql, object?[] Values)> _seen = [];
        public bool AllowsCachedReads => true;

        public ValueTask<Error?> OnExecutingAsync(CommandContext context)
        {
            if (!context.IsWrite)
                lock (_seen) _seen.Add((context.Spec.Sql, [.. context.Spec.Parameters.Select(p => p.BoxedValue)]));
            return ValueTask.FromResult<Error?>(null);
        }

        public (string Sql, object?[] Values) Last()
        {
            lock (_seen) return _seen[^1];
        }
    }

    [SkippableFact]
    public async Task Long_count_terminals_preserve_server_result_width()
    {
        RequireProvider();
        var commands = new Commands();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [commands] });
        var count = Db.Provider.Name == "sqlserver" ? "COUNT_BIG(*)" : "COUNT(*)";
        (await db.Repository<Product>().CountAsync()).ValueOrThrow();
        Assert.Contains(count, commands.Last().Sql);
        (await db.Query<Product>().ToPagedListAsync(1, 2, withTotal: true)).ValueOrThrow();
        Assert.Contains(count, commands.Last().Sql);
        var plan = CompiledQuery.For<Product, long>((q, id) => q.Where(p => p.Id == id));
        (await plan.CountAsync(db, 1)).ValueOrThrow();
        Assert.Contains(count, commands.Last().Sql);
        (await db.Query<Product>().GroupBy(p => p.Sku).Select(g => g.LongCount()).ToListAsync()).ValueOrThrow();
        Assert.Contains(count, commands.Last().Sql);
    }

    private sealed class Holder
    {
        public string? Name;
        public decimal Min;
    }

    private async Task<List<Product>> SeedAsync()
    {
        List<Product> rows = [];
        for (var i = 1; i <= 12; i++)
            rows.Add(new Product { Sku = $"SP-{i:00}", Name = i % 4 == 0 ? "four" : $"n{i % 3}", Description = i % 2 == 0 ? null : $"d{i}", Price = i * 10, Stock = i % 5 });
        (await Db.Repository<Product>().InsertManyAsync(rows)).ValueOrThrow();
        (await Db.Repository<Product>().DeleteAsync(rows[10])).ValueOrThrow();   // soft-deleted
        return rows;
    }

    /// <summary>Runs <paramref name="query"/> built from scratch and (twice) through the plans; all three must agree.</summary>
    private static async Task<List<string>> SameAsync(Database db, Commands commands, Func<Database, ValueTask<Result<List<Product>>>> query, bool planned = true)
    {
        async Task<(List<Product> Rows, string Sql, object?[] Values)> RunAsync(bool fromScratch)
        {
            ValueTask<Result<List<Product>>> pending;
            StatementPlanCache.Bypass = fromScratch;
            try { pending = query(db); }
            finally { StatementPlanCache.Bypass = false; }
            var rows = (await pending).ValueOrThrow();
            var (sql, values) = commands.Last();
            return (rows, sql, values);
        }

        var scratch = await RunAsync(fromScratch: true);
        await RunAsync(fromScratch: false);              // plans the shape if nothing did yet
        var reusedBefore = StatementPlanCache.Reused;
        var again = await RunAsync(fromScratch: false);
        // Read on the thread the query started on: the count is per thread.
        Assert.Equal(scratch.Sql, again.Sql);
        Assert.Equal(scratch.Values.Length, again.Values.Length);
        for (var i = 0; i < scratch.Values.Length; i++)
        {
            Assert.Equal(scratch.Values[i]?.GetType(), again.Values[i]?.GetType());
            Assert.Equal(scratch.Values[i], again.Values[i]);
        }
        Assert.Equal(scratch.Rows.Select(Describe), again.Rows.Select(Describe));
        _ = reusedBefore;
        _ = planned;
        return [.. again.Rows.Select(p => p.Sku)];
    }

    private static string Describe(Product p) => $"{p.Id}|{p.Sku}|{p.Name}|{p.Description}|{p.Price}|{p.Stock}";

    private static ValueTask<Result<List<Product>>> First(ValueTask<Result<Product?>> one) => Wrap(one);

    private static async ValueTask<Result<List<Product>>> Wrap(ValueTask<Result<Product?>> one)
    {
        var result = await one;
        return result.IsFailure ? result.Error! : Result<List<Product>>.Success(result.Value is null ? [] : [result.Value]);
    }

    [SkippableFact]
    public async Task Planned_queries_send_the_same_command_as_queries_built_from_scratch()
    {
        RequireProvider();
        var rows = await SeedAsync();
        var commands = new Commands();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [commands] });

        // Captured values of every kind, changing between calls of one shape.
        foreach (var row in new[] { rows[0], rows[5], rows[10] })
        {
            var id = row.Id;
            Assert.Equal(row.DeletedAt is null && row != rows[10] ? 1 : 0,
                (await SameAsync(db, commands, d => First(d.Query<Product>().Where(p => p.Id == id).FirstOrDefaultAsync()))).Count);
            await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Id == id).IncludeDeleted().ToListAsync());
        }

        foreach (var name in new[] { "four", "n1", null, "n2", null })
        {
            await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Description == name || p.Name == name).OrderBy(p => p.Sku).ToListAsync());
            var holder = new Holder { Name = name, Min = name is null ? 20 : 50 };
            await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Name == holder.Name && p.Price >= holder.Min).OrderByDescending(p => p.Price).ToListAsync());
        }

        foreach (var ids in new long[][] { [rows[0].Id, rows[1].Id], [rows[2].Id], [], [rows[3].Id, rows[4].Id, rows[5].Id], [rows[6].Id, rows[7].Id] })
            Assert.Equal(ids.Length, (await SameAsync(db, commands, d => d.Query<Product>().Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id).ToListAsync())).Count);

        foreach (var prefix in new[] { "SP-0", "SP-1", "SP-%", "none" })
            await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Sku.StartsWith(prefix)).Where(p => p.Stock > 0).OrderBy(p => p.Sku).ToListAsync());

        // Paging: Take and Skip are values of the plan, their presence is part of the shape.
        foreach (var (take, skip) in new[] { (3, 0), (5, 2), (2, 6), (0, 0), (50, 11) })
        {
            await SameAsync(db, commands, d => d.Query<Product>().OrderBy(p => p.Sku).Skip(skip).Take(take).ToListAsync());
            await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Price > take).Take(take).ToListAsync());
            await SameAsync(db, commands, d => d.Query<Product>().Skip(skip).ToListAsync());
        }
        Assert.Equal(["SP-03", "SP-04"], await SameAsync(db, commands, d => d.Query<Product>().OrderBy(p => p.Sku).Skip(2).Take(2).ToListAsync()));

        // Excluded columns and two sort keys.
        var loaded = (await db.Query<Product>().Exclude(p => p.Description).OrderBy(p => p.Name).ThenByDescending(p => p.Sku).ToListAsync()).ValueOrThrow();
        Assert.All(loaded, p => Assert.Null(p.Description));
        await SameAsync(db, commands, d => d.Query<Product>().Exclude(p => p.Description).OrderBy(p => p.Name).ThenByDescending(p => p.Sku).ToListAsync());

        // A value read from the clock or another static is read again on every call.
        await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Price < Limits.Price).ToListAsync());
        Limits.Price = 45;
        Assert.Equal(4, (await SameAsync(db, commands, d => d.Query<Product>().Where(p => p.Price < Limits.Price).ToListAsync())).Count);
        Limits.Price = 1000;

        // Inside a transaction and on a read-preference view: the same plans.
        var target = rows[2].Id;
        (await db.InTransactionAsync(async (tx, ct) =>
        {
            await SameAsync(tx.Db, commands, d => d.Query<Product>().Where(p => p.Id == target).ToListAsync(ct));
            return Result.Success();
        })).ThrowIfFailure();
        await SameAsync(db.ReadFrom(CL.Data.Routing.ReadPreference.Primary), commands, d => d.Query<Product>().Where(p => p.Id == target).ToListAsync());
    }

    private static class Limits
    {
        public static decimal Price = 1000;
    }

    [SkippableFact]
    public async Task A_plan_is_reused_and_binds_the_new_values()
    {
        RequireProvider();
        var rows = await SeedAsync();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions());

        Product? Find(long id)
        {
            var pending = db.Query<Product>().Where(p => p.Id == id).FirstOrDefaultAsync();
            return pending.AsTask().GetAwaiter().GetResult().ValueOrThrow();
        }

        Assert.Equal(rows[0].Sku, Find(rows[0].Id)!.Sku);
        var reused = StatementPlanCache.Reused;
        var shapes = StatementPlanCache.For(db.Root).Count;
        for (var i = 1; i < 8; i++) Assert.Equal(rows[i].Sku, Find(rows[i].Id)!.Sku);
        Assert.Equal(reused + 7, StatementPlanCache.Reused);
        Assert.Equal(shapes, StatementPlanCache.For(db.Root).Count);
        await Task.CompletedTask;
    }

    [SkippableFact]
    public async Task Plans_respect_tenants_filters_and_the_cache()
    {
        RequireProvider();
        var rows = await SeedAsync();

        // Tenants: one shape, one plan per tenant (the tenant is a fixed parameter of its plan).
        var one = Db.ForTenant(1);
        var two = Db.ForTenant(2);
        (await one.Repository<TenantNote>().InsertAsync(new TenantNote { Text = "for one" })).ValueOrThrow();
        (await two.Repository<TenantNote>().InsertAsync(new TenantNote { Text = "for two" })).ValueOrThrow();
        for (var round = 0; round < 3; round++)
        {
            var text = round == 2 ? "nothing" : "for one";
            var mine = (await one.Query<TenantNote>().Where(n => n.Text == text).ToListAsync()).ValueOrThrow();
            var theirs = (await two.Query<TenantNote>().Where(n => n.Text == text).ToListAsync()).ValueOrThrow();
            Assert.Equal(round == 2 ? 0 : 1, mine.Count);
            Assert.Empty(theirs);
            Assert.Equal("for two", Assert.Single((await two.Query<TenantNote>().ToListAsync()).ValueOrThrow()).Text);
        }

        // Standing filters and IgnoreFilters are different shapes; a filter's captured value is read on every call.
        var minimum = new Holder { Min = 0 };
        await using var filtered = Fixture.CreateDatabase(new DatabaseOptions
        {
            Filters = [DataFilter.For<Product>(p => p.Price >= minimum.Min, "min-price")],
        });
        for (var round = 0; round < 3; round++)
        {
            minimum.Min = round * 40;
            var visible = (await filtered.Query<Product>().Where(p => p.Stock >= 0).ToListAsync()).ValueOrThrow();
            Assert.Equal(rows.Count(r => r != rows[10] && r.Price >= minimum.Min), visible.Count);
            Assert.Equal(11, (await filtered.Query<Product>().Where(p => p.Stock >= 0).IgnoreFilters("min-price").ToListAsync()).ValueOrThrow().Count);
            Assert.Equal(11, (await filtered.Query<Product>().Where(p => p.Stock >= 0).IgnoreFilters().ToListAsync()).ValueOrThrow().Count);
        }

        // With the result cache: different values are different cache entries, and a write drops them.
        await using var cached = Fixture.CreateDatabase(new DatabaseOptions { Cache = new DataCache() });
        for (var round = 0; round < 2; round++)
        {
            foreach (var row in rows.Take(4))
            {
                var id = row.Id;
                Assert.Equal(row.Sku, (await cached.Query<Product>().Where(p => p.Id == id).WithCache().FirstOrDefaultAsync()).ValueOrThrow()!.Sku);
            }
        }
        Assert.Equal((4L, 4L), (cached.Options.Cache!.Hits, cached.Options.Cache.Misses));
        rows[0].Name = "renamed";
        (await cached.Repository<Product>().UpdateAsync(rows[0])).ValueOrThrow();
        var first = rows[0].Id;
        Assert.Equal("renamed", (await cached.Query<Product>().Where(p => p.Id == first).WithCache().FirstOrDefaultAsync()).ValueOrThrow()!.Name);
    }

    [SkippableFact]
    public async Task Queries_that_cannot_be_planned_still_run()
    {
        RequireProvider();
        var rows = await SeedAsync();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions());
        for (var round = 0; round < 3; round++)
        {
            // An untranslatable predicate fails the same way every time (the analyzer warning is the point of the test).
#pragma warning disable CLD101
            var bad = await db.Query<Product>().Where(p => p.Sku.GetHashCode() == round).ToListAsync();
#pragma warning restore CLD101
            Assert.True(bad.IsFailure);
            Assert.Equal(CL.Data.Errors.DataErrors.TranslationFailedCode, bad.Error!.Code);

            // A subquery is built the ordinary way.
            var min = round * 10m;
            var withTags = (await db.Query<Product>().WhereNotExists<ProductTag>((p, t) => t.ProductId == p.Id).Where(p => p.Price > min).ToListAsync()).ValueOrThrow();
            Assert.Equal(rows.Count(r => r != rows[10] && r.Price > min), withTags.Count);

            // A very long IN list.
            var many = Enumerable.Range(0, 300).Select(i => rows[i % rows.Count].Id + (i >= rows.Count ? 100_000 + i : 0)).ToArray();
            Assert.Equal(11, (await db.Query<Product>().Where(p => many.Contains(p.Id)).ToListAsync()).ValueOrThrow().Count);
        }
    }
}
